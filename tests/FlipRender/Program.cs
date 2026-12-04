using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EveningSelfStudyClock.Views;

// 离屏（Headless + Skia）渲染真实 FlipDigit，验证半牌布局、文本落值与翻页切换，
// 不必拉起 ClassIsland 大屏。纯断言脚本，不进入插件产物。

try
{
Run();
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    File.WriteAllText(Path.Combine(Path.GetTempPath(), "fliprender-crash.txt"), ex.ToString());
    Environment.Exit(1);
    return;
}

static void Run()
{

AppBuilder.Configure<Application>()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .UseSkia()
    .SetupWithoutStarting();

int checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}

void Pump(Window window)
{
    using var cts = new CancellationTokenSource(20);
    try { Dispatcher.UIThread.MainLoop(cts.Token); }
    catch (OperationCanceledException) { }
    Dispatcher.UIThread.RunJobs();
    window.UpdateLayout();
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    Dispatcher.UIThread.RunJobs();
}

IReadOnlyList<TextBlock> Digits(FlipDigit digit) =>
    digit.GetVisualDescendants().OfType<TextBlock>().ToList();

// 上层翻入牌：翻牌过程中可见、静止时收起，且展开期间必须用不透明覆盖色（否则透出旧数字成叠影）。
Border Flap(FlipDigit digit) =>
    digit.GetVisualDescendants().OfType<Border>().First(b => b.Name == "FlapPlate");

// 后层常驻牌（上层翻入牌翻完应隐藏）。
IEnumerable<TextBlock> BackOnly(FlipDigit digit) =>
    digit.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.Name == "BackText");

var digit = new FlipDigit
{
    Width = 200,
    Height = 240,
    FontSize = 120,
    Foreground = Brushes.White,
    Digit = "7",
    CardBackground = new SolidColorBrush(Color.Parse("#2A2A35")),
    CardBorder = new SolidColorBrush(Color.Parse("#AAAAAA")),
    DividerBrush = new SolidColorBrush(Color.Parse("#888888")),
    PlateBackground = new SolidColorBrush(Color.Parse("#4A4A58")),
    FlapBackground = new SolidColorBrush(Color.Parse("#4A4A58")),
    FlapCoverBackground = Brushes.Black,
    ClockFontFamily = FontFamily.Parse("avares://EveningSelfStudyClock/Assets/Fonts/DSEG7Classic-Bold.ttf#DSEG7 Classic"),
    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
};

var root = new Grid();
root.Children.Add(digit);
var window = new Window { Width = 420, Height = 300, Content = root, Background = Brushes.Black };
window.Show();
Pump(window);

Check(digit.Bounds.Width > 0 && digit.Bounds.Height > 0, "card lays out with non-zero bounds");
var initialFrame = window.CaptureRenderedFrame();
initialFrame?.Save(Path.Combine(Path.GetTempPath(), "flip-digit-initial.png"));
var initial = Digits(digit);
Check(initial.Count == 2, "back plate and flap plate text blocks present");
Check(initial.All(t => t.Text == "7"), "initial digit rendered on both plates");
// 静止时翻动牌必须收起：两层牌各带一层底色，叠着会让牌面亮一档，也和翻牌结束后的颜色对不上。
Check(Flap(digit).Opacity < 0.05, "flap plate stays hidden while idle");

// 切到新值：上层翻入牌先带上新值展开。
digit.Digit = "3";
Pump(window);
Check(Digits(digit).Any(t => t.Text == "3"), "new digit lands on the incoming flap");
// 展开期间必须换成不透明覆盖色，否则后层旧数字透过半透明牌面显示出来（叠影）。
Check(Flap(digit).Opacity > 0.5, "flap plate is visible during the flip");
Check(ReferenceEquals(Flap(digit).Background, Brushes.Black), "flap uses the opaque cover while flipping");
// 留住翻到一半的那一帧，方便肉眼核对有没有新旧数字叠影。
window.CaptureRenderedFrame()?.Save(Path.Combine(Path.GetTempPath(), "flip-digit-midflip.png"));

// 等一段翻牌动画结束后，后层常驻牌应是新值；隐藏的上层牌不算在内。
Thread.Sleep(400);
Pump(window);
bool Visible(TextBlock t) => t.GetVisualAncestors().All(a => a.Opacity > 0.05);
Check(Digits(digit).Where(Visible).All(t => t.Text == "3"), "after flip settles, visible plate shows the new digit");
Check(Flap(digit).Opacity < 0.05, "flap plate hides again after settling");
Check(ReferenceEquals(Flap(digit).Background, digit.FlapBackground), "flap returns to the translucent plate colour");

// 遍历 0~9，任何一位都不能出现空白文本。
foreach (var d in "0123456789")
{
    digit.Digit = d.ToString();
    Pump(window);
}
Thread.Sleep(400);
Pump(window);
Check(Digits(digit).All(t => !string.IsNullOrEmpty(t.Text)), "no blank digit across 0-9");

// 截一张全亮数字 8 的离屏帧，核对半牌裁剪与数码管字形。
digit.Digit = "8";
Pump(window);
Thread.Sleep(400);
Pump(window);
// 回归守护：连发 0-9 后静止，后层常驻牌必须是最终值 8，
// 旧代际动画回调不得把数字覆盖成旧值、上层旧牌不得残留可见。
Check(BackOnly(digit).All(t => t.Text == "8"), "after rapid 0-9 cycling, back plate settles on 8");
var frame = window.CaptureRenderedFrame();
var pngPath = Path.Combine(Path.GetTempPath(), "flip-digit.png");
frame?.Save(pngPath);
Console.WriteLine("IMAGE " + pngPath);

window.Close();
Dispatcher.UIThread.RunJobs();

// 淡出模式（自定义背景 / 玻璃）：旧数字先退场，翻入牌后到，
// 且翻动牌不得换成不透明覆盖色——那在玻璃/背景上会是一块死色。
var fadeDigit = new FlipDigit
{
    Width = 200,
    Height = 240,
    FontSize = 120,
    Foreground = Brushes.White,
    Digit = "5",
    CardBackground = new SolidColorBrush(Color.Parse("#2A2A35")),
    CardBorder = new SolidColorBrush(Color.Parse("#AAAAAA")),
    DividerBrush = new SolidColorBrush(Color.Parse("#888888")),
    PlateBackground = new SolidColorBrush(Color.Parse("#4A4A58")),
    FlapBackground = new SolidColorBrush(Color.Parse("#4A4A58")),
    FlapCoverBackground = Brushes.Black,   // 淡出模式下必须被忽略
    FadeBeforeFlip = true,
    ClockFontFamily = FontFamily.Parse("avares://EveningSelfStudyClock/Assets/Fonts/DSEG7Classic-Bold.ttf#DSEG7 Classic"),
    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
};
var fadeRoot = new Grid();
fadeRoot.Children.Add(fadeDigit);
var fadeWindow = new Window { Width = 420, Height = 300, Content = fadeRoot, Background = Brushes.Black };
fadeWindow.Show();
Pump(fadeWindow);

fadeDigit.Digit = "6";
Pump(fadeWindow);          // 先让透明度过渡起跑
// 等淡出结束、翻入刚开始：这时旧数字必须已经完全看不见，牌上才带新数字。
Thread.Sleep(150);
Pump(fadeWindow);
var fadeBack = fadeDigit.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "BackText");
var fadeFlap = Flap(fadeDigit);
Check(fadeBack.Opacity < 0.05, "fade mode: old digit is fully gone before the flap unfolds");
Check(fadeFlap.Opacity > 0.05, "fade mode: the incoming flap is the one carrying the new digit");
Check(fadeBack.Text == "5" && Digits(fadeDigit).Any(t => t.Text == "6"),
    "fade mode: old digit stays on the hidden back plate while the flap brings the new one");
Check(!ReferenceEquals(fadeFlap.Background, Brushes.Black),
    "fade mode: flap keeps the translucent plate colour instead of an opaque cover");

Thread.Sleep(400);
Pump(fadeWindow);
Check(fadeBack.Text == "6" && fadeBack.Opacity > 0.95 && fadeFlap.Opacity < 0.05,
    "fade mode: settles on the new digit with the flap hidden again");
fadeWindow.Close();
Dispatcher.UIThread.RunJobs();

// 模拟真机：卡片不设宽高，放在横向 StackPanel 里靠内容撑开，核对 Bounds 是否塌成 0。
var auto = new FlipDigit
{
    FontSize = 120,
    Foreground = Brushes.White,
    Digit = "7",
    CardBackground = new SolidColorBrush(Color.Parse("#2A2A35")),
    CardBorder = new SolidColorBrush(Color.Parse("#AAAAAA")),
    DividerBrush = new SolidColorBrush(Color.Parse("#888888")),
    PlateBackground = new SolidColorBrush(Color.Parse("#4A4A58")),
    FlapBackground = new SolidColorBrush(Color.Parse("#4A4A58")),
    ClockFontFamily = FontFamily.Parse("avares://EveningSelfStudyClock/Assets/Fonts/DSEG7Classic-Bold.ttf#DSEG7 Classic"),
};
var hpanel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12 };
hpanel.Children.Add(auto);
var vb = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = hpanel };
var w2 = new Window { Width = 900, Height = 400, Content = vb, Background = Brushes.Black };
w2.Show();
Pump(w2);
// 回归守护：内部星号行曾在 Viewbox 无限高度测量下把期望高度喂到饱和值（2.8 亿），
// 整牌被等比缩成一条看不见的线。这里断言期望尺寸有限、Viewbox 实际宽度非零。
Check(auto.DesiredSize.Height is > 0 and < 1000, "card desired height stays finite under viewbox");
Check(vb.Bounds.Width > 10, "viewbox lays the card out at a visible width");
w2.CaptureRenderedFrame()?.Save(Path.Combine(Path.GetTempPath(), "flip-auto.png"));
w2.Close();
Dispatcher.UIThread.RunJobs();

Console.WriteLine($"PASS: {checks} flip digit offscreen rendering checks");
}
