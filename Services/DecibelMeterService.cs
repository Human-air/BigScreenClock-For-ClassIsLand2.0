using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.NoiseDetection;
using NAudio.Wave;

namespace EveningSelfStudyClock.Services;

/// <summary>持续事件已触发（后台音频线程引发，调用方需自行调度到 UI 线程）。</summary>
public sealed class NoiseEventRaisedEventArgs : EventArgs
{
    public NoiseLevel Level { get; }
    internal int Period { get; init; }
    internal double PeakRms { get; init; }

    /// <summary>事件结算时的平滑 RMS。</summary>
    public double SmoothedRms { get; }

    public NoiseEventRaisedEventArgs(NoiseLevel level, double smoothedRms = 0)
    {
        Level = level;
        SmoothedRms = smoothedRms;
    }
}

/// <summary>
/// 麦克风音量检测服务。使用 NAudio 采集音频，走 V2 检测管线：
/// 原始 RMS/峰值 → EMA 平滑 → 迟滞分级 → 持续判定 → 显示等级 + 持续事件。
/// 检测逻辑全部在音频采样线程执行，不依赖任何 UI Timer。
/// </summary>
public class DecibelMeterService : INotifyPropertyChanged, IDisposable
{
    private readonly PluginSettings _settings;
    private readonly NoiseEventDetector _detector = new();
    // UI 仅发布分段边界，音频线程自行重置检测器，避免并发改写队列。
    private sealed record PeriodState(int Id, bool Blocked);
    private volatile PeriodState _period = new(0, false);
    private int _samplePeriod = -1;
    private double _segmentPeak;
    internal int Period => _period.Id;

    internal void SetCountingBlocked(bool blocked, bool newPeriod = false)
    {
        if (!newPeriod && blocked == _period.Blocked) return;
        _period = new(_period.Id + 1, blocked);
        CurrentSegmentLevel = null;
    }

    // 所有权与回调在 UI 线程切换。校准复用当前输入，独立打开时在结束后归还。
    private volatile Action<double, double>? _calibration;
    private volatile bool _clockMonitoring;
    private readonly NoiseEventDetector _previewDetector = new();
    private event Action<double, int, double>? PreviewSample;
    internal int InputIndex { get; private set; } = -1;

    // 预览只借用输入。大屏运行时旁听现成的分级，不能切断正在统计的课堂。
    internal bool Watch(Action<double, int, double> handler)
    {
        PreviewSample -= handler;
        if (!IsMonitoring)
        {
            if (_waveIn != null) StopMonitoringInternal();
            StartMonitoringInternal();
        }
        if (!IsMonitoring) return false;
        if (PreviewSample == null) _previewDetector.Reset();
        PreviewSample += handler;
        return true;
    }

    internal void Unwatch(Action<double, int, double> handler)
    {
        PreviewSample -= handler;
        if (PreviewSample == null && !_clockMonitoring && _calibration == null && _waveIn != null)
            StopMonitoringInternal();
    }

    private void Preview(double rms, double dt)
    {
        _previewDetector.GoodThreshold = _settings.DecibelGoodThreshold;
        _previewDetector.NormalThreshold = _settings.DecibelNormalThreshold;
        _previewDetector.NoisyThreshold = _settings.DecibelNoisyThreshold;
        var result = _previewDetector.Process(rms, dt);
        CurrentRms = result.SmoothedRms;
        NoiseLevelProgress = NoiseLevelDisplay.ProgressOf(result.Level, result.SmoothedRms,
            _settings.DecibelGoodThreshold, _settings.DecibelNormalThreshold, _settings.DecibelNoisyThreshold);
        PreviewSample?.Invoke(CurrentRms, NoiseLevelDisplay.SlotOf(result.Level, CurrentRms,
            _settings.DecibelNoisyThreshold), NoiseLevelProgress);
    }
    internal event Action<int, double>? LevelSample;
    internal event Action? InputInterrupted;

    internal bool BeginCalibration(Action<double, double> sample)
    {
        if (_calibration != null) return false;
        _calibration = sample;
        SetCountingBlocked(_period.Blocked, true);
        InputInterrupted?.Invoke();
        _previewDetector.Reset();
        if (!IsMonitoring) StartMonitoringInternal();
        if (IsMonitoring) return true;
        EndCalibration(sample);
        return false;
    }

    internal void EndCalibration(Action<double, double> sample)
    {
        if (_calibration != sample) return;
        _calibration = null;
        SetCountingBlocked(_period.Blocked, true);
        if (!_clockMonitoring && PreviewSample == null) StopMonitoringInternal();
    }

    internal bool IsCalibrating(Action<double, double> sample) => _calibration == sample && IsMonitoring;

    private WaveInEvent? _waveIn;
    private DateTime _lastDataReceived;
    private System.Timers.Timer? _watchdogTimer;
    /// <summary>「应当正在监听」的意图标记：StartMonitoring/StopMonitoring 维护，
    /// 不受设备自身 RecordingStopped 影响。系统睡眠唤醒后设备失效时，看门狗据此才能重启
    /// （此前看门狗只看 _isMonitoring，而设备失效会把它置 false，于是永远不再重启）。</summary>
    private volatile bool _shouldMonitor;
    private volatile int _monitorGeneration;
    private double _currentRms;
    private int _displayLevel; // 0-100 正数显示
    private string _noiseLevelText = "等待检测...";
    private double _noiseLevelProgress;
    private bool _isMonitoring;
    private string _statusMessage = "";
    private NoiseLevel? _currentSegmentLevel;
    private NoiseLevel? _lastSegmentLevel;

    // 调试日志
    private StreamWriter? _logWriter;
    private string? _logPath;
    private int _logLines;
    /// <summary>本文件第一行/最后一行的时刻，用于「记录跨度不足 N 分钟就删」的判定。</summary>
    private DateTime? _logFirstSample;
    private DateTime? _logLastSample;
    /// <summary>单个日志文件的硬上限（KB），超了就滚动新文件，防止一次开一晚上写出个巨无霸。
    /// 「按大小」的保留线比它高时以保留线为准，否则滚出来的文件会被当成不达标当场删掉。</summary>
    private const int LogRollSizeKb = 2048;

    private int LogRollThresholdKb =>
        _settings.LogKeepByDuration ? LogRollSizeKb : Math.Max(LogRollSizeKb, _settings.LogKeepMinKb);

    public DecibelMeterService(PluginSettings settings)
    {
        _settings = settings;
    }

    /// <summary>持续事件（一般/吵闹）已触发。Level 取值 Normal 或 Noisy。</summary>
    public event EventHandler<NoiseEventRaisedEventArgs>? NoiseEventRaised;

    public double CurrentRms
    {
        get => _currentRms;
        private set { _currentRms = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 正数音量级别 0-100（方便阅读）
    /// </summary>
    public int DisplayLevel
    {
        get => _displayLevel;
        private set { _displayLevel = value; OnPropertyChanged(); }
    }

    public string NoiseLevelText
    {
        get => _noiseLevelText;
        private set { _noiseLevelText = value; OnPropertyChanged(); }
    }

    public double NoiseLevelProgress
    {
        get => _noiseLevelProgress;
        private set { _noiseLevelProgress = value; OnPropertyChanged(); }
    }

    private static string InputName(int index)
    {
        try
        {
            var name = WaveInEvent.GetCapabilities(index).ProductName;
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        return $"输入设备 #{index + 1}";
    }

    private string _fallbackInput = "";
    public string FallbackInput
    {
        get => _fallbackInput;
        private set { _fallbackInput = value; OnPropertyChanged(); }
    }

    public bool IsMonitoring
    {
        get => _isMonitoring;
        private set { _isMonitoring = value; OnPropertyChanged(); }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set { _statusMessage = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 当前段起算后的实时归属（一般/吵闹），供「正在记录」提示显示；无段/未起算为 null。
    /// </summary>
    public NoiseLevel? CurrentSegmentLevel
    {
        get => _currentSegmentLevel;
        private set { _currentSegmentLevel = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 开始监听。优先使用系统默认麦克风（设备 -1），失败则自动搜索可用设备。
    /// </summary>
    public void StartMonitoring()
    {
        if (_clockMonitoring) return;
        _clockMonitoring = true;
        _shouldMonitor = true;
        _monitorGeneration++;
        _detector.Reset();
        _lastSegmentLevel = null;
        CurrentSegmentLevel = null;
        EnsureLogWriter();
        if (!IsMonitoring) StartMonitoringInternal();
        StartWatchdog();
    }

    private void StartMonitoringInternal()
    {
        try
        {
            int count = WaveInEvent.DeviceCount;
            if (count == 0)
            {
                NoiseLevelText = "未检测到麦克风";
                return;
            }

            // WinMM WAVE_MAPPER (-1) 优先使用系统默认输入，失败才逐个尝试。
            // 缓冲时长 = 采样间隔：块越大采样越稀，越省性能、越不拖日志与大屏时钟。
            var bufferMs = (int)Math.Clamp(_settings.SamplingIntervalSeconds * 1000, 100, 1000);
            foreach (var idx in Enumerable.Range(-1, count + 1))
            {
                WaveInEvent? wi = null;
                try
                {
                    wi = new WaveInEvent
                    {
                        DeviceNumber = idx,
                        WaveFormat = new WaveFormat(44100, 16, 1),
                        BufferMilliseconds = bufferMs
                    };
                    wi.DataAvailable += OnDataAvailable;
                    wi.RecordingStopped += OnRecordingStopped;
                    wi.StartRecording();
                    _waveIn = wi;
                    InputIndex = idx;
                    // 走属性而不是字段：界面靠 IsMonitoring 的通知才把「等待检测...」
                    // 换成实时档位文字（刚进大屏时钟一直显示等待检测就是漏了这个通知）
                    FallbackInput = idx < 0 ? "" : InputName(idx);
                    IsMonitoring = true;
                    _lastDataReceived = DateTime.Now;
                    return;
                }
                catch
                {
                    // 这台打不开就试下一台，但**这一台的实例必须放掉**：只 catch 不清理的话，
                    // 失败路径上开出去的设备句柄与缓冲会一直挂着；看门狗每 5 秒重启一轮，
                    // 设备被人占着的时候就会一轮攒一个，越攒越多。
                    try { wi?.StopRecording(); } catch { }
                    try { wi?.Dispose(); } catch { }
                }
            }

            NoiseLevelText = "无法打开任何麦克风";
        }
        catch (Exception ex)
        {
            IsMonitoring = false;
            NoiseLevelText = $"麦克风错误: {ex.Message}";
        }
    }

    /// <summary>
    /// 看门狗：只要还处于「应当监听」状态，一旦超过 5 秒没收到音频数据就整条链路重启。
    /// 睡眠唤醒后设备句柄失效是典型场景——此时必须重建 WaveInEvent，光对老实例
    /// StartRecording 是救不回来的；重启失败（设备还没醒）就下一个周期继续试，直到有数据为止。
    /// </summary>
    private void StartWatchdog()
    {
        _watchdogTimer?.Dispose();
        var generation = _monitorGeneration;
        _watchdogTimer = new System.Timers.Timer(5000);
        _watchdogTimer.Elapsed += (_, _) =>
        {
            if (!_shouldMonitor || generation != _monitorGeneration) return;
            if (_isMonitoring && (DateTime.Now - _lastDataReceived).TotalSeconds <= 5) return;

            System.Diagnostics.Debug.WriteLine("[DecibelMeter] 看门狗检测到数据中断，重启音频");
            Dispatcher.UIThread.Post(() =>
            {
                // 定时器停止后，UI 队列里仍可能留着上一次监听的重启任务。
                if (!_shouldMonitor || generation != _monitorGeneration) return;
                if (_isMonitoring && (DateTime.Now - _lastDataReceived).TotalSeconds <= 5) return;
                StopMonitoringInternal();
                StartMonitoringInternal();
            });
        };
        _watchdogTimer.Start();
    }

    private void StopWatchdog()
    {
        _watchdogTimer?.Stop();
        _watchdogTimer?.Dispose();
        _watchdogTimer = null;
    }

    public void StopMonitoring()
    {
        SetCountingBlocked(_period.Blocked, true);
        _clockMonitoring = false;
        _shouldMonitor = false;
        _monitorGeneration++;
        StopWatchdog();
        if (PreviewSample == null && _calibration == null) StopMonitoringInternal();
        else _previewDetector.Reset();
        CloseLogWriter();
    }

    private void StopMonitoringInternal()
    {
        // 先把引用摘掉再停：这样本实例异步回来的 RecordingStopped 会被当成「过期事件」忽略掉
        // （见 OnRecordingStopped 的判断），不会把紧接着新建的那次监听状态带坏。
        _calibration = null;
        InputInterrupted?.Invoke();
        var wi = _waveIn;
        _waveIn = null;
        FallbackInput = "";
        IsMonitoring = false;
        if (wi == null) return;

        wi.DataAvailable -= OnDataAvailable;
        wi.RecordingStopped -= OnRecordingStopped;
        try { wi.StopRecording(); } catch { }
        finally { try { wi.Dispose(); } catch { } }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        // 只认当前这个实例：重启时旧设备的 RecordingStopped 是异步回来的，
        // 晚到时会把新设备的监听状态误置成「未在监听」，看门狗又据此不再重启——
        // 这正是「睡眠唤醒后音量条短暂恢复一下再彻底哑掉」的原因。
        if (!ReferenceEquals(sender, _waveIn)) return;

        _isMonitoring = false;   // 字段直写：看门狗在别的线程上立刻要读它
        // 音频线程不能直接发通知（绑定会在非 UI 线程上刷新），Post 回 UI 线程再发
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(sender, _waveIn)) return;
            IsMonitoring = false;
            if (e.Exception != null) StatusMessage = $"录音异常: {e.Exception.Message}";
        });
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (!ReferenceEquals(sender, _waveIn)) return;
        var period = _period;
        var calibration = _calibration;
        _lastDataReceived = DateTime.Now;
        if (e.BytesRecorded == 0) return;

        try
        {
            int samples = e.BytesRecorded / 2;
            double sum = 0;
            double peak = 0;

            for (int i = 0; i < e.BytesRecorded; i += 2)
            {
                short sample16 = (short)(e.Buffer[i] | (e.Buffer[i + 1] << 8));
                double abs = Math.Abs(sample16 / 32768.0);
                sum += abs * abs;
                if (abs > peak) peak = abs;
            }

            double rawRms = Math.Sqrt(sum / samples);
            double dtSeconds = samples / (double)((WaveInEvent)sender!).WaveFormat.SampleRate;
            if (calibration != null || !_clockMonitoring)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (calibration != _calibration || !ReferenceEquals(sender, _waveIn) ||
                        (calibration == null && _clockMonitoring)) return;
                    Preview(rawRms, dtSeconds);
                    calibration?.Invoke(rawRms, dtSeconds);
                });
                return;
            }

            // 从设置实时同步检测器配置
            _detector.QuietThreshold = _settings.DecibelQuietThreshold;
            _detector.GoodThreshold = _settings.DecibelGoodThreshold;
            _detector.NormalThreshold = _settings.DecibelNormalThreshold;
            _detector.NoisyThreshold = _settings.DecibelNoisyThreshold;
            _detector.SustainSeconds = _settings.NoisySustainSeconds;
            _detector.NoisyContinuousSeconds = _settings.NoisyContinuousSeconds;
            _detector.NoisyWindowRequiredSeconds = _settings.NoisyWindowRequiredSeconds;
            _detector.FallWindowSeconds = _settings.FallWindowSeconds;

            // 段中切换算法：清掉上一套的段状态，避免两套字段混用
            var useV3 = _settings.NoiseAlgorithmVersion != 2;
            if (_detector.UseV3 != useV3 || _samplePeriod != period.Id)
            {
                _samplePeriod = period.Id;
                _segmentPeak = 0;
                _lastSegmentLevel = null;
                _detector.UseV3 = useV3;
                _detector.Reset();
            }

            // 按真实音频块时长传 dt（samples / 采样率），不假定固定 100ms，
            // 这样「持续判定时长」在现实时间上是准的
            var result = _detector.Process(rawRms, dtSeconds);

            // 显示：进度按 NoiseLevelDisplay 从检测器分级算出（与记录判定同源）。
            // 采样频率已由缓冲时长控制（默认每秒 5 次），每次采样直接把目标进度发给界面，
            // 条在两个采样点之间的滑动由 VM 的动画补平滑（这里不再节流，避免条看着一顿一顿）。
            var progress = NoiseLevelDisplay.ProgressOf(result.Level, result.SmoothedRms,
                _settings.DecibelGoodThreshold, _settings.DecibelNormalThreshold, _settings.DecibelNoisyThreshold);
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(sender, _waveIn) || period != _period || _calibration != null) return;
                CurrentRms = result.SmoothedRms;
                NoiseLevelProgress = progress;
                PreviewSample?.Invoke(CurrentRms, NoiseLevelDisplay.SlotOf(result.Level, CurrentRms,
                    _settings.DecibelNoisyThreshold), progress);
                if (!period.Blocked)
                    LevelSample?.Invoke(NoiseLevelDisplay.SlotOf(result.Level, result.SmoothedRms, _settings.DecibelNoisyThreshold), dtSeconds);
            });
            if (period != _period || !ReferenceEquals(sender, _waveIn)) return;
            if (period.Blocked)
            {
                result.EventFired = false;
                WriteDebugLog(rawRms, peak, result);
                return;
            }
            if (_detector.IsSegmentActive)
                _segmentPeak = Math.Max(_segmentPeak, result.SmoothedRms);

            // 计数：段结束结算事件（事件等级已由探测器按最近时间窗锁定判定）
            if (result.EventFired && result.EventLevel.HasValue)
            {
                NoiseEventRaised?.Invoke(this,
                    new NoiseEventRaisedEventArgs(result.EventLevel.Value, result.SmoothedRms) { Period = period.Id, PeakRms = _segmentPeak });
            }

            // 「正在记录」实时状态：段归属变化（起算/切换/结束）时通知 UI
            if (!_detector.IsSegmentActive) _segmentPeak = 0;
            if (result.SegmentLevel != _lastSegmentLevel)
            {
                _lastSegmentLevel = result.SegmentLevel;
                var level = result.SegmentLevel;
                Dispatcher.UIThread.Post(() => { if (period == _period && ReferenceEquals(sender, _waveIn)) CurrentSegmentLevel = level; });
            }

            WriteDebugLog(rawRms, peak, result);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Noise sample: {ex.GetType().Name}"); }
    }

    // ===== 调试日志（开发工具，设置项开关） =====

    // 音频回调线程在写日志，UI 线程（停监测 / 拨开关 / 看门狗）在关日志，同一支 StreamWriter
    // 两头一起碰就是「写一半被 Dispose」。所有碰 _logWriter 的地方都走这把锁。
    private readonly object _logGate = new();

    private void EnsureLogWriter()
    {
        lock (_logGate) EnsureLogWriterLocked();
    }

    /// <summary>已持有 <see cref="_logGate"/> 时用这个。</summary>
    private void EnsureLogWriterLocked()
    {
        if (_logWriter != null) return;
        if (!_settings.EnableNoiseDebugLog) return;
        try
        {
            var dir = Plugin.ConfigFolder;
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);

            // 清理过期日志：删除超过保留天数（默认 3 天）的旧 NoiseDebugLog-*.csv，防止开了忘关堆积
            try
            {
                var cutoff = DateTime.Now.AddDays(-_settings.LogRetentionDays);
                foreach (var old in Directory.EnumerateFiles(dir, "NoiseDebugLog-*.csv"))
                {
                    try { if (File.GetLastWriteTime(old) < cutoff) File.Delete(old); } catch { }
                }
            }
            catch { }

            // 每次开始监测 = 一个新文件，命名规则与 ClassIsland 自身日志一致：
            // 开始记录的 年-月-日-时-分-秒（同秒冲突时追加 -1/-2…）。
            var timestamp = DateTime.Now.ToString("y-M-d-HH-mm-ss");
            var path = Path.Combine(dir, $"NoiseDebugLog-{timestamp}.csv");
            for (int i = 1; File.Exists(path); i++)
                path = Path.Combine(dir, $"NoiseDebugLog-{timestamp}-{i}.csv");

            _logPath = path;
            _logWriter = new StreamWriter(path, append: false, System.Text.Encoding.UTF8);
            _logLines = 0;
            _logFirstSample = null;
            _logLastSample = null;
            WriteLogHeaderLocked();
        }
        catch { }
    }

    /// <summary>
    /// 文件开头记下这一轮用的各项参数。日志是隔几天才回看的，
    /// 没有这段就得回头猜当时阈值填的是多少，数据没法比对。
    /// </summary>
    private void WriteLogHeaderLocked()
    {
        if (_logWriter == null) return;
        var s = _settings;
        _logWriter.WriteLine($"# 记录开始,{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        _logWriter.WriteLine($"# 阈值 RMS,安静 {s.DecibelQuietThreshold:F4},良好 {s.DecibelGoodThreshold:F4}," +
                             $"一般 {s.DecibelNormalThreshold:F4},吵闹 {s.DecibelNoisyThreshold:F4}");
        _logWriter.WriteLine($"# 起算底线 {s.NoisySustainSeconds:F1}s,回落窗口 {s.FallWindowSeconds:F1}s," +
                             $"采样间隔 {s.SamplingIntervalSeconds:F2}s,保护时长 {(s.SkipFirst3Min ? s.SkipFirstMinutes : 0)}分钟");
        if (s.NoiseAlgorithmVersion == 2) _logWriter.WriteLine("# V2 吵闹时长占一半及以上记为吵闹");
        else _logWriter.WriteLine($"# V3 吵闹升级：连续 {s.NoisyContinuousSeconds:0.##}s 或最近 {NoiseEventDetector.NoisyWindowSeconds:0}s 内累计 {s.NoisyWindowRequiredSeconds:0.##}s，段结束结算一次");
        _logWriter.WriteLine("Time,RawRMS,Peak,SmoothRMS,Level,EpisodeLevel,EventState,Fired");
    }

    /// <summary>关闭当前日志文件。judge = true 时按保留规则决定去留（见 TryDeleteUnqualifiedLog）。</summary>
    private void CloseLogWriter(bool judge = true)
    {
        lock (_logGate)
        {
            try { _logWriter?.Flush(); _logWriter?.Dispose(); } catch { }
            _logWriter = null;
            if (judge && _logPath != null) TryDeleteUnqualifiedLog(_logPath);
            _logPath = null;
            _logFirstSample = null;
            _logLastSample = null;
        }
    }

    /// <summary>
    /// 保留规则：按设置里的「记录时长」或「文件大小」判断这份记录够不够格。
    /// 不够格（开着开关进出大屏时钟顺手录了几秒）就删掉，省得日志目录堆满废数据。
    /// 一行数据都没采到的文件不删——那往往是麦克风本身出了问题，留着有线索价值。
    /// </summary>
    private void TryDeleteUnqualifiedLog(string path)
    {
        if (_logFirstSample == null) return;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return;

            bool tooShort;
            if (_settings.LogKeepByDuration)
            {
                var span = (_logLastSample ?? _logFirstSample.Value) - _logFirstSample.Value;
                tooShort = span.TotalMinutes < _settings.LogKeepMinutes;
            }
            else
            {
                tooShort = info.Length < _settings.LogKeepMinKb * 1024L;
            }

            if (tooShort) info.Delete();
        }
        catch { }
    }

    private void WriteDebugLog(double rawRms, double peak, SampleResult result)
    {
        // 整段都在锁里：音频回调这条线程在写，UI 线程随时可能来关文件
        lock (_logGate)
        {
            // 开关中途拨动也即时生效：刚打开就补建文件，刚关闭就把这份结算掉（不必重进大屏时钟）
            if (_logWriter == null) EnsureLogWriterLocked();
            if (_logWriter == null) return;
            if (!_settings.EnableNoiseDebugLog) { CloseLogWriter(); return; }

            string eventState = !_detector.IsSegmentActive ? "无段"
                : _detector.SegmentLevel.HasValue ? "已起算" : "记录中";
            string episodeLevel = _detector.SegmentLevel?.ToString() ?? "";

            var now = DateTime.Now;
            _logFirstSample ??= now;
            _logLastSample = now;

            _logWriter.WriteLine(
                $"{now:HH:mm:ss.fff},{rawRms:F4},{peak:F4},{result.SmoothedRms:F4}," +
                $"{result.Level},{episodeLevel},{eventState},{result.EventFired}");
            if (++_logLines >= 20)
            {
                _logWriter.Flush();
                _logLines = 0;
                // 到这个硬上限就换新文件（换掉的这一份同样过一遍保留规则）
                if (_logPath != null)
                {
                    try
                    {
                        if (new FileInfo(_logPath).Length > LogRollThresholdKb * 1024L)
                        {
                            CloseLogWriter();
                            EnsureLogWriterLocked();
                        }
                    }
                    catch { }
                }
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public void Dispose()
    {
        PreviewSample = null;
        _calibration = null;
        StopMonitoring();
        GC.SuppressFinalize(this);
    }
}
