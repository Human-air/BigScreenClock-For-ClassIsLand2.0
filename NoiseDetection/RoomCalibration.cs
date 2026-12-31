using EveningSelfStudyClock.Models;

namespace EveningSelfStudyClock.NoiseDetection;

internal sealed record RoomCalibration(double Quiet, double Good, double Normal, double Noisy)
{
    private const double Gap = .0001;
    public static RoomCalibration Read(PluginSettings settings) => new(settings.DecibelQuietThreshold,
        settings.DecibelGoodThreshold, settings.DecibelNormalThreshold, settings.DecibelNoisyThreshold);

    // 按显示精度界定间隔。旧版允许四档重合，第一次实际编辑时再修复，打开页面不写配置。
    public double[] Values => [Quiet, Good, Normal, Noisy];
    public RoomCalibration Ordered()
    {
        var v = Values;
        for (int i = 0; i < v.Length; i++)
        {
            var min = i == 0 ? .001 : v[i-1] + Gap;
            v[i] = Math.Round(Math.Clamp(double.IsFinite(v[i]) ? v[i] : min, min, 1 - (3-i)*Gap), 4);
        }
        return new(v[0], v[1], v[2], v[3]);
    }

    public (double Min, double Max) Range(int index)
    {
        var v = Values;
        return (index == 0 ? .001 : Math.Round(v[index-1] + Gap, 4),
                index == 3 ? 1 : Math.Round(v[index+1] - Gap, 4));
    }

    public RoomCalibration Change(int index, double requested)
    {
        var (min, max) = Range(index);
        var v = Values;
        v[index] = Math.Round(Math.Clamp(requested, min, max), 4);
        return new(v[0], v[1], v[2], v[3]);
    }

    // 从同一个基准计算整组倍率，不将拖动时四舍五入的误差累积到下一帧。
    public (double Min, double Max) SensitivityBounds()
    {
        // 浮点舍入造成的最小间隔由 Ordered 补齐，不能因一对阈值挤在一起就锁死整组。
        return (Math.Min(0, Math.Log2(Noisy)), Math.Max(0, Math.Log2(Quiet / .001)));
    }

    public RoomCalibration Scale(double stops)
    {
        var (min, max) = SensitivityBounds();
        var ratio = Math.Pow(2, -Math.Clamp(stops, min, max));
        return new RoomCalibration(Quiet*ratio, Good*ratio, Normal*ratio, Noisy*ratio).Ordered();
    }

    public void Apply(PluginSettings s)
    {
        // 先降低前档，再从后往前提高，避免中途读到逆序阈值。
        if (Quiet < s.DecibelQuietThreshold) s.DecibelQuietThreshold = Quiet;
        if (Good < s.DecibelGoodThreshold) s.DecibelGoodThreshold = Good;
        if (Normal < s.DecibelNormalThreshold) s.DecibelNormalThreshold = Normal;
        if (Noisy != s.DecibelNoisyThreshold) s.DecibelNoisyThreshold = Noisy;
        if (Normal != s.DecibelNormalThreshold) s.DecibelNormalThreshold = Normal;
        if (Good != s.DecibelGoodThreshold) s.DecibelGoodThreshold = Good;
        if (Quiet != s.DecibelQuietThreshold) s.DecibelQuietThreshold = Quiet;
    }

    public static RoomCalibration? Estimate(IReadOnlyList<RoomSample> samples, out string reason)
    {
        var centers = new double[4];
        for (int i = 0; i < centers.Length; i++)
        {
            var rows = samples.Where(x => x.Band == i && x.Valid).ToArray();
            if (rows.Length == 0)
            {
                reason = $"还缺少「{NoiseLevelDisplay.SlotNames[i]}」样本。每档至少一次，建议三次。";
                return null;
            }
            centers[i] = rows.Average(x => x.Mean);
            if (i > 0 && centers[i] - centers[i-1] < Math.Max(.0004, centers[i-1]*.05))
            {
                reason = $"「{NoiseLevelDisplay.SlotNames[i-1]}」和「{NoiseLevelDisplay.SlotNames[i]}」音量过近或顺序相反，请重新标记或补采。";
                return null;
            }
        }
        if (centers[0] < .001 || centers[3] >= .999)
        {
            reason = "输入过低或已饱和，请检查麦克风增益并重新采集。";
            return null;
        }
        reason = "";
        return new RoomCalibration(centers[0], (centers[0]+centers[1])/2,
            (centers[1]+centers[2])/2, (centers[2]+centers[3])/2).Ordered();
    }
}

internal sealed record RoomSample(int Band, double Seconds, double Mean)
{
    internal bool Valid => Band is >= 0 and <= 3 && Seconds is >= 1.999999 and <= 30.001 && Mean is >= 0 and <= 1;
}

// 只接收大屏已算出的音量值。按音频块的实际时长加权，边界块只算落在窗口里的部分。
// 切换场景或输入时由服务换掉整个窗口，旧回调即使晚到也不能混入新数据。
internal sealed class VolumeHistory
{
    private const double Window = 10;
    private readonly Queue<(double Rms, double Seconds)> _values = new();
    private double _seconds;
    private long _lastTick;
    private double _interval;

    internal void Add(double rms, double seconds, long tick)
    {
        if (rms is not (>= 0 and <= 1) || seconds is not (> 0 and <= 2)) return;
        lock (_values)
        {
            if (_values.Count != 0 && (tick < _lastTick || tick - _lastTick > seconds * 1000 + 500))
            {
                _values.Clear();
                _seconds = 0;
            }
            _lastTick = tick;
            _interval = seconds;
            _values.Enqueue((rms, seconds));
            _seconds += seconds;
            while (_seconds - _values.Peek().Seconds >= Window - 1e-7)
                _seconds -= _values.Dequeue().Seconds;
        }
    }

    internal RoomSample? Read(int band, long tick)
    {
        lock (_values)
        {
            if (band is < 0 or > 3 || _seconds < Window - 1e-7 || tick < _lastTick ||
                tick - _lastTick > _interval * 1000 + 300) return null;
            var extra = _seconds - Window;
            double sum = 0;
            foreach (var (rms, seconds) in _values)
            {
                sum += rms * (seconds - extra);
                extra = 0;
            }
            return new RoomSample(band, Window, Math.Clamp(sum / Window, 0, 1));
        }
    }
}
