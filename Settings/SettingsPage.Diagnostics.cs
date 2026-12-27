using Avalonia.Controls;
using Avalonia.Interactivity;
using EveningSelfStudyClock.Helpers;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    private const string DiagnosticsCategory = "诊断中心";
    private int _reportRequest;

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
