using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace EveningSelfStudyClock.Views;

public sealed partial class BackdropLayer
{
    // 复用 Avalonia 自己的绘制列表，不复制屏幕。阴影和位移允许超出原始矩形，
    // 仍由父层统一裁切。子控件使用本地坐标，采样始终按父层坐标计算。
    private sealed class GlassVisual(BackdropLayer owner, GlassTarget target, bool edge) : Control
    {
        internal GlassTarget Target => target;

        public override void Render(DrawingContext context)
        {
            if (!owner.CanWork || owner._glassMode == 0 || owner.FindPanel(target) is not { } panel) return;
            using var origin = context.PushTransform(Matrix.CreateTranslation(-Bounds.X, -Bounds.Y));
            using var clip = owner.CornerRadius == default ? default :
                context.PushClip(new RoundedRect(new Rect(owner.Bounds.Size), owner.CornerRadius));
            owner.DrawGlass(context, panel, edge);
        }
    }

    private bool _refreshQueued;

    internal void RedrawGlass(GlassTarget? target = null)
    {
        if (_inRenderPass)
        {
            // 预载图可能在 Render 中被接收。延后刷新，避免在绘制过程中修改视觉树。
            if (_refreshQueued) return;
            _refreshQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _refreshQueued = false;
                if (!_attached) return;
                InvalidateArrange();
                RedrawGlass();
            });
            return;
        }
        foreach (GlassVisual tile in VisualChildren)
            if (target == null || tile.Target == target) tile.InvalidateVisual();
    }
}
