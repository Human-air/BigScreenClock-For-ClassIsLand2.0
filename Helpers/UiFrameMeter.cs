using Avalonia.Controls;

namespace EveningSelfStudyClock.Helpers;

// 统计 Avalonia 动画帧回调。它反映 UI 线程推进画面的频率，不能测量显卡实际送显次数。
internal sealed class UiFrameMeter
{
    private TopLevel? _source;
    private Action<TimeSpan>? _callback;
    internal long Frames { get; private set; }

    internal void SetSource(TopLevel? source)
    {
        if (ReferenceEquals(source, _source)) return;
        _source = source;
        _callback = null;
        if (source == null) return;

        // 每次启用仅生成一个委托。停用后排队中的旧回调到达时直接退出。
        Action<TimeSpan>? callback = null;
        callback = _ =>
        {
            if (!ReferenceEquals(callback, _callback)) return;
            Frames++;
            source.RequestAnimationFrame(callback!);
        };
        _callback = callback;
        source.RequestAnimationFrame(callback);
    }
}

internal struct FrameRateWindow
{
    private long _startMs, _startFrames, _lastMs, _lastFrames;
    internal int? Minimum { get; private set; }

    internal void Reset(long nowMs, long frames)
    {
        _startMs = _lastMs = nowMs;
        _startFrames = _lastFrames = frames;
        Minimum = null;
    }

    internal int? Sample(long nowMs, long frames)
    {
        if (nowMs - _lastMs < 1000) return null;
        var rate = Rate(nowMs - _lastMs, frames - _lastFrames);
        Minimum = Math.Min(Minimum ?? rate, rate);
        _lastMs = nowMs;
        _lastFrames = frames;
        return rate;
    }

    internal int Average(long nowMs, long frames) => Rate(nowMs - _startMs, frames - _startFrames);

    private static int Rate(long elapsed, long frames)
        => elapsed <= 0 ? 0 : (int)Math.Round(Math.Max(0, frames) * 1000d / elapsed);
}
