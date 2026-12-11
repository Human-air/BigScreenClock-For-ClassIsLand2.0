using Avalonia.Media;

namespace EveningSelfStudyClock.Helpers;

/// <summary>
/// 翻牌覆盖层配色。
///
/// 翻动牌是一块半透明的叠加色牌面（<c>FlipFlapBackground</c>），直接盖在后层旧数字上时，
/// 旧数字会透过牌面继续显示——翻页那一瞬新旧两个数字叠在一起，看着就是「叠影」。
/// 这里把「牌面叠加色 → 卡片叠加色 → 窗口底色」逐层合成为实色：
/// 牌面盖上去以后与静止时的牌面颜色完全一致，旧数字被彻底挡住，也不会闪色。
///
/// 有自定义背景图时底色拿不到（是一张图），改用接近不透明的版本：既能压住旧数字，
/// 又留一点背景纹理，不至于在翻牌那一瞬凭空出现一块死色。
/// </summary>
public static class FlipFlapCoverage
{
    // 下面四个 alpha 同时是翻页卡片两层的实际取值，VM 里那两块底色画刷直接用它们，
    // 免得改了透明度却忘了同步覆盖色、翻牌时闪一下色差。

    /// <summary>浅色主题下卡片底色的叠加透明度（叠黑）。</summary>
    public const byte CardAlphaLight = 0x14;

    /// <summary>深色主题下卡片底色的叠加透明度（叠白）。</summary>
    public const byte CardAlphaDark = 0x17;

    /// <summary>浅色主题下牌面底色的叠加透明度（叠黑）。</summary>
    public const byte PlateAlphaLight = 0x1C;

    /// <summary>深色主题下牌面底色的叠加透明度（叠白）。</summary>
    public const byte PlateAlphaDark = 0x24;

    /// <summary>有背景图时的覆盖不透明度：留 1/16 的背景纹理，旧数字已经看不出来。</summary>
    public const byte ImageAlpha = 0xF0;

    /// <summary>
    /// 算出翻动牌展开时该用的覆盖色。
    /// </summary>
    /// <param name="light">当前是不是浅色主题（浅底叠黑、深底叠白）。</param>
    /// <param name="background">窗口底色（没有背景图时就是真实底色）。</param>
    /// <param name="hasBackgroundImage">是否启用了自定义背景图（底色不可知）。</param>
    public static Color Build(bool light, Color background, bool hasBackgroundImage)
    {
        // 叠加色与 VM 里的 OverlayBrush 同源：深色主题叠白、浅色主题叠黑
        var overlay = light ? Colors.Black : Colors.White;
        var card = Blend(background, overlay, light ? CardAlphaLight : CardAlphaDark);
        var plate = Blend(card, overlay, light ? PlateAlphaLight : PlateAlphaDark);
        return hasBackgroundImage
            ? Color.FromArgb(ImageAlpha, plate.R, plate.G, plate.B)
            : plate;
    }

    /// <summary>普通 alpha 合成：<paramref name="over"/> 以 <paramref name="alpha"/> 盖在 <paramref name="under"/> 上。</summary>
    private static Color Blend(Color under, Color over, byte alpha)
    {
        var a = alpha / 255.0;
        return Color.FromArgb(
            255,
            Mix(under.R, over.R, a),
            Mix(under.G, over.G, a),
            Mix(under.B, over.B, a));
    }

    private static byte Mix(byte under, byte over, double alpha) =>
        (byte)Math.Round(under * (1 - alpha) + over * alpha);
}
