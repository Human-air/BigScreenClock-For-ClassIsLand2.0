using System.Globalization;
using System.Text;

namespace EveningSelfStudyClock.Services;

// 按测试会话导出。旧版记录缺少的帧率留空，避免把未采样误判为零帧。
internal sealed record PerformanceSummary(string Text, string Csv, int Count)
{
    internal const string CsvHeader = "采样时间UTC,会话,版本,采样毫秒,宽,高,显示区域,自定义背景,设定档位,实际档位,降低清晰度,光学缓存KiB,玻璃烘焙批次,玻璃块数,背景构建次数,界面采样数,间隔至少45毫秒,间隔至少100毫秒,最长间隔毫秒,动画采样数,动画间隔至少45毫秒,二代回收次数,进程专用KiB,托管KiB,界面平均FPS,界面最低秒FPS";

    private sealed record Sample(DateTimeOffset Time, string Run, string Version, int Duration,
        int Width, int Height, int Region, int Glass, bool Reduced, int Cache, int Batches, int Panels,
        int Builds, int Gaps, int LongGaps, int MaxGap, int Motion, int MotionGaps, int Gen2,
        int Private, int Managed, int? Average, int? Minimum, string CsvLine);

    private static Sample? Parse(string line)
    {
        var c = line.Split(',');
        if (c.Length is not (24 or 26) ||
            !DateTimeOffset.TryParse(c[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ||
            !Guid.TryParseExact(c[1], "N", out _) ||
            c[2].Length > 24 || !Helpers.PluginVersion.IsDevelopment(c[2]) ||
            !bool.TryParse(c[7], out var custom) || !bool.TryParse(c[10], out var reduced)) return null;
        Span<int> n = stackalloc int[26];
        for (var i = 3; i < c.Length; ++i)
        {
            if (i is 7 or 10) continue;
            if (!int.TryParse(c[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) return null;
        }
        if (n[3] == 0 || n[6] > 2 || n[9] > 3) return null;
        c[0] = time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        c[7] = custom.ToString();
        c[10] = reduced.ToString();
        return new(time.ToOffset(TimeSpan.FromHours(8)), c[1], c[2], n[3], n[4], n[5], n[6],
            custom ? n[9] : -1, reduced, n[11], n[12], n[13], n[14], n[16], n[17], n[18], n[19],
            n[20], n[21], n[22], n[23], c.Length == 26 ? n[24] : null, c.Length == 26 ? n[25] : null,
            string.Join(",", c) + (c.Length == 24 ? ",," : ""));
    }

    internal static PerformanceSummary? Read(string? folder, string? activeRun)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        var rows = new List<Sample>();
        foreach (var name in new[] { "clock-performance-fps-previous.csv", "clock-performance-fps.csv",
                                      "clock-performance-previous.csv", "clock-performance.csv" })
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) continue;
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 3 * 1024 * 1024) continue;
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length > 600 || Parse(line) is not { } row || (activeRun != null && activeRun != row.Run)) continue;
                rows.Add(row);
            }
        }
        if (rows.Count == 0) return null;
        var last = rows.MaxBy(r => r.Time)!;
        rows.RemoveAll(r => r.Run != last.Run);
        rows.Sort((a, b) => a.Time.CompareTo(b.Time));
        var csv = new StringBuilder().AppendLine(CsvHeader);
        foreach (var sample in rows) csv.AppendLine(sample.CsvLine);
        var first = rows[0];
        var start = first.Time.AddMilliseconds(-first.Duration);
        var duration = rows.Sum(r => (long)r.Duration);
        var worst = rows.MaxBy(r => r.MaxGap)!;
        var peak = rows.MaxBy(r => r.Private)!;
        var display = last.Region switch { 1 => "左半屏", 2 => "右半屏", _ => "全屏" };
        var glass = last.Glass switch { -1 => "纯色", 0 => "无玻璃", 1 => "半透明", 2 => "磨砂", _ => "液态玻璃" };
        var rate = rows.All(r => r.Average.HasValue)
            ? $"界面 FPS 均值 {rows.Sum(r => (long)r.Average!.Value * r.Duration) / (double)duration:F1}，最低秒值 {rows.Min(r => r.Minimum)}"
            : "此版本未记录帧率";
        static long MiB(int kib) => (long)Math.Round(kib / 1024d);
        var summary = string.Join(Environment.NewLine,
            $"大屏时钟 {last.Version} · {rows.Count} 条",
            $"{start:MM-dd HH:mm} 至 {last.Time:MM-dd HH:mm}（北京时间）",
            $"最后 {last.Width}×{last.Height} {display} {glass}{(last.Reduced ? "（降清晰度）" : "")}",
            rate,
            $"响应 ≥45ms {rows.Sum(r => (long)r.Gaps)} 次，≥100ms {rows.Sum(r => (long)r.LongGaps)} 次",
            $"最长 {worst.MaxGap}ms（{worst.Time:HH:mm} 记录）",
            $"动画慢响应 {rows.Sum(r => (long)r.MotionGaps)}/{rows.Sum(r => (long)r.Motion)}",
            $"CI 专用内存 {MiB(first.Private)} → {MiB(last.Private)} MiB",
            $"峰值 {MiB(peak.Private)} MiB（{peak.Time:HH:mm}），托管峰值 {MiB(rows.Max(r => r.Managed))} MiB",
            $"光学缓存峰值 {MiB(rows.Max(r => r.Cache))} MiB，二代回收 {rows.Sum(r => (long)r.Gen2)} 次",
            $"背景构建 {rows.Sum(r => (long)r.Builds)} 次，玻璃 {rows.Sum(r => (long)r.Batches)} 批共 {rows.Sum(r => (long)r.Panels)} 块");
        return new PerformanceSummary(summary, csv.ToString(), rows.Count);
    }
}
