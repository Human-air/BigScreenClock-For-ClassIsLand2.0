using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using EveningSelfStudyClock.ViewModels;

namespace EveningSelfStudyClock.Views;

public partial class ClockSurface
{
    private void ShowStatistics(object? sender, PointerPressedEventArgs e)
    {
        if (IsPreview || IsQuickSettingsOpen || Timetable.IsVisible || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        RulesPopup.IsOpen = false;
        StatisticsOverlay.IsVisible = true;
        UpdateStatistics();
    }

    internal void UpdateStatistics()
    {
        if (!StatisticsOverlay.IsVisible || DataContext is not FullScreenClockViewModel vm) return;
        if (vm.IsPreviousLesson || vm.Statistics is not { } lesson)
        {
            CloseStatistics();
            return;
        }
        LessonSummary.Text = lesson.Seconds > 0 ? lesson.Summary : "正在等待有效采样";
        StatisticsBands.Update(lesson);
        var values = lesson.Trend();
        var points = new List<Point>();
        var width = Math.Max(0, TrendHost.Bounds.Width);
        var height = Math.Max(0, TrendHost.Bounds.Height - 4);
        for (int i = 0; i < values.Length; i++)
        {
            var y = 2 + height * (1 - values[i] / 4);
            points.Add(new Point(i * width / Math.Max(1, values.Length - 1), y));
            if (values.Length == 1) points.Add(new Point(width, y));
        }
        VolumeTrend.Points = points;
    }

    private void DismissStatistics(object? sender, RoutedEventArgs e)
    {
        e.Handled = CloseStatistics();
    }

    internal bool CloseStatistics()
    {
        if (!StatisticsOverlay.IsVisible) return false;
        StatisticsOverlay.IsVisible = false;
        return true;
    }
}
