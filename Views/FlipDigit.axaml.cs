using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace EveningSelfStudyClock.Views;

/// <summary>
/// 翻页时钟里的一位数字卡片：后层常驻旧数字，上层新牌绕顶边从上往下展开盖入。
/// 字号 / 颜色 / 字体 / 牌面底色全部从外层时钟绑定过来，本身不持有配色。
/// </summary>
public partial class FlipDigit : UserControl
{
    public static readonly StyledProperty<string> DigitProperty =
        AvaloniaProperty.Register<FlipDigit, string>(nameof(Digit), "0");

    public static readonly StyledProperty<IBrush?> CardBackgroundProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(CardBackground));

    public static readonly StyledProperty<IBrush?> CardBorderProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(CardBorder));

    public static readonly StyledProperty<IBrush?> DividerBrushProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(DividerBrush));

    public static readonly StyledProperty<IBrush?> PlateBackgroundProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(PlateBackground));

    public static readonly StyledProperty<IBrush?> FlapBackgroundProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(FlapBackground));

    /// <summary>
    /// 翻动牌展开期间用的覆盖底色（不透明实色）。牌面本身是半透明叠加色，直接盖会把
    /// 后层的旧数字透出来，翻页那一瞬两个数字叠在一起；换成这层实色后旧数字彻底看不见。
    /// 为空时退回 <see cref="FlapBackground"/>（老的行为）。
    /// </summary>
    public static readonly StyledProperty<IBrush?> FlapCoverBackgroundProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(FlapCoverBackground));

    public static readonly StyledProperty<FontFamily?> ClockFontFamilyProperty =
        AvaloniaProperty.Register<FlipDigit, FontFamily?>(nameof(ClockFontFamily));

    /// <summary>牌面光泽（顶部高光 + 底部暗角）。为空时牌面就是一块纯色，不影响翻页逻辑。</summary>
    public static readonly StyledProperty<IBrush?> SurfaceSheenBrushProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(SurfaceSheenBrush));

    /// <summary>中缝深槽。</summary>
    public static readonly StyledProperty<IBrush?> SeamBrushProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(SeamBrush));

    /// <summary>缝上沿的暗边。</summary>
    public static readonly StyledProperty<IBrush?> SeamTopBrushProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(SeamTopBrush));

    /// <summary>缝下沿的亮边（下半牌的上棱反光）。</summary>
    public static readonly StyledProperty<IBrush?> SeamBottomBrushProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(SeamBottomBrush));

    /// <summary>翻动牌下缘的亮线。</summary>
    public static readonly StyledProperty<IBrush?> FlapEdgeBrushProperty =
        AvaloniaProperty.Register<FlipDigit, IBrush?>(nameof(FlapEdgeBrush));

    /// <summary>
    /// 翻牌前先让旧数字淡出。开着自定义背景 / 玻璃时用这种模式：
    /// 牌面是半透明的，扮不出「盖住」的效果，改成旧数字先退场、新数字再降下来，
    /// 全程只有一个数字可见，既没有叠影，也不用往玻璃上糊一块不透明色。
    /// 纯色底（黑 / 白）仍走不透明覆盖那条路。
    /// </summary>
    public static readonly StyledProperty<bool> FadeBeforeFlipProperty =
        AvaloniaProperty.Register<FlipDigit, bool>(nameof(FadeBeforeFlip));

    /// <summary>翻牌动画时长（毫秒）。大屏每秒跳一次，动画不能拖到下一秒。</summary>
    private static readonly TimeSpan FlipDuration = TimeSpan.FromMilliseconds(300);

    /// <summary>淡出模式下翻入牌自身的时长：留出淡出的 110ms，总共仍压在 310ms 左右。</summary>
    private static readonly TimeSpan FadeFlipDuration = TimeSpan.FromMilliseconds(200);

    /// <summary>旧数字淡出用时，必须和 FlipDigit.axaml 里 Opacity 过渡的时长一致。</summary>
    private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(110);

    /// <summary>DSEG7 的数字高度占 1em，普通字体约 0.78em；同字号下按比例缩小，两套时钟视觉高度才一致。</summary>
    private const double DigitScale = 0.78;

    /// <summary>六位数字共用一份动画：每秒跳变时不重复分配 KeyFrame / Setter。</summary>
    private static readonly Animation FlipAnimation = CreateFlipAnimation(FlipDuration);

    /// <summary>淡出模式下的翻入动画（短一些，给前面的淡出让时间）。</summary>
    private static readonly Animation FadeFlipAnimation = CreateFlipAnimation(FadeFlipDuration);

    private static Animation CreateFlipAnimation(TimeSpan duration) => new()
    {
        Duration = duration,
        Easing = new CubicEaseOut(),
        FillMode = FillMode.Forward,
        Children =
        {
            new KeyFrame
            {
                Cue = new Cue(0d),
                Setters = { new Setter(ScaleTransform.ScaleYProperty, 0.0) }
            },
            new KeyFrame
            {
                Cue = new Cue(1d),
                Setters = { new Setter(ScaleTransform.ScaleYProperty, 1.0) }
            }
        }
    };

    private bool _contentLoaded;

    /// <summary>
    /// 翻牌动画代际序号。数字连续跳变时上一轮异步动画的延迟回调可能晚于新一轮执行，
    /// 这里每次新值自增；旧代际的回调一律不回写可见状态，避免把数字覆盖成旧值。
    /// </summary>
    private int _flipGeneration;

    public FlipDigit()
    {
        InitializeComponent();

        FlapPlate.RenderTransform = new ScaleTransform(1, 1);
        _contentLoaded = true;
        BackText.Text = Digit;
        FlapText.Text = Digit;
        SyncTextStyle();
        ResetFlap();
    }

    /// <summary>当前显示的数字（一位 0~9）。</summary>
    public string Digit
    {
        get => GetValue(DigitProperty);
        set => SetValue(DigitProperty, value);
    }

    public IBrush? CardBackground
    {
        get => GetValue(CardBackgroundProperty);
        set => SetValue(CardBackgroundProperty, value);
    }

    public IBrush? CardBorder
    {
        get => GetValue(CardBorderProperty);
        set => SetValue(CardBorderProperty, value);
    }

    public IBrush? DividerBrush
    {
        get => GetValue(DividerBrushProperty);
        set => SetValue(DividerBrushProperty, value);
    }

    public IBrush? PlateBackground
    {
        get => GetValue(PlateBackgroundProperty);
        set => SetValue(PlateBackgroundProperty, value);
    }

    public IBrush? FlapBackground
    {
        get => GetValue(FlapBackgroundProperty);
        set => SetValue(FlapBackgroundProperty, value);
    }

    public IBrush? FlapCoverBackground
    {
        get => GetValue(FlapCoverBackgroundProperty);
        set => SetValue(FlapCoverBackgroundProperty, value);
    }

    public FontFamily? ClockFontFamily
    {
        get => GetValue(ClockFontFamilyProperty);
        set => SetValue(ClockFontFamilyProperty, value);
    }

    public IBrush? SurfaceSheenBrush
    {
        get => GetValue(SurfaceSheenBrushProperty);
        set => SetValue(SurfaceSheenBrushProperty, value);
    }

    public IBrush? SeamBrush
    {
        get => GetValue(SeamBrushProperty);
        set => SetValue(SeamBrushProperty, value);
    }

    public IBrush? SeamTopBrush
    {
        get => GetValue(SeamTopBrushProperty);
        set => SetValue(SeamTopBrushProperty, value);
    }

    public IBrush? SeamBottomBrush
    {
        get => GetValue(SeamBottomBrushProperty);
        set => SetValue(SeamBottomBrushProperty, value);
    }

    public IBrush? FlapEdgeBrush
    {
        get => GetValue(FlapEdgeBrushProperty);
        set => SetValue(FlapEdgeBrushProperty, value);
    }

    /// <summary>true 时旧数字先淡出、新数字再翻进来（自定义背景 / 玻璃下用）。</summary>
    public bool FadeBeforeFlip
    {
        get => GetValue(FadeBeforeFlipProperty);
        set => SetValue(FadeBeforeFlipProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // 外层绑定过来的字号 / 颜色 / 字体 / 等宽特性变了，显式同步到两块数字文本框。
        if (change.Property == FontSizeProperty ||
            change.Property == ForegroundProperty ||
            change.Property == ClockFontFamilyProperty ||
            change.Property == FontFeaturesProperty)
        {
            SyncTextStyle();
        }

        if (change.Property == DigitProperty)
        {
            var oldDigit = change.OldValue as string ?? "";
            var newDigit = change.NewValue as string ?? "";

            if (!_contentLoaded || !IsLoaded || oldDigit == newDigit)
            {
                BackText.Text = newDigit;
                FlapText.Text = newDigit;
                ResetFlap();
                return;
            }

            var generation = ++_flipGeneration;
            _ = PlayFlipAsync(generation, oldDigit, newDigit);
        }
    }

    /// <summary>
    /// 把翻动牌收起，静止画面完全交给后层常驻牌。
    /// 两层牌都带底色，叠在一起会比单层亮一档；收起后牌面颜色才和翻页结束时一致。
    /// </summary>
    private void ResetFlap()
    {
        if (FlapPlate.RenderTransform is ScaleTransform scale)
        {
            scale.ScaleY = 1;
        }
        FlapPlate.Background = FlapBackground;
        FlapPlate.Opacity = 0;
        SetBackOpacityImmediately(1);
    }

    /// <summary>
    /// 瞬时改后层数字的透明度：BackText 上挂着 Opacity 过渡（淡出用），
    /// 直接赋值会连"收起牌子后立刻显示新数字"也做成淡入，和牌子叠一小会儿。
    /// 临时摘掉过渡再赋值，做完还回去。
    /// </summary>
    private void SetBackOpacityImmediately(double value)
    {
        if (BackText.Opacity == value) return;

        var transitions = BackText.Transitions;
        BackText.Transitions = null;
        BackText.Opacity = value;
        BackText.Transitions = transitions;
    }

    /// <summary>把外层传入的字号 / 颜色 / 字体 / 等宽特性同步到两块数字文本框。</summary>
    private void SyncTextStyle()
    {
        if (!_contentLoaded) return;

        var family = ClockFontFamily ?? FontFamily;
        var digitSize = FontSize * DigitScale;

        BackText.FontSize = digitSize;
        BackText.Foreground = Foreground;
        BackText.FontFamily = family;
        BackText.FontFeatures = FontFeatures;

        FlapText.FontSize = digitSize;
        FlapText.Foreground = Foreground;
        FlapText.FontFamily = family;
        FlapText.FontFeatures = FontFeatures;

        // 卡片高度按字号显式给定：Viewbox 做无限高度测量时期望尺寸必须有限，
        // 否则内部星号行会把高度喂到饱和值，整牌被等比缩成一条看不见的线。
        // 用校准后的数字高度（约 1em）给卡片留上下内边距，和普通时钟的行高一致。
        double cardH = FontSize > 0 ? FontSize : double.NaN;
        Height = cardH;
    }

    /// <summary>
    /// 播一次翻入。两种模式：
    /// <list type="bullet">
    /// <item>纯色底（黑 / 白）：后层留旧数字，新牌用不透明覆盖色绕顶边展开盖满，旧数字被彻底挡住；</item>
    /// <item>自定义背景 / 玻璃（<see cref="FadeBeforeFlip"/>）：牌面半透明、盖不住，先让旧数字淡出，
    /// 再让新牌降下来，全程只有一个数字可见。</item>
    /// </list>
    /// 代际过期或控件卸载就不再回写界面。
    /// </summary>
    private async Task PlayFlipAsync(int generation, string oldDigit, string newDigit)
    {
        BackText.Text = oldDigit;
        FlapText.Text = newDigit;

        if (FlapPlate.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform(1, 1);
            FlapPlate.RenderTransform = scale;
        }

        var fade = FadeBeforeFlip;
        if (fade)
        {
            // 先把旧数字彻底淡走：牌子展开时它已经不在了，半透明牌面自然不会有重影。
            BackText.Opacity = 0;
            try
            {
                await Task.Delay(FadeOutDuration);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!IsLoaded || generation != _flipGeneration) return;
        }
        else
        {
            // 纯色底：牌面换成按底色合成的实色，把后层旧数字盖住。
            SetBackOpacityImmediately(1);
        }

        FlapPlate.Background = fade ? FlapBackground : FlapCoverBackground ?? FlapBackground;
        scale.ScaleY = 0;
        FlapPlate.Opacity = 1;

        try
        {
            await (fade ? FadeFlipAnimation : FlipAnimation).RunAsync(FlapPlate);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭、控件卸载，或被下一次翻牌顶掉时动画会被取消
        }

        if (!IsLoaded) return;

        // 新一代已经接管这一层牌：什么都别动，交给它自己收尾。
        // （之前这里会把牌面藏起来，结果新一代翻到一半牌面没了，旧数字反而露出来）
        if (generation != _flipGeneration) return;

        // 展开盖满后：后层落新值、先恢复不透明，再收起上层，中间不留一帧空白。
        BackText.Text = newDigit;
        FlapText.Text = newDigit;
        SetBackOpacityImmediately(1);
        FlapPlate.Background = FlapBackground;
        FlapPlate.Opacity = 0;
        scale.ScaleY = 1;
    }
}
