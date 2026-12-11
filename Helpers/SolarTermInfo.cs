namespace EveningSelfStudyClock.Helpers;

/// <summary>
/// 二十四节气的固定主题色（不可在设置里改）。
///
/// 取色骨架是《中国传统色：故宫里的色彩美学》的节气四色体系（起、承、转、合）：
/// 多数节气用它标注的「起色」，起色过浅的换成同组「转色」或「合色」，保证能在深色背景上当前景色用。
/// 深底列按 #131C2B 背景校过对比度（≥4.8:1），浅底列按 #FFFFFF（≥4.6:1）。
/// 降温提醒用冷色系，与节气色区分开。
/// </summary>
public static class SolarTermInfo
{
    /// <summary>节气 → (深底用色, 浅底用色)。</summary>
    private static readonly Dictionary<string, (string Dark, string Light)> TermColors = new(StringComparer.Ordinal)
    {
        ["立春"] = ("#ECD452", "#8D7200"),   // 缃叶
        ["雨水"] = ("#DD7694", "#BD5073"),   // 苏梅
        ["惊蛰"] = ("#CE6C5A", "#BE5541"),   // 赤缇
        ["春分"] = ("#EBEEE8", "#737671"),   // 皦玉
        ["清明"] = ("#BD6BB4", "#A6559D"),   // 紫蒲
        ["谷雨"] = ("#A67EB7", "#9064A2"),   // 茈藐
        ["立夏"] = ("#C3D94E", "#6B7D00"),   // 青粲
        ["小满"] = ("#D76371", "#C74A5C"),   // 唇脂
        ["芒种"] = ("#92905D", "#7A773F"),   // 青圭
        ["夏至"] = ("#DD624D", "#CD4732"),   // 赩炽
        ["小暑"] = ("#F5B087", "#A96437"),   // 骍刚
        ["大暑"] = ("#E3ADB9", "#9C6673"),   // 夕岚
        ["立秋"] = ("#88ABDA", "#5277A8"),   // 窃蓝
        ["处暑"] = ("#F0CFE3", "#8C6B7F"),   // 退红
        ["白露"] = ("#F5F2E9", "#78756D"),   // 凝脂
        ["秋分"] = ("#D5E3D4", "#6B786A"),   // 卵色
        ["寒露"] = ("#A6BAB1", "#657970"),   // 醽醁
        ["霜降"] = ("#F24D3E", "#D12920"),   // 银朱
        ["立冬"] = ("#D6C560", "#887400"),   // 姜黄
        ["小雪"] = ("#DE82A7", "#B5547E"),   // 龙膏烛
        ["大雪"] = ("#EFC4CE", "#946974"),   // 粉米
        ["冬至"] = ("#E7CAD3", "#8A6D77"),   // 银红
        ["小寒"] = ("#E1D384", "#857513"),   // 田赤
        ["大寒"] = ("#B37597", "#995D7F"),   // 紫府
    };

    /// <summary>取某个节气的文字颜色；未知节气返回主题正文色（由调用方兜底）。</summary>
    public static string? ColorHex(string term, bool light)
    {
        if (!TermColors.TryGetValue(term, out var pair)) return null;
        return light ? pair.Light : pair.Dark;
    }

    /// <summary>降温提醒的颜色：冷色系，和节气色区分开。</summary>
    public static string CoolingColor(bool light) => light ? "#0B6E99" : "#7FD4FF";
}
