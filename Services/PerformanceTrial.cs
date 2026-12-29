using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Globalization;
using Avalonia;
using Avalonia.Threading;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;

namespace EveningSelfStudyClock.Services;

// 开发版的本地性能记录。每次进入大屏需手动开始，不写入用户设置。
internal sealed class PerformanceTrial : INotifyPropertyChanged
{
    private readonly Action<bool> _showBadge;
    private readonly Func<bool> _visible;
    private bool _running;
    private long _start, _last;
    private FrameRateWindow _rate;
    private bool _saving;
    private int _saved;
    private int _total, _gaps45, _gaps100, _maxGap, _motionTicks, _motionGaps;
    private int _builds, _panels, _backgrounds, _gen2;
    private string _run = "";
    public string Status { get; private set; } = "尚未开始测试";
    public string ButtonText => Running ? "停止测试" : "开始性能测试";
    internal bool Running => _running;
    internal string? RunForExport => _run.Length == 0 ? null : _run;
    internal Task PendingWrite { get; private set; } = Task.CompletedTask;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal PerformanceTrial(Func<bool> visible, Action<bool> showBadge)
    {
        _visible = visible;
        _showBadge = showBadge;
    }

    // 新版单独存放，保留旧版测试记录供导出。两份各约 2 MiB 轮换。
    private static bool SaveLocal(string row)
    {
        try
        {
            if (string.IsNullOrEmpty(Plugin.ConfigFolder)) return false;
            var file = Path.Combine(Plugin.ConfigFolder, "clock-performance-fps.csv");
            Directory.CreateDirectory(Plugin.ConfigFolder);
            if (File.Exists(file) && new FileInfo(file).Length >= 2 * 1024 * 1024)
                File.Move(file, Path.Combine(Plugin.ConfigFolder, "clock-performance-fps-previous.csv"), true);
            using var writer = new StreamWriter(file, true, new UTF8Encoding(true));
            if (writer.BaseStream.Length == 0)
                writer.WriteLine(PerformanceSummary.CsvHeader);
            writer.WriteLine(row);
            return true;
        }
        catch (Exception) { return false; }
    }

    private void Notify(string message)
    {
        Status = message;
        PropertyChanged?.Invoke(this, new(nameof(Status)));
        PropertyChanged?.Invoke(this, new(nameof(ButtonText)));
    }

    internal void Toggle(long now, BackdropSnapshot backdrop, int backgrounds, long frames)
    {
        if (Running) { Stop(); return; }
        if (!_visible()) return;
        _running = true;
        _run = Guid.NewGuid().ToString("N");
        _saved = 0;
        Reset(now, backdrop, backgrounds, frames);
        _showBadge(true);
        Notify("正在测试，满一分钟后可导出诊断包");
    }

    internal void Stop()
    {
        if (!Running) return;
        _running = false;
        _showBadge(false);
        Notify(_saving ? "测试已停止，正在保存最后一条记录" : $"测试已停止，已保存 {_saved} 条记录");
    }

    private void Reset(long now, BackdropSnapshot backdrop, int backgrounds, long frames)
    {
        _last = _start = now;
        _rate.Reset(now, frames);
        _total = _gaps45 = _gaps100 = _maxGap = _motionTicks = _motionGaps = 0;
        _builds = backdrop.Batches;
        _panels = backdrop.Panels;
        _backgrounds = backgrounds;
        _gen2 = GC.CollectionCount(2);
    }

    // 复用现有 UI 计时器。这里只计回调间隔，不将它换算成硬件帧率。
    internal bool Observe(long now, bool motion, long frames)
    {
        if (!Running) return false;
        _rate.Sample(now, frames);
        var gap = now - _last;
        _last = now;
        if (gap is > 0 and <= 30000)
        {
            _total++;
            if (gap >= 45) _gaps45++;
            if (gap >= 100) _gaps100++;
            if (gap > _maxGap) _maxGap = (int)gap;
            if (motion) { _motionTicks++; if (gap >= 45) _motionGaps++; }
        }
        return !_saving && now - _start >= 60_000;
    }

    internal void Report(long now, BackdropSnapshot backdrop, int backgrounds, PixelSize size,
        int region, bool custom, int configured, long frames)
    {
        if (_saving || !Running || now - _start < 60_000) return;
        if (!_visible()) { Stop(); return; }
        var at = DateTime.UtcNow;
        var avgUiFps = _rate.Average(now, frames);
        var interval = new
        {
            run = _run, version = PluginVersion.Current, elapsedMs = now - _start,
            width = size.Width, height = size.Height, region, custom,
            glass = custom ? configured : 0, actual = custom ? (int)backdrop.Mode : 0,
            reduced = custom && backdrop.Reduced, cacheKiB = backdrop.OpticalBytes / 1024,
            batches = backdrop.Batches - _builds, panels = backdrop.Panels - _panels,
            backgrounds = backgrounds - _backgrounds, ticks = _total,
            gaps45 = _gaps45, gaps100 = _gaps100, maxGapMs = _maxGap,
            motionTicks = _motionTicks, motionGaps45 = _motionGaps, gen2 = GC.CollectionCount(2) - _gen2,
            avgUiFps, minUiFps = _rate.Minimum ?? avgUiFps
        };
        Reset(now, backdrop, backgrounds, frames);
        _saving = true;
        Notify("正在保存性能记录");
        PendingWrite = Task.Run(() =>
        {
            var saved = false;
            try
            {
                using var process = Process.GetCurrentProcess();
                var privateKiB = process.PrivateMemorySize64 / 1024;
                var managedKiB = GC.GetTotalMemory(false) / 1024;
                var row = string.Join(",", at.ToString("O", CultureInfo.InvariantCulture), interval.run,
                    PluginVersion.IsDevelopment(interval.version) ? interval.version : "unknown",
                    interval.elapsedMs, interval.width, interval.height, interval.region, interval.custom,
                    interval.glass, interval.actual, interval.reduced, interval.cacheKiB, interval.batches,
                    interval.panels, interval.backgrounds, interval.ticks, interval.gaps45, interval.gaps100,
                    interval.maxGapMs, interval.motionTicks, interval.motionGaps45, interval.gen2,
                    privateKiB, managedKiB, interval.avgUiFps, interval.minUiFps);
                saved = SaveLocal(row);
            }
            catch (Exception) { }
            Dispatcher.UIThread.Post(() =>
            {
                _saving = false;
                if (_run != interval.run) return;
                if (saved) _saved++;
                Notify(!saved ? "本地保存失败，请检查插件配置目录" : Running
                    ? $"已保存 {_saved} 条 · 本分钟平均 {interval.avgUiFps} FPS，最低 {interval.minUiFps} FPS"
                    : $"测试已停止，已保存 {_saved} 条记录");
            });
        });
    }
}
