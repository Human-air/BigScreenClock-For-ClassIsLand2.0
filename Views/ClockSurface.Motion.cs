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
        // 在旧布局尚未淡完时切回原侧，直接恢复亮度，避免再闪黑一次。
        if (_appliedRegion == settings.DisplayRegion)
        {
            ApplyDisplayRegion();
            _regionFade.Fade(Shell, 510, start, 1, opacity => Shell.Opacity = opacity,
                () => Backdrop.PrepareTransitionGlass(false));
            return;
        }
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
        // 反向变化恰好回到原尺寸时，也要撤掉仍在跑的旧动画。
        if (Math.Abs(dx) < 4 && Math.Abs(dy) < 4)
        {
            if (_resizing.Remove(target, out var interrupted))
            {
                interrupted.Stop();
                target.ResizeDelta = default;
                control.RenderTransform = null;
                Backdrop.RedrawGlass(target);
            }
            return;
        }

        if (!_resizing.TryGetValue(target, out var tween))
            _resizing[target] = tween = new VisualTween();
        // 中途又换了尺寸时，文字从当前显示大小接续，玻璃仍按最终布局烘焙。
        var scale = control.RenderTransform as ScaleTransform ?? new ScaleTransform();
        var sx = Math.Clamp(old.Width * scale.ScaleX / size.Width - 1, -.06, .06);
        var sy = Math.Clamp(old.Height * scale.ScaleY / size.Height - 1, -.05, .05);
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
            scale.ScaleX = 1 + sx * (1 - t);
            scale.ScaleY = 1 + sy * (1 - t);
            if (Backdrop.EffectiveGlassMode != Models.GlassMode.Off) Backdrop.RedrawGlass(target);
        }, () =>
        {
            _resizing.Remove(target);
            control.RenderTransform = null;
        });
    }
}
