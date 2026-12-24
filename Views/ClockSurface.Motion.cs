using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace EveningSelfStudyClock.Views;

public partial class ClockSurface
{
    private readonly VisualTween _regionFade = new();
    private readonly Dictionary<GlassTarget, VisualTween> _resizing = new();

    // 旧布局完全淡出后再一次性提交新宽度、裁切与对齐。反复切换时只读最后一次选择。
    private void ChangeDisplayRegion()
    {
        if (Plugin.Settings is not { } settings) return;
        if (IsPreview || !IsLoaded || settings.AdjustingLayout || _appliedRegion == null ||
            _appliedRegion == settings.DisplayRegion && !_regionFade.Running)
        {
            StopSurfaceMotion();
            ApplyDisplayRegion();
            return;
        }

        StopComponentMotion();
        double start = Shell.Opacity;
        // 两段共用时钟。丢帧时直接追到当前进度，不从迟到的那一帧重新计时。
        bool switched = false;
        _regionFade.Start(Shell, 510, t =>
        {
            const double split = .4;
            if (t < split)
            {
                Shell.Opacity = start * (1 - t / split);
                return;
            }
            if (!switched)
            {
                switched = true;
                Shell.Opacity = 0;
                ApplyDisplayRegion();
            }
            Shell.Opacity = (t - split) / (1 - split);
        });
    }

    private void StopSurfaceMotion()
    {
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
        }
        _resizing.Clear();
        Backdrop.InvalidateVisual();
    }

    private void AnimateComponent(GlassTarget target, Control control, SizeChangedEventArgs e)
    {
        if (IsPreview || !IsLoaded || _regionFade.Running || !control.IsEffectivelyVisible ||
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
            if (Backdrop.EffectiveGlassMode != Models.GlassMode.Off) Backdrop.InvalidateVisual();
        }, () =>
        {
            _resizing.Remove(target);
            control.RenderTransform = null;
        });
    }
}
