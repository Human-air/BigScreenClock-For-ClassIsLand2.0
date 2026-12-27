namespace EveningSelfStudyClock.NoiseDetection;

internal sealed record RoomCalibration(double Quiet, double Good, double Normal, double Noisy)
{
    // 取安静时的偏高值和正常交流的中间值，减少偶发拍桌声的影响。
    internal static RoomCalibration? Estimate(List<double> quiet, List<double> talking)
    {
        if (quiet.Count < 15 || talking.Count < 15) return null;
        quiet.Sort();
        talking.Sort();
        var floor = quiet[quiet.Count * 9 / 10];
        var speech = talking[talking.Count / 2];
        if (!double.IsFinite(floor) || !double.IsFinite(speech) || floor <= 0 ||
            speech < Math.Max(0.003, floor * 1.5) || speech >= 0.8) return null;

        var baseline = Math.Max(0.001, floor);
        var span = speech - baseline;
        var noisy = Math.Max(speech * 1.35, Math.Min(talking[talking.Count * 8 / 10] * 1.1, speech * 2));
        return new(Math.Round(baseline, 4), Math.Round(baseline + span * .3, 4),
            Math.Round(baseline + span * .8, 4), Math.Min(1, Math.Round(noisy, 4)));
    }
}
