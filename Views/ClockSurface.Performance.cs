using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;

namespace EveningSelfStudyClock.Views;

public partial class ClockSurface
{
    private long _hudLastSample, _hudMaxDelay;
    private double _hudCpuMs;
    private int _hudGeneration;
    private bool _hudBusy;
    private readonly UiFrameMeter _frameMeter = new();
    private FrameRateWindow _hudRate;

    private void UpdateFrameSource() => _frameMeter.SetSource(
        (PerformanceOverlay.IsVisible || _trial?.Running == true) && !IsPreview ? TopLevel.GetTopLevel(this) : null);

    private void SetPerformanceOverlay(bool enabled)
    {
        _hudGeneration++;
        _hudLastSample = _hudMaxDelay = 0;
        _hudCpuMs = -1;
        PerformanceOverlay.IsVisible = enabled && !IsPreview;
        UpdateFrameSource();
        if (!PerformanceOverlay.IsVisible) return;
        var now = Environment.TickCount64;
        _hudRate.Reset(now, _frameMeter.Frames);
        HudFps.Text = HudCpu.Text = HudMemory.Text = HudDelay.Text = "—";
        SamplePerformance(now, 0);
    }

    // 与掉帧检测共用界面计时器。间隔是 UI 响应指标，不冒充 GPU 实际输出帧率。
    private async void SamplePerformance(long now, long gap)
    {
        if (_hudRate.Sample(now, _frameMeter.Frames) is { } rate) HudFps.Text = $"{rate} FPS";
        _hudMaxDelay = Math.Max(_hudMaxDelay, gap);
        if (_hudBusy || _hudLastSample != 0 && now - _hudLastSample < 1000) return;
        var generation = _hudGeneration;
        var elapsed = now - _hudLastSample;
        _hudLastSample = now;
        HudDelay.Text = _hudMaxDelay > 0 ? $"{_hudMaxDelay} ms" : "—";
        _hudMaxDelay = 0;

        var top = HeaderGrid.TranslatePoint(new Point(0, HeaderGrid.Bounds.Height), this)?.Y ?? 70;
        var right = Shell.TranslatePoint(new Point(Shell.Bounds.Width, 0), this)?.X ?? Bounds.Width;
        var x = Math.Max(0, right - Shell.Bounds.Width);
        PerformanceOverlay.Margin = new Thickness(x + 14, Math.Clamp(top + 14, 12, Math.Max(12, Bounds.Height - 196)),
            Math.Max(0, Bounds.Width - right) + 24, 12);
        var state = Backdrop.ReadDiagnostics();
        var custom = Plugin.Settings?.BackgroundEnabled == true && Backdrop.HasWallpaper;
        HudBackground.Text = !custom ? "默认纯色" : state.Ready ? "自定义背景"
            : state.Loading ? "加载中" : "图片不可用";
        HudGlassLabel.IsVisible = HudGlass.IsVisible = custom && state.Ready;
        HudCacheLabel.IsVisible = HudCache.IsVisible = custom && state.Ready && state.Mode != GlassMode.Off;
        if (HudGlass.IsVisible)
            HudGlass.Text = GlassModeNames.Name(state.Mode) + (state.Reduced ? " · 降清晰度" : "");
        if (HudCache.IsVisible) HudCache.Text = $"{state.OpticalBytes / 1048576d:F1} MiB";
        _hudBusy = true;
        try
        {
            var sample = await Task.Run(() =>
            {
                using var process = Process.GetCurrentProcess();
                return (Cpu: process.TotalProcessorTime.TotalMilliseconds, Private: process.PrivateMemorySize64);
            });
            if (generation != _hudGeneration) return;
            if (_hudCpuMs >= 0 && elapsed > 0)
                HudCpu.Text = $"{Math.Clamp((sample.Cpu - _hudCpuMs) / elapsed / Environment.ProcessorCount, 0, 1):P0}";
            _hudCpuMs = sample.Cpu;
            HudMemory.Text = $"{sample.Private / 1048576d:F0} MiB";
        }
        catch
        {
            if (generation == _hudGeneration) HudCpu.Text = HudMemory.Text = "—";
            _hudCpuMs = -1;
        }
        finally { _hudBusy = false; }
    }
}
