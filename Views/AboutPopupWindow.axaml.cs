using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using EveningSelfStudyClock.Helpers;

namespace EveningSelfStudyClock.Views;

/// <summary>
/// 关于窗口：显示制作者、版本号（正式 / 测试 / 开发版）、项目仓库与演示视频链接。
/// 60 秒自动关闭，点击窗口外（失焦）也会关闭。
///
/// 配色与课表一致：暗底白字 / 亮底黑字。
/// </summary>
public partial class AboutPopupWindow : Window
{
    private const string RepoUrl = "https://github.com/Human-air/BigScreenClock-For-ClassIsLand2.0";

    private const string VideoUrl =
        "https://www.bilibili.com/video/BV1b7tH6EEmj/?spm_id_from=333.1387.homepage.video_card.click&vd_source=672e65ac988bbb49080779dccc57cdb2";

    /// <summary>从插件目录的 manifest.yml 动态读取版本号，不再写死（避免升级后忘记同步）。</summary>
    private static readonly string PluginVersionText =
        PluginVersion.Current.Length > 0 ? PluginVersion.Current : "未知";

    private readonly VisualTween _reveal = new();
    private readonly DispatcherTimer _autoCloseTimer;
    private long _openedAt = Environment.TickCount64;
    internal bool CanDismissFromOutside => Environment.TickCount64 - _openedAt >= 500;

    internal event Action<double>? RevealProgress;

    public AboutPopupWindow() : this(light: false) { }

    public AboutPopupWindow(bool light)
    {
        InitializeComponent();

        ApplyTheme(light);

        // 只在窗口内缩放面板，避免动画影响半屏窗口定位。
        var scale = new ScaleTransform();
        PanelBorder.RenderTransform = scale;
        PanelBorder.RenderTransformOrigin = Avalonia.RelativePoint.Center;
        PanelBorder.Opacity = 0;
        Opened += (_, _) => _openedAt = Environment.TickCount64;
        Opened += (_, _) => _reveal.Start(PanelBorder, 360, progress =>
        {
            scale.ScaleX = scale.ScaleY = .92 + .08 * progress;
            PanelBorder.Opacity = progress;
            RevealProgress?.Invoke(progress);
        });

        // 版本号 + 版本类型：
        //   五位（如 1.1.1.10.6）= 本机开发版，构建时自动盖号，不对外发布；
        //   四位一律是正式版（第 4 位非 0 也是正式版）。
        VersionNumberText.Text = $"版本号：{PluginVersionText}";
        var (type, color) = VersionKind(PluginVersionText, light);
        VersionTypeText.Text = type;
        VersionTypeText.Foreground = new SolidColorBrush(Color.Parse(color));

        RepoLinkText.PointerPressed += (_, _) => OpenUrl(RepoUrl);
        VideoLinkText.PointerPressed += (_, _) => OpenUrl(VideoUrl);

        // 60 秒自动关闭
        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _autoCloseTimer.Tick += (_, _) => Close();
        _autoCloseTimer.Start();

        // Esc 关闭。窗口里没有可聚焦的控件，按键会直接落到窗口本身。
        // 必须自己接这个键：以前没人处理，Esc 在关于窗口上等于没按，大屏那层蒙版也就一直挂着。
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };

        // 点击窗口外 → 失焦 → 关闭（加 0.5 秒宽限期，避免刚显示就误关）
        Deactivated += (_, _) =>
        {
            if (CanDismissFromOutside) Close();
        };
        Closed += (_, _) =>
        {
            _reveal.Stop();
            _autoCloseTimer.Stop();
        };
    }

    private void ApplyTheme(bool light)
    {
        PanelBorder.Background = light ? Brushes.White : Brushes.Black;

        // 圆角边上压一道极淡的描边：亮底上白面板才不会糊进亮背景里
        PanelBorder.BorderBrush = new SolidColorBrush(light
            ? Color.FromArgb(0x24, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));

        var title = light ? Color.FromRgb(0x14, 0x14, 0x14) : Colors.White;
        var body = light ? Color.FromArgb(0xCC, 0x14, 0x14, 0x14) : Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF);
        var faint = light ? Color.FromArgb(0xAA, 0x00, 0x00, 0x00) : Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF);
        var link = light ? Color.FromRgb(0x00, 0x66, 0xCC) : Color.FromRgb(0x6C, 0xB6, 0xFF);
        var divider = light ? Color.FromArgb(0x40, 0x00, 0x00, 0x00) : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF);

        TitleIcon.Foreground = new SolidColorBrush(title);
        TitleText.Foreground = new SolidColorBrush(title);
        VersionNumberText.Foreground = new SolidColorBrush(title);
        AuthorText.Foreground = new SolidColorBrush(body);
        HintText.Foreground = new SolidColorBrush(faint);
        RepoLinkText.Foreground = new SolidColorBrush(link);
        VideoLinkText.Foreground = new SolidColorBrush(link);
        DividerLine.Fill = new SolidColorBrush(divider);
    }

    /// <summary>版本类型徽标：五位 = 开发版；四位一律正式版（第 4 位非 0 也是正式版）。</summary>
    private static (string Text, string Color) VersionKind(string version, bool light)
    {
        var parts = version.Split('.');
        if (parts.Length >= 5) return ("开发版", light ? "#914900" : "#ffad42");
        return ("正式版", light ? "#206130" : "#71d882");
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }
}
