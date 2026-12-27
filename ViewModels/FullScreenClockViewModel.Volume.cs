using Avalonia.Controls;
using Avalonia.Threading;
using EveningSelfStudyClock.NoiseDetection;
using EveningSelfStudyClock.Helpers;

namespace EveningSelfStudyClock.ViewModels;

public enum ClockSignal { Opened, Closed, Normal, Noisy }

public partial class FullScreenClockViewModel
{
    internal event Action<ClockSignal>? Signal;
    private LessonVolume? _lesson;
    private LessonVolume? _previousLesson;
    internal LessonVolume? Statistics => _lesson ?? _previousLesson;
    internal bool IsPreviousLesson => _lesson == null;

    private void Emit(ClockSignal signal)
    {
        // 等当前窗口和计数状态提交完成，避免工作流在状态切换中途重入。
        if (Signal != null) Dispatcher.UIThread.Post(() => Signal?.Invoke(signal));
    }

    internal void SetTimetable(bool show)
    {
        if (IsWindowVisible && _window is { WindowState: not WindowState.Minimized })
            _window.SetTimetable(show);
    }

    private LessonVolume? ActiveLesson(DateTime now)
    {
        if (!IsWindowVisible || _pausedForMinimize || _isInBreak) return null;
        var slot = _today.Current(now);
        if (_today.Message == "课表暂不可用") return null;
        if (slot is not { IsClass: true } || string.IsNullOrWhiteSpace(slot.SubjectName))
        {
            FinishLesson(partial: false);
            return null;
        }

        var start = now.Date + slot.Start;
        if (_lesson?.Start != start || _lesson.Subject != slot.SubjectName)
        {
            FinishLesson(partial: false);
            _lesson = new LessonVolume(start, slot.SubjectName);
        }
        return _lesson;
    }

    private void RecordLevel(int slot, double seconds)
    {
        var now = NowVirtual;
        if (ActiveLesson(now) is not { } lesson) return;
        if (_classStartTime != lesson.Start || IsInProtection(now)) { lesson.Interrupt(); return; }
        lesson.Add(slot, seconds);
    }

    private void FinishLesson(bool partial)
    {
        var lesson = _lesson;
        _lesson = null;
        if (lesson == null || lesson.Seconds <= 0) return;
        _previousLesson = lesson;
        if (_settings.EnableFeishuNotify && _settings.FeishuLessonSummary)
            _ = SendLessonSummary(lesson, partial);
    }

    private async Task SendLessonSummary(LessonVolume lesson, bool partial)
    {
        try
        {
            var result = await _feishu.SendLessonAsync(lesson, partial);
            if (!result.Ok) BackgroundDiagnostics.Write("lesson-summary-failed", "send");
        }
        catch (Exception ex) { BackgroundDiagnostics.Write("lesson-summary-failed", ex.GetType().Name); }
    }
}
