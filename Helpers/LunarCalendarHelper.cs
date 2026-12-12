using Lunar;

namespace EveningSelfStudyClock.Helpers;

/// <summary>
/// 农历与二十四节气的读取（lunar-csharp，MIT）。
/// 只做格式化不做缓存：一天真正变的只有跨日那一刻，每秒重算的代价可以忽略。
/// </summary>
public static class LunarCalendarHelper
{
    /// <summary>公历 → 农历日期，如「冬月初四」；闰月显示「闰六月」。</summary>
    public static string FormatDate(DateTime date)
    {
        var lunar = ToLunar(date);
        return lunar.MonthInChinese + "月" + lunar.DayInChinese;
    }

    /// <summary>带农历干支年的完整写法，如「丙午年冬月初四」。</summary>
    public static string FormatFull(DateTime date)
    {
        var lunar = ToLunar(date);
        return lunar.YearInGanZhi + "年" + lunar.MonthInChinese + "月" + lunar.DayInChinese;
    }

    /// <summary>当天节气名（如「立春」）；不是节气日返回 null。</summary>
    public static string? SolarTermOf(DateTime date)
    {
        var jieQi = ToLunar(date).JieQi;
        return string.IsNullOrWhiteSpace(jieQi) ? null : jieQi;
    }

    private static Lunar.Lunar ToLunar(DateTime date)
        => Solar.FromYmdHms(date.Year, date.Month, date.Day, 12, 0, 0).Lunar;
}
