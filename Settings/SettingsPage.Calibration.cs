using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.NoiseDetection;
using EveningSelfStudyClock.Services;
using EveningSelfStudyClock.Views;
using Microsoft.Extensions.DependencyInjection;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    private DecibelMeterService? _meter;
    private CalibrationPanel? _calibration;
    private readonly DispatcherTimer _inputGuard = new() { Interval = TimeSpan.FromSeconds(1) };
    private long _lastReading;
    private int _shownSlot = -1;
    private static readonly IBrush[] BandColors =
        { Brushes.LimeGreen, Brushes.YellowGreen, Brushes.Goldenrod, Brushes.DarkOrange, Brushes.IndianRed };

    private Window? _meterOwner;

    private void AttachMeterOwner()
    {
        _meterOwner = TopLevel.GetTopLevel(this) as Window;
        if (_meterOwner != null) _meterOwner.PropertyChanged += MeterVisibilityChanged;
        base.PropertyChanged += MeterVisibilityChanged;
        UpdateMeterWatch();
    }

    private void DetachMeterOwner()
    {
        if (_meterOwner != null) _meterOwner.PropertyChanged -= MeterVisibilityChanged;
        base.PropertyChanged -= MeterVisibilityChanged;
        _meterOwner = null;
        StopMeterWatch();
    }

    private void MeterVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty)
            UpdateMeterWatch();
    }

    private void UpdateMeterWatch()
    {
        if (!IsLoaded || !IsEffectivelyVisible || _previewOnly || Category != "教室音量" ||
            _meterOwner is not { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            StopMeterWatch();
            return;
        }
        if (_meter != null) return;
        var meter = Plugin.ServiceProvider?.GetService<DecibelMeterService>();
        if (meter == null || !meter.Watch(ShowReading))
        {
            NoInput(meter?.NoiseLevelText ?? "无法连接麦克风");
            return;
        }
        _meter = meter;
        MeterInput.Text = meter.FallbackInput.Length > 0 ? "备用麦克风 · " + meter.FallbackInput : "系统默认麦克风";
        RetryMeter.IsVisible = false;
        MeterValue.Text = "等待输入";
        _lastReading = Environment.TickCount64;
        _inputGuard.Tick += CheckInput;
        _inputGuard.Start();
    }

    private void ShowReading(double rms, int slot, double progress)
    {
        _lastReading = Environment.TickCount64;
        LiveBar.Value = progress;
        MeterValue.Text = $"{rms:F4}   {NoiseLevelDisplay.SlotNames[slot]}";
        if (slot != _shownSlot)
        {
            _shownSlot = slot;
            LiveBar.Foreground = BandColors[slot];
            for (var i = 0; i < Bands.Children.Count; i++)
            {
                var label = (TextBlock)Bands.Children[i];
                label.FontWeight = i == slot ? FontWeight.Bold : FontWeight.Normal;
                label.Opacity = i == slot ? 1 : .66;
            }
        }
        _calibration?.ShowReading(rms, slot, progress, BandColors[slot]);
    }

    private void NoInput(string message)
    {
        LiveBar.Value = 0;
        MeterInput.Text = message;
        MeterValue.Text = "—";
        RetryMeter.IsVisible = true;
    }

    private void CheckInput(object? sender, EventArgs e)
    {
        if (_meter?.IsMonitoring != true || Environment.TickCount64 - _lastReading > 5000 ||
            (_calibration != null && !_meter.IsCalibrating(AcceptSample)))
        {
            StopMeterWatch();
            NoInput("输入中断，请检查麦克风或重新连接。");
        }
    }

    private void RetryInput(object? sender, RoutedEventArgs e) => UpdateMeterWatch();
    private void AcceptSample(double rms, double seconds) => _calibration?.Sample(rms, seconds);

    private void StopMeterWatch()
    {
        _inputGuard.Stop();
        _inputGuard.Tick -= CheckInput;
        _calibration?.Interrupt();
        _meter?.Unwatch(ShowReading);
        _meter = null;
    }

    private void Calibrate(object? sender, RoutedEventArgs e)
    {
        if (IsRecordParamsLocked || _calibration != null) return;
        UpdateMeterWatch();
        if (_meter == null || _clockViewModel == null || TopLevel.GetTopLevel(this) is not Window owner)
        {
            Message("请检查麦克风和大屏时钟状态。");
            return;
        }
        var meter = _meter;
        if (!meter.BeginCalibration(AcceptSample))
        {
            Message("无法开始校准，请检查麦克风或是否已有校准任务。");
            return;
        }
        Message("");
        var scene = _settings.Scenes.Key;
        try
        {
            var panel = new CalibrationPanel(_settings, meter, CurrentSceneName);
            _calibration = panel;
            panel.Finished += (proposal, status) =>
            {
                if (_calibration != panel) return;
                _calibration = null;
                meter.EndCalibration(AcceptSample);
                if (proposal != null && _settings.Scenes.Key == scene && !IsRecordParamsLocked)
                    ChangeVolume(proposal);
                Message(status);
            };
            panel.Open(owner, _clockViewModel);
        }
        catch (Exception ex)
        {
            _calibration?.Interrupt();
            _calibration = null;
            meter.EndCalibration(AcceptSample);
            Helpers.BackgroundDiagnostics.Write("calibration-open", "action=show", ex);
            Message("无法打开校准界面，原阈值已保留。");
        }
    }

    private void Message(string text)
    {
        CalibrationMessage.Text = text;
        CalibrationMessage.IsVisible = text.Length != 0;
    }

    private void ReadStatistics(object? sender, RoutedEventArgs e)
    {
        StatisticsText.IsVisible = !StatisticsText.IsVisible;
        if (!StatisticsText.IsVisible) { SettingsBands.IsVisible = false; return; }
        if (_clockViewModel?.Statistics is { } stats)
        {
            StatisticsText.Text = (_clockViewModel.IsPreviousLesson ? "上次记录　" : "本节课　") + stats.Summary;
            SettingsBands.Update(stats);
            SettingsBands.IsVisible = true;
        }
        else
        {
            SettingsBands.IsVisible = false;
            StatisticsText.Text = "暂无课堂记录。进入有课的时段后开始统计。";
        }
    }
}
