using EveningSelfStudyClock.Models;

namespace EveningSelfStudyClock.Helpers;

internal enum GlassFallbackReason { SlowRendering, RenderingFailed, UiStall, FrameDrop }

internal static class GlassFallbackMessages
{
    internal static string Description(this GlassFallbackReason reason) => reason switch
    {
        GlassFallbackReason.RenderingFailed => "玻璃渲染多次失败",
        GlassFallbackReason.SlowRendering => "玻璃渲染持续缓慢",
        GlassFallbackReason.FrameDrop => "翻页动画掉帧",
        _ => "界面反复卡顿",
    };
}

/// <summary>先降低折射分辨率，再根据当前档位的新压力逐级降档。</summary>
internal sealed class AdaptiveGlassQuality
{
    internal const double StallMilliseconds = 1000;
    internal const double ReducedScale = 0.65;
    private const int RequiredSignals = 3;
    private long? _stableSince;
    private GlassMode _requested;
    private int _slowBakes;
    private int _failedBakes;
    private int _stalls;
    private TimeSpan _firstStall;
    private TimeSpan? _lastBake;

    public GlassMode Mode { get; private set; }
    public bool Reduced { get; private set; }

    public void Reset(GlassMode mode)
    {
        _requested = Mode = mode;
        Reduced = false;
        ClearSignals();
    }

    public void ClearSignals()
    {
        _stableSince = null;
        _slowBakes = 0;
        _failedBakes = 0;
        _stalls = 0;
        _lastBake = null;
    }

    public GlassFallbackReason? ObserveBake(TimeSpan now, double milliseconds, bool failed)
    {
        if (_lastBake is { } previous && now - previous > TimeSpan.FromSeconds(20))
        {
            _slowBakes = 0;
            _failedBakes = 0;
        }
        if (failed || milliseconds >= 850) _stableSince = null;
        _lastBake = now;
        _failedBakes = failed ? _failedBakes + 1 : 0;
        _slowBakes = !failed && milliseconds >= 850 ? _slowBakes + 1 : 0;

        if (_failedBakes >= RequiredSignals) return GlassFallbackReason.RenderingFailed;
        if (!Reduced && _slowBakes >= RequiredSignals) return GlassFallbackReason.SlowRendering;
        return null;
    }

    public bool ObserveStall(TimeSpan now)
    {
        _stableSince = null;
        if (_stalls == 0 || now - _firstStall > TimeSpan.FromSeconds(20))
        {
            _firstStall = now;
            _stalls = 0;
        }
        return ++_stalls >= RequiredSignals;
    }

    // 每连续稳定一分钟，只试升一级，不能超过用户选择的档位。
    public bool TryRecover(long nowMs, bool stable)
    {
        if (!stable || (Mode == _requested && !Reduced))
        {
            _stableSince = null;
            return false;
        }
        _stableSince ??= nowMs;
        if (nowMs - _stableSince.Value < 60_000) return false;
        if (Reduced) Reduced = false;
        else if (Mode == GlassMode.Translucent) Mode = GlassMode.Frosted;
        else if (Mode == GlassMode.Frosted && _requested == GlassMode.Liquid)
        {
            Mode = GlassMode.Liquid;
            Reduced = true;
        }
        else return false;
        ClearSignals();
        return true;
    }

    public void Lower()
    {
        if (Mode == GlassMode.Liquid && !Reduced)
            Reduced = true;
        else
        {
            Mode = Mode == GlassMode.Liquid ? GlassMode.Frosted : GlassMode.Translucent;
            Reduced = false;
        }
        ClearSignals();
    }
}
