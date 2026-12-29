using Avalonia.Controls;
using Avalonia.Interactivity;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Services;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    private const string DiagnosticsCategory = "诊断中心";
    private int _reportRequest;

    public bool ShowPerformanceOverlay
    {
        get => _settings.ShowPerformanceOverlay;
        set => _settings.ShowPerformanceOverlay = value;
    }
    private Action? _toggleTrial;

    internal void ConnectTrial(Services.PerformanceTrial trial, Action toggle)
    {
        TrialControls.DataContext = trial;
        TrialControls.IsVisible = true;
        _toggleTrial = toggle;
    }

    private void ToggleTrial_Click(object? sender, RoutedEventArgs e) => _toggleTrial?.Invoke();

    private async Task<(byte[] Bytes, int Count)> BuildDiagnosticsArchiveAsync(string summary)
    {
        var trial = TrialControls.DataContext as PerformanceTrial;
        var run = trial?.RunForExport;
        var folder = Plugin.ConfigFolder;
        // 刚停止测试时，最后一分钟可能还在写入。先等这一条落盘，再读取同一份数据生成摘要和明细。
        if (trial != null) await trial.PendingWrite;
        return await Task.Run(() =>
        {
            var performance = PerformanceSummary.Read(folder, run);
            return (BackgroundDiagnostics.CreateArchive(summary, performance), performance?.Count ?? 0);
        });
    }

    private void OpenDiagnostics(object? sender, RoutedEventArgs e) => Navigate(DiagnosticsCategory);
    private void RefreshReport_Click(object? sender, RoutedEventArgs e) => RefreshDiagnostics();

    private async Task<ClockDiagnostics> ReadReportAsync()
    {
        var request = ++_reportRequest;
        var report = await ClockDiagnostics.CaptureAsync(_settings, CurrentSceneName, _clockViewModel);
        if (request == _reportRequest && IsLoaded && Category == DiagnosticsCategory)
        {
            DiagnosticsTime.Text = $"采集于 {report.Timestamp:HH:mm:ss} · 点击刷新查看最新状态";
            DiagnosticsRuntime.ItemsSource = report.Runtime;
            DiagnosticsDisplay.ItemsSource = report.Display;
            DiagnosticsDevices.ItemsSource = report.Devices;
        }
        return report;
    }

    private async void RefreshDiagnostics()
    {
        RefreshReport.IsEnabled = false;
        DiagnosticsTime.Text = "正在读取运行状态…";
        DiagnosticsExportStatus.Text = "";
        try { await ReadReportAsync(); }
        catch { DiagnosticsTime.Text = "读取失败，请稍后刷新。"; }
        finally { RefreshReport.IsEnabled = true; }
    }

    private async void CopyReport_Click(object? sender, RoutedEventArgs e)
    {
        if (IsAppearanceLocked || sender is not Button button) return;
        button.IsEnabled = false;
        try
        {
            var report = await ReadReportAsync();
            if (IsAppearanceLocked || !IsLoaded) return;
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            {
                DiagnosticsExportStatus.Text = "剪贴板不可用，请导出诊断包。";
                return;
            }
            await clipboard.SetTextAsync(report.Summary());
            DiagnosticsExportStatus.Text = "已复制诊断摘要";
        }
        catch { DiagnosticsExportStatus.Text = "复制失败，请重试或导出诊断包。"; }
        finally { button.IsEnabled = true; }
    }
}
