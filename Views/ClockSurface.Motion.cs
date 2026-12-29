using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace EveningSelfStudyClock.Views;

public partial class ClockSurface
{
    internal void PrepareWindowGlass(bool enabled)
        => Backdrop.PrepareTransitionGlass(enabled, BackdropLayer.Transition.Window);

    private readonly VisualTween _regionFade = new();
    private readonly VisualTween _courseMove = new();
    private bool _movingCourse;

    private void MoveCourse()
    {
        StopCiMotion();
        var previous = CourseInfoBox.TranslatePoint(new Point(CourseInfoBox.Bounds.Width / 2, CourseInfoBox.Bounds.Height / 2), this);
        StopCourseMotion();
        if (!IsPreview && IsLoaded && CourseInfoBox.IsEffectivelyVisible && previous.HasValue &&
            !_regionFade.Running && Plugin.Settings?.InterfaceAnimations == true)
        {
            StopComponentMotion();
            _movingCourse = true;
            Backdrop.PrepareTransitionGlass(true);
        }
        ApplyCourseInfoPosition();
        UpdateSizeDependentLayout();
        if (!_movingCourse) return;
        // 先让新容器排好版，玻璃只烘终点，文字和玻璃共用同一段位移。
        UpdateLayout();
        var target = Backdrop.GlassTargets.FirstOrDefault(t => t.Visual == CourseInfoBox);
        var center = CourseInfoBox.TranslatePoint(new Point(CourseInfoBox.Bounds.Width / 2, CourseInfoBox.Bounds.Height / 2), this);
        if (center == null || previous == null || target == null) { StopCourseMotion(); return; }
        var delta = previous.Value - center.Value;
        var shift = new TranslateTransform();
        CourseInfoBox.RenderTransform = shift;
        _courseMove.Start(CourseInfoBox, 360, progress =>
        {
            target.MoveDelta = delta * (1 - progress);
            shift.X = target.MoveDelta.X;
            shift.Y = target.MoveDelta.Y;
            Backdrop.RedrawGlass(target);
        }, StopCourseMotion);
    }

    private void StopCourseMotion()
    {
        if (!_movingCourse) return;
        _movingCourse = false;
        _courseMove.Stop();
        CourseInfoBox.RenderTransform = null;
        foreach (var target in Backdrop.GlassTargets)
            if (target.Visual == CourseInfoBox)
            {
                target.MoveDelta = default;
                Backdrop.RedrawGlass(target);
            }
        Backdrop.PrepareTransitionGlass(false);
    }
    private readonly Dictionary<GlassTarget, VisualTween> _resizing = new();

    // 旧布局完全淡出后再一次性提交新宽度、裁切与对齐。反复切换时只读最后一次选择。
    private void ChangeDisplayRegion()
    {
        if (Plugin.Settings is not { } settings) return;
        if (!settings.InterfaceAnimations || IsPreview || !IsLoaded || settings.AdjustingLayout || _appliedRegion == null ||
            _appliedRegion == settings.DisplayRegion && !_regionFade.Running)
        {
            StopSurfaceMotion();
            ApplyDisplayRegion();
            return;
        }

        StopCiMotion();
        StopCourseMotion();
        StopComponentMotion();
        double start = Shell.Opacity;
        // 两段共用时钟。丢帧时直接追到当前进度，不从迟到的那一帧重新计时。
        bool switched = false;
        _regionFade.Start(Shell, 510, t =>
        {
            const double split = .22;
            if (t < split)
            {
                Shell.Opacity = start * (1 - t / split);
                return;
            }
            if (!switched)
            {
                switched = true;
                Shell.Opacity = 0;
                Backdrop.PrepareTransitionGlass(true);
                ApplyDisplayRegion();
            }
            Shell.Opacity = (t - split) / (1 - split);
        }, () => Backdrop.PrepareTransitionGlass(false));
    }

    private void StopSurfaceMotion()
    {
        StopCiMotion();
        StopCourseMotion();
        Backdrop.PrepareTransitionGlass(false);
        _regionFade.Stop();
        Shell.Opacity = 1;
        StopComponentMotion();
    }

    private void StopComponentMotion()
    {
        if (_resizing.Count == 0) return;
        foreach (var (target, tween) in _resizing)
        {
            tween.Stop();
            target.ResizeDelta = default;
            if (target.Visual.Opacity > 0) target.Visual.Opacity = 1;
            target.Visual.RenderTransform = null;
            Backdrop.RedrawGlass(target);
        }
        _resizing.Clear();
    }

    private void AnimateComponent(GlassTarget target, Control control, SizeChangedEventArgs e)
    {
        if (Plugin.Settings?.InterfaceAnimations == false || _movingCi || _movingCourse || IsPreview || !IsLoaded || _regionFade.Running || !control.IsEffectivelyVisible ||
            control.Opacity == 0 || Plugin.Settings?.AdjustingLayout == true) return;
        var old = e.PreviousSize;
        var size = e.NewSize;
        if (size.Width < 1 || size.Height < 1 || old.Width < 1 || old.Height < 1) return;
        var dx = old.Width + target.ResizeDelta.X - size.Width;
        var dy = old.Height + target.ResizeDelta.Y - size.Height;
        // 忽略走秒和布局取整带来的微小波动。
        if (Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;

        if (!_resizing.TryGetValue(target, out var tween))
            _resizing[target] = tween = new VisualTween();
        var scale = new ScaleTransform();
        target.Anchor = control.HorizontalAlignment switch
        {
            HorizontalAlignment.Left => 0,
            HorizontalAlignment.Right => 1,
            _ => .5
        };
        control.RenderTransformOrigin = new RelativePoint(target.Anchor, .5, RelativeUnit.Relative);
        control.RenderTransform = scale;
        // 只插值画面。文字轻微缩放，玻璃按实际宽度过渡，折射缓存只按最终布局生成。
        tween.Start(control, 360, t =>
        {
            var delta = new Vector(dx * (1 - t), dy * (1 - t));
            target.ResizeDelta = delta;
            scale.ScaleX = 1 + Math.Clamp(dx / size.Width, -.1, .1) * (1 - t);
            scale.ScaleY = 1 + Math.Clamp(dy / size.Height, -.08, .08) * (1 - t);
            // 先淡再恢复，避免每次尺寸变化的第一帧突然变暗。
            control.Opacity = 1 - 1.25 * t * (1 - t);
            if (Backdrop.EffectiveGlassMode != Models.GlassMode.Off) Backdrop.RedrawGlass(target);
        }, () =>
        {
            _resizing.Remove(target);
            control.RenderTransform = null;
        });
    }
}
