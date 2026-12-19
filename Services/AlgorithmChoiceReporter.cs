using System.Net.Http;
using System.Text;
using System.Text.Json;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;

namespace EveningSelfStudyClock.Services;

public static class AlgorithmChoiceReporter
{
    /// <summary>统计接口地址。留空表示不上传；填入后需能接收 JSON POST。</summary>
    private const string Endpoint = "http://8.163.3.201:8080/algorithm-choice";

    public static readonly DateTimeOffset CollectionEnd = SatisfactionPrompt.EndExclusive.AddTicks(-1);
    public static bool IsCollectionOpen => DateTimeOffset.UtcNow <= CollectionEnd;

    // 仅在界面线程读取设置。不同请求串行发送，发送时发生的变化在结束后再检查。
    private static bool _busy, _pending;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static void TrySend(PluginSettings settings)
    {
        var dispatcher = Avalonia.Threading.Dispatcher.UIThread;
        if (!dispatcher.CheckAccess()) { dispatcher.Post(() => TrySend(settings)); return; }
        if (!settings.ShareAlgorithmChoice || !IsCollectionOpen || string.IsNullOrWhiteSpace(Endpoint)) return;
        if (_busy) { _pending = true; return; }
        var now = DateTimeOffset.UtcNow;
        var today = SatisfactionPrompt.ReportDate(now);
        var reason = SatisfactionPrompt.UploadReason(settings, now);
        if (reason is null) return;
        var algorithm = settings.NoiseAlgorithmVersion;
        var satisfaction = settings.Satisfaction;
        if (string.IsNullOrWhiteSpace(settings.DeviceId))
        {
            settings.DeviceId = Guid.NewGuid().ToString("N");
            try { Plugin.SaveSettings(); }
            catch (Exception ex) { BackgroundDiagnostics.Write("upload-id-save", ex.GetType().Name); return; }
        }
        var json = JsonSerializer.Serialize(new
        {
            deviceId = settings.DeviceId, algorithm, pluginVersion = PluginVersion.Current,
            satisfaction, reason, at = DateTimeOffset.UtcNow
        });
        _busy = true;
        _ = SendAsync();

        async Task SendAsync()
        {
            var success = false;
            try
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await Client.PostAsync(Endpoint, content).ConfigureAwait(false);
                success = response.IsSuccessStatusCode;
                if (!success) BackgroundDiagnostics.Write("upload-status", ((int)response.StatusCode).ToString());
            }
            catch (Exception ex) { BackgroundDiagnostics.Write("upload-failed", ex.GetType().Name); }
            dispatcher.Post(() =>
            {
                _busy = false;
                if (success)
                {
                    settings.LastReportedAlgorithmVersion = algorithm;
                    settings.LastReportedSatisfaction = satisfaction;
                    settings.LastReportedReportDate = today;
                }
                if (!_pending) return;
                _pending = false;
                TrySend(settings);
            });
        }
    }
}
