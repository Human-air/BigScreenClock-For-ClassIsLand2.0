namespace EveningSelfStudyClock.NoiseDetection;

// 只保留五档时长和固定数量的趋势点。以实际有效音频时长累计，长课合并相邻点。
internal sealed class LessonVolume(DateTime start, string subject)
{
    public DateTime Start { get; } = start;
    public string Subject { get; } = subject;
    public int NormalCount { get; private set; }
    public int NoisyCount { get; private set; }
    public double Seconds { get; private set; }
    public double LongestQuiet { get; private set; }
    private double _quiet;
    private readonly double[] _levels = new double[5];
    private readonly double[] _trend = new double[60];
    private double _width = 15;

    public void Count(NoiseLevel level)
    {
        if (level == NoiseLevel.Noisy) NoisyCount++;
        else if (level == NoiseLevel.Normal) NormalCount++;
    }

    public void Interrupt() => _quiet = 0;

    public void Add(int slot, double seconds)
    {
        if (slot is < 0 or > 4 || !(seconds > 0 && seconds <= 2)) return;
        _levels[slot] += seconds;
        _quiet = slot == 0 ? _quiet + seconds : 0;
        LongestQuiet = Math.Max(LongestQuiet, _quiet);
        while (seconds > 0)
        {
            var i = (int)(Seconds / _width);
            if (i >= _trend.Length)
            {
                for (int j = 0; j < _trend.Length / 2; j++)
                    _trend[j] = _trend[j * 2] + _trend[j * 2 + 1];
                Array.Clear(_trend, _trend.Length / 2, _trend.Length / 2);
                _width *= 2;
                continue;
            }
            var part = Math.Min(seconds, (i + 1) * _width - Seconds);
            _trend[i] += slot * part;
            Seconds += part;
            seconds -= part;
        }
    }

    public double[] Trend()
    {
        var points = new double[(int)Math.Ceiling(Seconds / _width)];
        for (int i = 0; i < points.Length; i++)
            points[i] = _trend[i] / Math.Min(_width, Seconds - i * _width);
        return points;
    }

    public static string Duration(double seconds)
    {
        var total = (int)Math.Round(seconds);
        return total >= 60 ? $"{total / 60} 分 {total % 60} 秒" : $"{total} 秒";
    }

    internal double SecondsAt(int slot) => _levels[slot];
    internal string HighVolume => $"{Duration(_levels[3] + _levels[4])}（{(_levels[3] + _levels[4]) / Math.Max(Seconds, 1e-9):P0}）";
    public string Counts => $"一般 {NormalCount} 次　吵闹 {NoisyCount} 次";
    public string Distribution => string.Join("\n", _levels.Select((value, i) =>
        $"{NoiseLevelDisplay.SlotNames[i]}　{value / Math.Max(Seconds, 1e-9):P0}　{Duration(value)}"));
    public string Summary => $"{Subject}　{Start:HH:mm}\n有效采样 {Duration(Seconds)}\n最长连续安静 {Duration(LongestQuiet)}\n{Counts}";
}
