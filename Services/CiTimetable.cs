using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Models.Profile;
using EveningSelfStudyClock.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace EveningSelfStudyClock.Services;

internal sealed record DaySchedule(DateTime Date, IReadOnlyList<TimeSlot> Slots, string? Message = null)
{
    public TimeSlot? Current(DateTime now)
    {
        if (Date != now.Date) return null;
        // 与 CI 一样按原时间表顺序取首个匹配项（含结束时刻）。
        foreach (var slot in Slots)
            if (slot.Start <= now.TimeOfDay && now.TimeOfDay <= slot.End)
                return slot;
        return null;
    }
}

internal static class CiTimetable
{
    public static DaySchedule Read(IServiceProvider provider, DateTime date)
    {
        date = date.Date;
        try
        {
            var lessons = provider.GetRequiredService<ILessonsService>();
            if (!lessons.IsClassPlanEnabled) return new(date, [], "课表已停用");
            // 日期选择交给 CI，不能按星期猜测轮换、调休、临时课表或课表组。
            var plan = lessons.GetClassPlanByDate(date, out _);
            if (plan?.TimeLayout == null) return new(date, [], "当天无课表");
            var profile = provider.GetRequiredService<IProfileService>().Profile;
            return Map(date, plan, id => profile.Subjects.TryGetValue(id, out var subject) ? subject.Name : null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Timetable] {ex}");
            return new(date, [], "课表暂不可用");
        }
    }

    internal static DaySchedule Map(DateTime date, ClassPlan plan, Func<Guid, string?> subjectName)
    {
        var slots = new List<TimeSlot>(plan.Classes.Count * 2);
        var valid = plan.ValidTimeLayoutItems;
        int index = 0;
        foreach (var item in plan.TimeLayout!.Layouts)
        {
            if (item.TimeType is not (0 or 1)) continue;
            // 先在原表计数，再过滤停用项。停用课仍占一个课位，课间、分隔线和行动不占。
            var i = item.TimeType == 0 ? index++ : -1;
            if (!valid.Contains(item)) continue;
            string? name = null;
            if (i >= 0)
            {
                if (i >= plan.Classes.Count || !plan.Classes[i].IsEnabled) continue;
                name = subjectName(plan.Classes[i].SubjectId);
            }
            slots.Add(new TimeSlot
            {
                Start = item.StartTime, End = item.EndTime, IsClass = i >= 0,
                SubjectName = name, HideByDefault = item.IsHideDefault
            });
        }
        return new(date.Date, slots);
    }
}
