using Avalonia.Input;
using Avalonia.Interactivity;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.Services;
using EveningSelfStudyClock.ViewModels;

namespace EveningSelfStudyClock.Views;

public partial class ClockSurface
{
    private bool _timetableRight, _openedByPeriod, _hoverPreview;
    private DateTime? _selectedDate, _dismissedPeriod;
    private DaySchedule? _selectedSchedule;
    private long _nextScheduleRead;

    private bool CanOpenTimetable => !IsPreview && !IsQuickSettingsOpen && !EarthquakeAlertLayer.IsVisible;

    private void CourseInfo_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse || !CanOpenTimetable || Timetable.IsOpen) return;
        // 预览不接管命中测试，否则浮层盖住课程时会立刻触发移出，再反复开合。
        _hoverPreview = true;
        ShowTimetable(Plugin.Settings?.EffectiveTimetableOnRight ?? false);
    }

    private void CourseInfo_PointerExited(object? sender, PointerEventArgs e)
    {
        if (_hoverPreview && e.Pointer.Type == PointerType.Mouse) HideTimetable();
    }

    private void OpenTimetable(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!CanOpenTimetable) return;
        _hoverPreview = false;
        _openedByPeriod = false;
        if (Timetable.IsOpen)
        {
            Timetable.IsHitTestVisible = true;
            return;
        }
        ShowTimetable(Plugin.Settings?.EffectiveTimetableOnRight ?? false);
    }

    private void ShowTimetable(bool right)
    {
        _timetableRight = right;
        RulesPopup.IsOpen = false;
        Timetable.IsHitTestVisible = !_hoverPreview;
        Timetable.Show(Backdrop, right);
        ApplyTimetableCoverage();
        UpdateSelectedSchedule(force: true);
    }

    // 保留每个控件的实测尺寸和玻璃目标。只隐藏被课表取代的内容。
    private void ApplyTimetableCoverage()
    {
        StopComponentMotion();
        var open = Timetable.IsOpen;
        ButtonBar.Opacity = CourseInfoBox.Opacity = open ? 0 : 1;
        ButtonBar.IsEnabled = !open;
        CounterStrip.Opacity = open && !_timetableRight ? 0 : 1;
        DateBlock.Opacity = open && _timetableRight && DateBlock.HorizontalAlignment != Avalonia.Layout.HorizontalAlignment.Left ? 0 : 1;
        Backdrop.InvalidateVisual();
    }

    internal bool CloseTimetable()
    {
        if (!Timetable.IsOpen) return false;
        if (Timetable.ClosePicker()) return true;
        if (DataContext is FullScreenClockViewModel vm && Plugin.Settings is { } settings)
            _dismissedPeriod = ActivePeriod(vm.VirtualNow, settings);
        HideTimetable();
        return true;
    }

    private void HideTimetable(bool immediately = false)
    {
        if (!Timetable.IsVisible) return;
        _hoverPreview = false;
        Timetable.Hide(animate: !immediately);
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
        if (_hoverPreview && period != null && period != _dismissedPeriod)
        {
            _hoverPreview = false;
            _openedByPeriod = true;
            Timetable.IsHitTestVisible = true;
        }
        if (_openedByPeriod && period == null) HideTimetable();
        if (!Timetable.IsOpen)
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
