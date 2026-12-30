namespace EveningSelfStudyClock.Models;

/// <summary>
/// 数据语义色（吵闹计数、预警等级）在两套主题下的取值。
/// 这些颜色本身表达数据（黄=一般、红=吵闹、预警按官方等级着色），语义不随主题变，
/// 只是浅底上原色太亮读不清，故按底色深浅换一版明度。
/// </summary>
public static class SemanticColors
{
    /// <summary>浅色底用深琥珀，深色底用亮黄，与音量条当前「一般」档同色。</summary>
    public static string CountNormalHex(bool light) => light ? "#805400" : "#FFDE02";

    /// <summary>「吵闹」计数与正在记录提示。</summary>
    public static string CountNoisyHex(bool light) => light ? "#A51422" : "#FF8080";

    /// <summary>地震提醒按本地烈度分档，与天气预警共用四种等级色。</summary>
    public static string EarthquakeHex(double intensity, bool light) => intensity switch
    {
        <= 2 => Blue(light),
        <= 4 => Yellow(light),
        <= 6 => Orange(light),
        _ => Red(light),
    };

    public static string? AlertHex(string? level, bool light) => level switch
    {
        "蓝色" => Blue(light),
        "黄色" => Yellow(light),
        "橙色" => Orange(light),
        "红色" => Red(light),
        _ => null,
    };

    private static string Blue(bool light) => light ? "#07529E" : "#80C5FF";
    private static string Yellow(bool light) => light ? "#775600" : "#FFDD44";
    private static string Orange(bool light) => light ? "#963B00" : "#FFAB53";
    private static string Red(bool light) => CountNoisyHex(light);
}
