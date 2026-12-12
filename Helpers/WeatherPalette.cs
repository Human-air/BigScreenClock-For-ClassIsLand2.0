namespace EveningSelfStudyClock.Helpers;

/// <summary>
/// 降水/降雪提醒的固定配色（不可在设置里改）。
///
/// 降雨按强度分四档，越强越深：小雨 → 中雨 → 大雨 → 暴雨及以上；降雪单独一档蓝白。
/// 深底取 Material Blue 200/300/500/700 与月白蓝，纯黑对比度依次 12.0 / 9.5 / 6.7 / 4.56，全部达 WCAG AA；
/// 浅底整体压深一档（浅蓝在白底上无法满足 4.5:1），降雪改用钢蓝。
/// </summary>
public static class WeatherPalette
{
    private static readonly string[] DarkRain = { "#90CAF9", "#64B5F6", "#2196F3", "#1976D2" };
    private static readonly string[] LightRain = { "#1565C0", "#0D47A1", "#0A3A80", "#062A5E" };
    private const string DarkSnow = "#D6ECFF";
    private const string LightSnow = "#2E6F9E";

    // 小雨：阵雨、小雨；中雨：中雨、雷阵雨、小到中雨；
    // 大雨：大雨、中到大雨、冻雨；暴雨及以上：暴雨 / 大暴雨 / 特大暴雨各级、雷阵雨伴冰雹。
    private static readonly IReadOnlySet<string> LightRainCodes = new HashSet<string> { "03", "07" };
    private static readonly IReadOnlySet<string> ModerateRainCodes = new HashSet<string> { "08", "04", "21" };
    private static readonly IReadOnlySet<string> HeavyRainCodes = new HashSet<string> { "09", "22", "19" };
    private static readonly IReadOnlySet<string> StormRainCodes = new HashSet<string>
    {
        "10", "11", "12", "23", "24", "25", "05",
    };

    private static readonly IReadOnlySet<string> SnowCodes = new HashSet<string>
    {
        "06", "13", "14", "15", "16", "17", "26", "27", "28",
    };

    /// <summary>当前天气码是不是雪（雨夹雪也算雪）。</summary>
    public static bool IsSnow(string? code) => code is { Length: > 0 } && SnowCodes.Contains(code);

    /// <summary>
    /// 降水提醒的颜色：雨按强度取蓝，雪取蓝白；非降水返回 null（调用方自己决定用主题色）。
    /// </summary>
    public static string? PrecipitationColor(string? code, bool light)
    {
        if (string.IsNullOrEmpty(code)) return null;
        if (SnowCodes.Contains(code)) return light ? LightSnow : DarkSnow;

        int tier = StormRainCodes.Contains(code) ? 3
            : HeavyRainCodes.Contains(code) ? 2
            : ModerateRainCodes.Contains(code) ? 1
            : LightRainCodes.Contains(code) ? 0
            : -1;
        if (tier < 0) return null;
        return light ? LightRain[tier] : DarkRain[tier];
    }

    /// <summary>降雨提醒块用色：当前没在下雨也按小雨那档蓝给，别一会儿蓝一会儿白。</summary>
    public static string RainReminderColor(string? code, bool light) => PrecipitationColor(code, light)
        ?? (light ? LightRain[0] : DarkRain[0]);
}
