using Avalonia.Interactivity;
using Avalonia.Threading;
using EveningSelfStudyClock.NoiseDetection;
using EveningSelfStudyClock.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    private enum Phase { Idle, Ready, Quiet, Waiting, Talking, Review }
    private Phase _phase;
    private readonly List<double> _quiet = [], _talking = [];
    private DecibelMeterService? _meter;
    private RoomCalibration? _proposal;
    private double _elapsed;
    private long _deadline;
    private DispatcherTimer? _timeout;

    private void Calibrate(object? sender, RoutedEventArgs e)
    {
        if (IsRecordParamsLocked)
        {
            EndCalibration("请先解锁记录参数。");
            return;
        }
        switch (_phase)
        {
            case Phase.Idle:
                _phase = Phase.Ready;
                CalibrationButton.Content = "开始安静采样";
                CancelCalibration.IsVisible = true;
                Message("先保持安静，再正常交流，各采样 20 秒。期间暂停计数和统计，只分析音量，不保存录音。");
                break;
            case Phase.Ready:
                _meter = Plugin.ServiceProvider?.GetService<DecibelMeterService>();
                if (_meter == null || !_meter.BeginCalibration(AcceptSample))
                {
                    EndCalibration("无法开始校准，请检查麦克风或其他正在进行的校准。");
                    return;
                }
                _timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _timeout.Tick += CheckInput;
                _timeout.Start();
                StartPhase(Phase.Quiet);
                break;
            case Phase.Waiting:
                StartPhase(Phase.Talking);
                break;
            case Phase.Review when _proposal is { } result:
                _settings.DecibelQuietThreshold = result.Quiet;
                _settings.DecibelGoodThreshold = result.Good;
                _settings.DecibelNormalThreshold = result.Normal;
                _settings.DecibelNoisyThreshold = result.Noisy;
                NotifyThresholdsChanged();
                EndCalibration("已应用建议阈值，可在下方微调。");
                break;
        }
    }

    private void StartPhase(Phase phase)
    {
        _phase = phase;
        _elapsed = 0;
        _deadline = Environment.TickCount64 + 35000;
        CalibrationProgress.Value = 0;
        CalibrationProgress.IsVisible = true;
        CalibrationButton.IsVisible = false;
        CancelCalibration.Content = "停止采样";
        Message(phase == Phase.Quiet ? "请保持教室安静 20 秒。" : "请保持正常交流 20 秒。");
    }

    private void CheckInput(object? sender, EventArgs e)
    {
        if (_meter?.IsCalibrating(AcceptSample) != true || Environment.TickCount64 >= _deadline)
            EndCalibration("采样中断或等待超时，已恢复原设置。");
    }

    private void AcceptSample(double rms, double seconds)
    {
        if (_phase is not (Phase.Quiet or Phase.Talking)) return;
        (_phase == Phase.Quiet ? _quiet : _talking).Add(rms);
        _elapsed += seconds;
        CalibrationProgress.Value = _elapsed;
        if (_elapsed < 20 - 1e-6) return;
        CalibrationProgress.IsVisible = false;
        CalibrationButton.IsVisible = true;
        if (_phase == Phase.Quiet)
        {
            CancelCalibration.Content = "取消";
            _phase = Phase.Waiting;
            _deadline = Environment.TickCount64 + 60000;
            CalibrationButton.Content = "开始交流采样";
            Message("安静采样完成。请在一分钟内开始正常交流采样，等待期间计数仍暂停。");
            return;
        }

        _proposal = RoomCalibration.Estimate(_quiet, _talking);
        ReleaseInput();
        if (_proposal is not { } p)
        {
            EndCalibration("两次音量太接近或输入异常，请检查麦克风后重试。原阈值已保留。");
            return;
        }
        CancelCalibration.Content = "取消";
        _phase = Phase.Review;
        CalibrationButton.Content = "应用建议";
        Message($"已恢复检测。建议阈值　安静 {p.Quiet:F4}　良好 {p.Good:F4}　一般 {p.Normal:F4}　吵闹 {p.Noisy:F4}");
    }

    private void Message(string text)
    {
        CalibrationMessage.Text = text;
        CalibrationMessage.IsVisible = text.Length != 0;
    }

    private void ReleaseInput()
    {
        _timeout?.Stop();
        _timeout = null;
        _meter?.EndCalibration(AcceptSample);
        _meter = null;
        _quiet.Clear();
        _talking.Clear();
    }

    private void CancelCalibrationClick(object? sender, RoutedEventArgs e) => EndCalibration();

    private void EndCalibration(string status = "")
    {
        ReleaseInput();
        _proposal = null;
        _phase = Phase.Idle;
        CalibrationButton.Content = "环境校准";
        CalibrationButton.IsVisible = true;
        CancelCalibration.Content = "取消";
        CancelCalibration.IsVisible = CalibrationProgress.IsVisible = false;
        Message(status);
    }

    private void ReadStatistics(object? sender, RoutedEventArgs e)
    {
        StatisticsText.IsVisible = !StatisticsText.IsVisible;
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
