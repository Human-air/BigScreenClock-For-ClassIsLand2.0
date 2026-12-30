using System.Diagnostics;
using Avalonia.Controls;

namespace EveningSelfStudyClock.Views;

/// <summary>只在过渡期间请求下一帧。中途反向、最小化或离开视觉树时丢弃旧回调。</summary>
internal sealed class VisualTween
{
    private int _generation;
    public bool Running { get; private set; }

    public void Stop()
    {
        _generation++;
        Running = false;
    }

    // 完整行程保留原时长。反向时从当前画面接续，短距离无需重新等完一整段。
    public void Fade(Control owner, int milliseconds, double from, double to, Action<double> apply, Action? finished = null)
    {
        var distance = Math.Clamp(Math.Abs(to - from), 0, 1);
        var duration = (int)Math.Round(milliseconds * Math.Sqrt(distance));
        Start(owner, duration, t => apply(t >= 1 ? to : from + (to - from) * t), finished);
    }

    public void Start(Control owner, int milliseconds, Action<double> update, Action? finished = null)
    {
        var generation = ++_generation;
        var root = TopLevel.GetTopLevel(owner);
        var start = Stopwatch.GetTimestamp();
        Running = true;
        Action<TimeSpan>? tick = null;

        void Tick(TimeSpan _)
        {
            if (generation != _generation) return;
            var t = milliseconds <= 0 ? 1 : Stopwatch.GetElapsedTime(start).TotalMilliseconds / milliseconds;
            if (Plugin.Settings?.InterfaceAnimations == false || t >= 1 || root == null || TopLevel.GetTopLevel(owner) != root)
            {
                Running = false;
                update(1);
                // 写入终点可能同步触发布局和下一段动画，旧动画不能再清理新状态。
                if (generation == _generation) finished?.Invoke();
                return;
            }
            update(t * t * (3 - 2 * t));
            if (generation == _generation) root.RequestAnimationFrame(tick ??= Tick);
        }
        Tick(default);
    }
}
