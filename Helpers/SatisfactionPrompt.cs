using System;
using EveningSelfStudyClock.Models;

namespace EveningSelfStudyClock.Helpers;

/// <summary>
/// 「V3 用满 30 天问一次满意度」的判定，单独抽出来是为了能脱离界面测。
/// </summary>
public static class SatisfactionPrompt
{
    /// <summary>从切换到 V3 起算，满这个时长才问。</summary>
    // 收集截止日按北京时间计算。
    public static readonly DateTimeOffset EndExclusive = new(2027, 3, 23, 0, 0, 0, TimeSpan.FromHours(8));

    internal static string ReportDate(DateTimeOffset now) => now.ToOffset(EndExclusive.Offset)
        .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    internal static string? UploadReason(PluginSettings settings, DateTimeOffset now)
    {
        if (!settings.ShareAlgorithmChoice || now >= EndExclusive) return null;
        if (settings.NoiseAlgorithmVersion != settings.LastReportedAlgorithmVersion) return "change";
        if (settings.Satisfaction != settings.LastReportedSatisfaction) return "satisfaction";
        return settings.LastReportedReportDate != ReportDate(now) ? "heartbeat" : null;
    }

    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    /// <summary>
    /// 现在该不该显示满意度卡片：用的一定是 V3、切换时间可解析且已满 30 天、还没回答过，
    /// 而且用户开着「上传我的选择」——没开上传就没有反馈的去处，不必打扰。
    /// </summary>
    public static bool ShouldShow(PluginSettings settings, DateTimeOffset now)
    {
        if (now >= EndExclusive || settings.NoiseAlgorithmVersion != 3) return false;
        if (settings.Satisfaction >= 0) return false;
        if (!settings.ShareAlgorithmChoice) return false;
        if (!DateTimeOffset.TryParse(settings.V3ChosenAtUtc, out var chosenAt)) return false;
        return now - chosenAt >= Window;
    }
}
