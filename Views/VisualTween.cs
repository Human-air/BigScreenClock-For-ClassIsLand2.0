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

    public void Start(Control owner, int milliseconds, Action<double> update, Action? finished = null)
    {
        var generation = ++_generation;
        var root = TopLevel.GetTopLevel(owner);
        var start = Stopwatch.GetTimestamp();
        Running = true;

        void Tick(TimeSpan _)
        {
            if (generation != _generation) return;
            var t = Stopwatch.GetElapsedTime(start).TotalMilliseconds / milliseconds;
            if (Plugin.Settings?.InterfaceAnimations == false || t >= 1 || root == null || TopLevel.GetTopLevel(owner) != root)
            {
                Running = false;
                update(1);
                finished?.Invoke();
                return;
            }
            update(t * t * (3 - 2 * t));
            root.RequestAnimationFrame(Tick);
        }
        Tick(default);
    }
}
