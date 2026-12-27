using System.Diagnostics;
using System.Text;
using Avalonia;
using ClassIsland.Core;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.ViewModels;

namespace EveningSelfStudyClock.Helpers;

// 仅保留显示所需的值。快照不持有窗口、位图、设备对象或配置文件。
internal sealed record BackdropSnapshot(bool Ready, bool Loading, GlassMode Mode, bool Reduced,
    long OpticalBytes, int Batches, int Panels, string? LastChange);

internal sealed class ClockDiagnostics
{
    internal sealed record Row(string Label, string Value);
    internal List<Row> Runtime { get; } = [];
    internal List<Row> Display { get; } = [];
    internal List<Row> Devices { get; } = [];
    internal DateTimeOffset Timestamp { get; } = DateTimeOffset.Now;

    internal string Summary()
    {
        var text = new StringBuilder("大屏时钟诊断").AppendLine().AppendLine($"采集时间 = {Timestamp:O}");
        foreach (var item in Runtime.Concat(Display).Concat(Devices))
            text.AppendLine($"{item.Label} = {item.Value}");
        text.AppendLine("内存统计范围为整个 ClassIsland 进程，界面停顿统计范围为大屏显示期间一至三十秒的响应间隔。");
        return text.ToString();
    }

    internal static async Task<ClockDiagnostics> CaptureAsync(PluginSettings settings, string scene,
        FullScreenClockViewModel? clock)
    {
        var report = new ClockDiagnostics();
        report.Runtime.Add(new("插件版本", PluginVersion.Current));
        report.Runtime.Add(new("ClassIsland", AppBase.AppVersion));
        report.Runtime.Add(new("操作系统", Environment.OSVersion.VersionString));
        report.Runtime.Add(new("当前场景", scene));
        var screen = clock?.ReadDiagnostics(report);
        if (clock == null) report.Runtime.Add(new("大屏状态", "未连接到大屏服务"));
        var region = settings.DisplayRegion;
        var side = region == 1 ? "左半屏" : "右半屏";
        report.Display.Add(new("显示区域", region == 0 ? "全屏" : $"{side} · {settings.VisibleWidthPercent:0.#}%"));
        report.Display.Add(new("时钟亮度", $"{settings.ClockBrightness}%"));
        var enabled = settings.BackgroundEnabled;
        var file = enabled ? settings.BackgroundImageFile : null;
        var configured = (GlassMode)settings.GlassMode;
        var fallback = settings.AutoGlassFallback;
        var recovery = settings.AutoGlassRecovery;
        report.Devices.Add(new("计数设置", settings.RecordingEnabled ? $"已开启 · V{settings.NoiseAlgorithmVersion}" : "已暂停"));
        report.Devices.Add(new("飞书推送", !settings.EnableFeishuNotify ? "未开启" :
            string.IsNullOrWhiteSpace(settings.FeishuWebhookUrl) ? "未配置地址" : "已配置，未测试连接"));

        // 只在用户查看或导出时采样。文件头读取不解码原图，也不重新生成玻璃。
        await Task.Run(() =>
        {
            try
            {
                using var process = Process.GetCurrentProcess();
                report.Runtime.Add(new("进程专用内存", $"{process.PrivateMemorySize64 / 1048576d:F1} MiB"));
                report.Runtime.Add(new("托管内存", $"{GC.GetTotalMemory(false) / 1048576d:F1} MiB"));
            }
            catch (Exception) { report.Runtime.Add(new("进程内存", "暂时无法读取")); }

            var path = BackgroundImageStore.ResolvePath(file);
            report.AddBackground(enabled, path != null, path == null ? null : ImageHeader.ReadSize(path),
                configured, fallback, recovery, screen);
        });
        return report;
    }

    internal void AddBackground(bool enabled, bool found, PixelSize? size, GlassMode configured,
        bool fallback, bool recovery, BackdropSnapshot? screen)
    {
        if (!enabled || !found || screen is { Ready: false })
        {
            Display.Add(new("背景", !enabled ? "默认纯色" : !found ? "纯色背景（未找到背景图片）" :
                screen!.Loading ? "自定义背景加载中" : "纯色背景（图片加载失败）"));
            return;
        }

        Display.Add(new("背景", "自定义背景"));
        Display.Add(new("原图尺寸", size is { } px ? $"{px.Width} × {px.Height}" : "无法读取尺寸"));
        Display.Add(new("设置玻璃档位", GlassModeNames.Name(configured)));
        if (screen == null)
            Display.Add(new("实际玻璃档位", "大屏未显示，暂无运行数据"));
        else
        {
            var quality = screen.Reduced ? "（清晰度已降低）" : "";
            Display.Add(new("实际玻璃档位", GlassModeNames.Name(screen.Mode) + quality));
            if (screen.LastChange != null) Display.Add(new("最近自动调整", screen.LastChange));
            if (configured != GlassMode.Off)
            {
                Display.Add(new("背景光学缓存", $"{screen.OpticalBytes / 1048576d:F1} MiB"));
                if (configured == GlassMode.Liquid)
                    Display.Add(new("窗口累计渲染", $"{screen.Batches} 批 · {screen.Panels} 块玻璃"));
            }
        }
        if (configured is GlassMode.Liquid or GlassMode.Frosted)
            Display.Add(new("自动降级", !fallback ? "关闭" : recovery ? "开启 · 允许自动恢复" : "开启 · 不自动恢复"));
    }
}
