using Avalonia.Interactivity;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.Services;
using EveningSelfStudyClock.ViewModels;

namespace EveningSelfStudyClock.Views;

public partial class ClockSurface
{
    private bool _timetableRight, _openedByPeriod;
    private DateTime? _selectedDate, _dismissedPeriod;
    private DaySchedule? _selectedSchedule;
    private long _nextScheduleRead;

    private void OpenTimetable(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (IsPreview || IsQuickSettingsOpen || Timetable.IsVisible) return;
        _openedByPeriod = false;
        ShowTimetable(Plugin.Settings?.EffectiveTimetableOnRight ?? false);
    }

    private void ShowTimetable(bool right)
    {
        _timetableRight = right;
        RulesPopup.IsOpen = false;
        Timetable.Show(Backdrop, right);
        ApplyTimetableCoverage();
        UpdateSelectedSchedule(force: true);
    }

    // 保留每个控件的实测尺寸和玻璃目标。只隐藏被课表取代的内容。
    private void ApplyTimetableCoverage()
    {
        var open = Timetable.IsVisible;
        ButtonBar.Opacity = CourseInfoBox.Opacity = open ? 0 : 1;
        ButtonBar.IsEnabled = !open;
        CounterStrip.Opacity = open && !_timetableRight ? 0 : 1;
        DateBlock.Opacity = open && _timetableRight && DateBlock.HorizontalAlignment != Avalonia.Layout.HorizontalAlignment.Left ? 0 : 1;
        Backdrop.InvalidateVisual();
    }

    internal bool CloseTimetable()
    {
        if (!Timetable.IsVisible) return false;
        if (Timetable.ClosePicker()) return true;
        if (DataContext is FullScreenClockViewModel vm && Plugin.Settings is { } settings)
            _dismissedPeriod = ActivePeriod(vm.VirtualNow, settings);
        HideTimetable();
        return true;
    }

    private void HideTimetable()
    {
        if (!Timetable.IsVisible) return;
        Timetable.Hide();
        ApplyTimetableCoverage();
        _selectedDate = null;
        _selectedSchedule = null;
        _openedByPeriod = false;
    }

    internal static DateTime? ActivePeriod(DateTime now, PluginSettings settings)
    {
        if (!settings.AutoShowTimetable) return null;
        var start = settings.TimetableStart;
        var end = settings.TimetableEnd;
        var time = now.TimeOfDay;
        if (start < end ? time < start || time >= end : time < start && time >= end) return null;
        return time < start ? now.Date.AddDays(-1) : now.Date;
    }

    internal void RefreshTimetable(DateTime now)
    {
        if (IsPreview || Plugin.Settings is not { } settings) return;
        var period = ActivePeriod(now, settings);
        if (_openedByPeriod && period == null) HideTimetable();
        if (!Timetable.IsVisible)
        {
            if (period == null || period == _dismissedPeriod || IsQuickSettingsOpen || EarthquakeAlertLayer.IsVisible) return;
            _openedByPeriod = true;
            ShowTimetable(settings.EffectiveTimetableOnRight);
            return;
        }
        UpdateSelectedSchedule(force: false);
    }

    private void UpdateSelectedSchedule(bool force)
    {
        if (DataContext is not FullScreenClockViewModel vm) return;
        var now = vm.VirtualNow;
        var date = _selectedDate ?? now.Date;
        if (date == now.Date)
        {
            _selectedDate = null;
            _selectedSchedule = null;
            Timetable.Update(vm.ScheduleFor(date, force), now);
            return;
        }
        // 只保留一个额外日期，浏览明天不影响今天的触发、计数和进度。
        if (force || _selectedSchedule?.Date != date || Environment.TickCount64 >= _nextScheduleRead)
        {
            _selectedSchedule = vm.ScheduleFor(date, false);
            _nextScheduleRead = Environment.TickCount64 + 3000;
        }
        Timetable.Update(_selectedSchedule, now);
    }
}
