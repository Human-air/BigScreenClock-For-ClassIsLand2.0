using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Timers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Icons;
using ClassIsland.Core.Models.AttachedSettings;
using ClassIsland.Core.Models.Components;
using ClassIsland.Shared.Enums;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.NoiseDetection;
using EveningSelfStudyClock.Services;
using EveningSelfStudyClock.Views;
using Microsoft.Extensions.DependencyInjection;

namespace EveningSelfStudyClock.ViewModels;

public partial class FullScreenClockViewModel : INotifyPropertyChanged
{
    private readonly PluginSettings _settings;
    private readonly DecibelMeterService _decibelService;
    private readonly CameraActivityService _cameraService;
    private readonly FeishuNotifier _feishu;
    private readonly IServiceProvider _serviceProvider;
    private readonly EarthquakeReader _earthquakeReader;
    private readonly NoiseCounter _counter = new();
    private readonly Lazy<IExactTimeService?> _exactTimeService;
    private System.Timers.Timer? _updateTimer;
    private DispatcherTimer? _clockTimer;
    private CoalescedUiWork? _refreshWork;
    private FullScreenClockWindow? _window;

    /// <summary>
    /// CI 里设置的时间偏移（秒）。正 = 打铃提前，负 = 打铃延后。
    /// </summary>
    private int _timeOffsetSeconds;

    // 计数显示颜色：一般 = 黄，吵闹 = 红。两套主题各一版（浅底上原色太亮看不清）
    private static readonly IBrush CountNormalBrush = new SolidColorBrush(Color.Parse(SemanticColors.CountNormalHex(false)));
    private static readonly IBrush CountNoisyBrush = new SolidColorBrush(Color.Parse(SemanticColors.CountNoisyHex(false)));
    private static readonly IBrush CountNormalLightBrush = new SolidColorBrush(Color.Parse(SemanticColors.CountNormalHex(true)));
    private static readonly IBrush CountNoisyLightBrush = new SolidColorBrush(Color.Parse(SemanticColors.CountNoisyHex(true)));

    /// <summary>当前主题下「一般」计数色。</summary>
    private IBrush CountNormal => Chrome.IsLight ? CountNormalLightBrush : CountNormalBrush;

    /// <summary>当前主题下「吵闹」计数色。</summary>
    private IBrush CountNoisy => Chrome.IsLight ? CountNoisyLightBrush : CountNoisyBrush;

    /// <summary>给设置页预览的「一般」示意文字用，跟真实计数同一份语义色。</summary>
    public IBrush CountNormalForeground => CountNormal;

    /// <summary>给设置页预览的「吵闹」示意文字用。</summary>
    public IBrush CountNoisyForeground => CountNoisy;

    // 计数区「暂未记录到吵闹」前的对勾图标字形（矢量）
    private static readonly string CheckIcon = IconGlyph.Of(LucideIconKind.CircleCheck);

    // 音量条档位：档位名来自 NoiseLevelDisplay（与检测器分级同源），
    // 五档高亮、右侧状态、填充色全部以 AnimatedProgress 反推出的 CurrentSlot 为唯一源，避免不同步。
    private static readonly string[] SlotNames = NoiseLevelDisplay.SlotNames;

    /// <summary>五档文字色（未达到该档）：深色 / 明亮两套（明亮用压暗版，白底上才看得清）。</summary>
    private static readonly IBrush[] SlotTextBrushesDark = BuildSlotBrushes(LevelSlotCalculator.SlotTextColors(false));
    private static readonly IBrush[] SlotTextBrushesLight = BuildSlotBrushes(LevelSlotCalculator.SlotTextColors(true));

    /// <summary>当前档位和填充条共用缓存的强调色。</summary>
    private static readonly IBrush[] SlotReachedBrushesDark = BuildReachedBrushes(false);
    private static readonly IBrush[] SlotReachedBrushesLight = BuildReachedBrushes(true);

    /// <summary>逐档取「已达到」色（<see cref="LevelSlotCalculator.ReachedColorOf"/>）。</summary>
    private static IBrush[] BuildReachedBrushes(bool light)
    {
        var colors = new uint[SlotNames.Length];
        for (var i = 0; i < colors.Length; i++)
            colors[i] = LevelSlotCalculator.ReachedColorOf(i, light);
        return BuildSlotBrushes(colors);
    }

    private static IBrush[] BuildSlotBrushes(uint[] colors)
    {
        var brushes = new IBrush[colors.Length];
        for (var i = 0; i < brushes.Length; i++)
        {
            var c = colors[i];
            brushes[i] = new SolidColorBrush(Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c));
        }
        return brushes;
    }

    private readonly ObservableCollection<NoiseLevelSlotItem> _noiseLevelSlots = new();

    private string _currentTime = "00:00:00";
    private string _flipH1 = "0", _flipH2 = "0", _flipM1 = "0", _flipM2 = "0", _flipS1 = "0", _flipS2 = "0";
    private bool _useFlipClock;                     // 与设置项同默认：关闭，构造时再从设置里读一次
    private string _currentDate = "";
    private string _currentCourseName = "";
    private string _currentClassName = "";
    private bool _isWindowVisible;
    private bool _isInBreak;
    private bool _hasCurrentLesson;
    private bool CanShowCounter => _settings.RecordingEnabled && _settings.ShowNoisyCounter && _hasCurrentLesson &&
        !_isInBreak && !string.IsNullOrWhiteSpace(_currentClassName);
    private DateTime _classStartTime;
    private string _courseInfoText = "";
    private DaySchedule _today = new(DateTime.MinValue, []);
    private IReadOnlyList<TimeSlot> _todaySlots => _today.Slots;

    // CI「时间点附加信息」的设置（主界面 → 组件 → 课程表）。默认值与 CI 出厂一致。
    private bool _showTimePointExtra = true;
    private int _timePointExtraType;
    private bool _countdownEnabled = true;
    private int _countdownSeconds = 60;
    private int _extraInfo4ShowSeconds = 300;   // 「剩余时间」剩这么多秒时切成精确倒计时
    private bool _nonExactCountdown;            // 模糊倒计时：按分钟取整而不是到秒

    // ===== 飞书推送会话状态 =====
    private bool _feishuSessionActive;
    private DateTime _feishuSessionStart;
    private int _sessionNormal;
    private int _sessionNoisy;
    private DateTime _lastNoiseNotifyNormal = DateTime.MinValue;
    private DateTime _lastNoiseNotifyNoisy = DateTime.MinValue;
    private System.Timers.Timer? _antiScreensaverTimer;
    private string? _noisyDisplaySignature;
    private bool _showCountRules;

    // ===== 提醒面板数据（跟随 CI 组件配置 + CI 天气缓存 + 摄像头占用） =====
    private readonly ReminderData _reminderData = new();
    /// <summary>天气预警（CI 缓存读来的，60 秒刷新一次）。</summary>
    private readonly List<AlertInfo> _weatherAlerts = new();
    private int _reminderTick;
    private DateTime _lastWeatherRead = DateTime.MinValue;
    private DateTime _lastWeatherSuccess = DateTime.MinValue;

    internal CalibrationSession Calibration { get; }

    public FullScreenClockViewModel(
        PluginSettings settings,
        DecibelMeterService decibelService,
        CameraActivityService cameraService,
        FeishuNotifier feishu,
        IServiceProvider serviceProvider)
    {
        _settings = settings;
        _decibelService = decibelService;
        Calibration = new CalibrationSession(settings, decibelService);
        _cameraService = cameraService;
        _feishu = feishu;
        _serviceProvider = serviceProvider;
        _earthquakeReader = new EarthquakeReader(serviceProvider);

        // 惰性缓存 IExactTimeService，避免每次调用查服务
        _exactTimeService = new Lazy<IExactTimeService?>(() =>
        {
            try { return _serviceProvider.GetService<IExactTimeService>(); }
            catch { return null; }
        });

        _decibelService.PropertyChanged += OnDecibelPropertyChanged;
        _decibelService.NoiseEventRaised += OnNoiseEventRaised;
        _decibelService.LevelSample += RecordLevel;
        _decibelService.InputInterrupted += () => _lesson?.Interrupt();
        _settings.PropertyChanged += OnSettingsPropertyChanged;
        _useFlipClock = _settings.FlipClockEnabled;

        for (var i = 0; i < SlotNames.Length; i++)
            _noiseLevelSlots.Add(new NoiseLevelSlotItem(SlotNames[i], SlotTextBrushesDark[i], SlotReachedBrushesDark[i]));
        ApplySlotTheme();
        UpdateNoiseLevelSlots();
    }

    /// <summary>
    /// CI 的"虚拟本地时间"（含时间偏移），用于课程定位/保护计时。
    /// 大时钟显示仍用真实北京时间，学生看到的是准确时间。
    /// </summary>
    private DateTime NowVirtual
    {
        get
        {
            try { return _exactTimeService.Value?.GetCurrentLocalDateTime() ?? DateTime.Now; }
            catch { return DateTime.Now; }
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PluginSettings.ActiveScene)) Calibration.SourceChanged();
        if (args.PropertyName is nameof(PluginSettings.ProtectedSections) or nameof(PluginSettings.SettingsPasswordHash)
            or nameof(PluginSettings.LockWithManagementPassword)) Calibration.SetEnabled(false);
        if (args.PropertyName == nameof(PluginSettings.ClockBrightness))
            OnPropertyChanged(nameof(ClockOpacity));
        else if (args.PropertyName == nameof(PluginSettings.ActiveScene) ||
                 args.PropertyName == nameof(PluginSettings.RecordingEnabled) && !_settings.ApplyingScene)
        {
            _decibelService.SetCountingBlocked(_isInBreak || IsInProtection(), newPeriod: true);
            _lesson?.Interrupt();
            if (args.PropertyName == nameof(PluginSettings.ActiveScene)) ApplyThemePalette();
            UpdateRecording();
            UpdateNoisyDisplay();
        }
        else if (args.PropertyName == nameof(PluginSettings.ShowDecibelMeter))
            ShowDecibelMeter = _settings.ShowDecibelMeter;
        else if (args.PropertyName == nameof(PluginSettings.ShowCourseInfo))
            ShowCourseInfo = _settings.ShowCourseInfo;
        else if (args.PropertyName is nameof(PluginSettings.FontColor) or nameof(PluginSettings.BackgroundColor)
            or nameof(PluginSettings.NoiseTitleColor) or nameof(PluginSettings.CourseInfoColor) or nameof(PluginSettings.ProgressColor))
            RefreshAppearanceBindings();
        else if (args.PropertyName is nameof(PluginSettings.ClockFontSize)
            or nameof(PluginSettings.CourseInfoFontSize)
            or nameof(PluginSettings.CountFontSize))
        {
            // 字号：设置页那边每拖一格就写一次设置，这里立刻搬到界面上。
            //
            // 以前字号只靠设置页那根 200 毫秒防抖的「重读一遍」同步，而防抖是「一停手才计时」：
            // 拖的过程中一直不动，手指打个顿才跳一下 —— 看着就是一卡一卡的。
            // 位置滑块是即时读设置的（ClockSurface 里直接吃 ClockPositionPercent），
            // 所以同样在拖，位置丝滑、字号发顿。这里补上这一条即时通道，两边就一样了。
            ClockFontSize = _settings.ClockFontSize;
            CourseInfoFontSize = _settings.CourseInfoFontSize;
            CountFontSize = _settings.CountFontSize;
        }
        else if (args.PropertyName == nameof(PluginSettings.FlipClockEnabled))
        {
            UseFlipClock = _settings.FlipClockEnabled;
        }
        else if (args.PropertyName is nameof(PluginSettings.SkipFirst3Min)
            or nameof(PluginSettings.SkipFirstMinutes)
            or nameof(PluginSettings.NoisySustainSeconds)
            or nameof(PluginSettings.FallWindowSeconds)
            or nameof(PluginSettings.NoisyContinuousSeconds)
            or nameof(PluginSettings.NoisyWindowRequiredSeconds)
            or nameof(PluginSettings.NoiseAlgorithmVersion))
        {
            OnPropertyChanged(nameof(CountRulesText));
        }
        else if (args.PropertyName is nameof(PluginSettings.ShowReminderPanel)
            or nameof(PluginSettings.ShowWeatherReminder)
            or nameof(PluginSettings.ShowCountdownReminder)
            or nameof(PluginSettings.ShowTextReminder)
            or nameof(PluginSettings.ShowRainReminder))
        {
            // 总开关关掉时，顶部已展开的预警详情弹幕也一并收起
            if (args.PropertyName == nameof(PluginSettings.ShowReminderPanel) && !_settings.ShowReminderPanel)
                ExpandedAlertDetail = null;
            NotifyReminderChanged();
        }
        else if (args.PropertyName is nameof(PluginSettings.DateDisplayMode))
        {
            OnPropertyChanged(nameof(DateDisplayModeIndex));
            OnPropertyChanged(nameof(ShowGregorianDate));
            OnPropertyChanged(nameof(ShowLunarDate));
        }
        else if (args.PropertyName is nameof(PluginSettings.ShowEarthquakeReminder))
        {
            // 地震提醒开关：立刻显示/收起，不用等下一次整点刷新
            UpdateEarthquakeAlert();
        }
        else if (args.PropertyName is nameof(PluginSettings.ShowAlertsReminder)
            or nameof(PluginSettings.ShowCameraReminder)
            or nameof(PluginSettings.CameraAlertFontSize)
            or nameof(PluginSettings.MonitoredCameras)
            or nameof(PluginSettings.CameraListFilled)
            or nameof(PluginSettings.ShowSolarTermReminder)
            or nameof(PluginSettings.ShowCoolingReminder)
            or nameof(PluginSettings.CoolingAlertThreshold))
        {
            // 预警/摄像头开关或勾选的设备变了 → 立刻重算条目（集合内容变化不会走上面那支）
            if (args.PropertyName is nameof(PluginSettings.ShowCameraReminder))
            {
                // 大屏正开着时改开关：立即开始/停止监视（没开大屏则等 Show() 时再起）
                // 最小化暂停期间不因为改设置把监视重新拉起来（点回时 Resume 会统一恢复）
                if (_settings.ShowCameraReminder && IsWindowVisible && !_pausedForMinimize)
                    _cameraService.StartMonitoring();
                else if (!_settings.ShowCameraReminder) _cameraService.StopMonitoring();
            }
            UpdateAlertItems();
        }
        else if (args.PropertyName is nameof(PluginSettings.ShowBellTime))
        {
            // 「显示精确打铃时间」子项：即时把末尾那段加减回去/去掉
            UpdateCourseInfo(NowVirtual);
        }
        else if (args.PropertyName is nameof(PluginSettings.BackgroundEnabled)
                 or nameof(PluginSettings.BackgroundThemeMode))
        {
            // 背景开关一拨，说了算的主题就从「外观那项」换成「背景那项」（或反过来）
            Dispatcher.UIThread.Post(ApplyThemePalette);
        }
        else if (args.PropertyName is nameof(PluginSettings.BackgroundImageFile)
                 or nameof(PluginSettings.BackgroundDim))
        {
            // 只有「自动」档要重判：它看的就是背景图明暗，换了图 / 调了遮罩都可能翻主题。
            // 固定档下拖明暗滑块与主题无关（遮罩本身由背景层自己画），别白刷一遍画刷
            if (_settings.BackgroundEnabled && _settings.BackgroundThemeMode == (int)BackgroundThemeMode.Auto)
                Dispatcher.UIThread.Post(ApplyThemePalette);
        }
        else if (args.PropertyName is nameof(PluginSettings.ThemeMode))
        {
            // 设置页里切了主题（颜色已被设置页改写）→ 大屏时钟正开着也立刻换配色
            Dispatcher.UIThread.Post(() =>
            {
                ApplyThemePalette();
                RefreshAppearanceBindings();
            });
        }
    }

    /// <summary>
    /// 分贝属性变更：仅转发显示属性给全屏界面绑定。计数由持续事件驱动（NoiseEventRaised）。
    /// </summary>
    private void OnDecibelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DecibelMeterService.IsMonitoring) && _decibelService.IsMonitoring)
            Calibration.SourceChanged();
        switch (args.PropertyName)
        {
            case nameof(DecibelMeterService.NoiseLevelProgress):
                // 采样得到新的目标进度 → 交给动画平滑逼近（文字/高亮由动画帧在跨档位时刷新）
                _targetProgress = _decibelService.NoiseLevelProgress;
                StartProgressAnimation();
                break;
            case nameof(DecibelMeterService.FallbackInput):
            case nameof(DecibelMeterService.IsMonitoring):
            case nameof(DecibelMeterService.NoiseLevelText):
                // 监测开关 / 错误提示文字变化 → 直接刷新右侧文字（如「未检测到麦克风」「等待检测…」）
                OnPropertyChanged(nameof(NoiseLevelText));
                OnPropertyChanged(nameof(NoiseLevelFillBrush));
                OnPropertyChanged(nameof(NoiseLevelTextBrush));
                break;
            case nameof(DecibelMeterService.CurrentSegmentLevel):
                UpdateRecording();
                break;
        }
    }


    /// <summary>
    /// 持续事件（一般/吵闹）→ 计数。事件在音频线程引发，这里调度到 UI 线程。
    /// 事件等级由探测器按最近时间窗锁定判定，计数层只应用课间/保护规则，无冷却。
    /// </summary>
    private void OnNoiseEventRaised(object? sender, NoiseEventRaisedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (e.Period != _decibelService.Period || !IsWindowVisible || _pausedForMinimize) return;
            var decision = _counter.OnEvent(e.Level, IsInProtection());
            if (decision == CountDecision.None) return;

            UpdateNoisyDisplay();

            // 会话累计与飞书推送都只跟真正记账的事件走：课间、上课初期保护期内不推
            if (decision == CountDecision.CountNoisy) _sessionNoisy++;
            else if (decision == CountDecision.CountNormal) _sessionNormal++;

            ActiveLesson(NowVirtual)?.Count(e.Level);
            TrySendNoiseNotification(e.Level, e.PeakRms);
            Emit(e.Level == NoiseLevel.Noisy ? ClockSignal.Noisy : ClockSignal.Normal);
        });
    }

    /// <summary>按开关与同级冷却策略推送噪音提醒（一般 / 吵闹）。</summary>
    private int _notifySession;
    private readonly HashSet<NoiseLevel> _sendingLevels = new();
    private readonly Dictionary<NoiseLevel, DateTime> _retryAfter = new();
    private async void TrySendNoiseNotification(NoiseLevel level, double peakRms)
    {
        if (!_feishuSessionActive) return;
        if (!_settings.EnableFeishuNotify || !_settings.FeishuNotifyNoise) return;
        if (level == NoiseLevel.Normal && !_settings.FeishuNotifyNormal) return;
        if (level != NoiseLevel.Noisy && level != NoiseLevel.Normal) return;

        var now = DateTime.Now;
        var cooldown = TimeSpan.FromSeconds(Math.Max(0, _settings.FeishuCooldownSeconds));
        var last = level == NoiseLevel.Noisy ? _lastNoiseNotifyNoisy : _lastNoiseNotifyNormal;
        if (cooldown > TimeSpan.Zero && now - last < cooldown) return;

        if (_retryAfter.GetValueOrDefault(level) > now || !_sendingLevels.Add(level)) return;
        var session = _notifySession;
        var ok = false;
        try
        {
            var response = await _feishu.SendNoiseAsync(level, peakRms, CurrentCourseNameSafe(),
                _counter.NormalCount, _counter.NoisyCount);
            ok = response.Ok;
        }
        catch (Exception ex) { BackgroundDiagnostics.Write("noise-send-error", ex.GetType().Name); }
        finally
        {
            if (session == _notifySession)
            {
                _sendingLevels.Remove(level);
                if (!ok)
                {
                    _retryAfter[level] = DateTime.Now.AddSeconds(3);
                    BackgroundDiagnostics.Write("noise-send-failed", level.ToString());
                }
                else if (level == NoiseLevel.Noisy) _lastNoiseNotifyNoisy = DateTime.Now;
                else _lastNoiseNotifyNormal = DateTime.Now;
            }
        }
    }

    /// <summary>等待发送任务并吞掉异常：推送失败绝不能打断大屏时钟主流程。</summary>
    private static async Task SendQuietlyAsync(Task<(bool Ok, string Message)> send)
    {
        try { await send.ConfigureAwait(false); }
        catch { }
    }

    /// <summary>当前课程名：优先用已定位的课程名，否则直接向 ILessonsService 取。</summary>
    private string CurrentCourseNameSafe()
    {
        if (!string.IsNullOrEmpty(_currentClassName)) return _currentClassName;
        try { return _serviceProvider.GetRequiredService<ILessonsService>().CurrentSubject?.Name ?? ""; }
        catch { return ""; }
    }

    /// <summary>开始一次大屏时钟会话：重置汇总并发送「进入」通知。</summary>
    private void BeginFeishuSession()
    {
        _notifySession++;
        _sendingLevels.Clear();
        _retryAfter.Clear();
        _feishuSessionActive = true;
        _feishuSessionStart = DateTime.Now;
        _sessionNormal = 0;
        _sessionNoisy = 0;
        _lastNoiseNotifyNormal = DateTime.MinValue;
        _lastNoiseNotifyNoisy = DateTime.MinValue;

        if (_settings.EnableFeishuNotify && _settings.FeishuNotifyEnterExit)
        {
            var course = CurrentCourseNameSafe();
            _ = SendQuietlyAsync(_feishu.SendEnterAsync(course));
        }
    }

    /// <summary>结束会话：发送「退出」通知（附本节汇总）。幂等，重复调用只发一次。</summary>
    private void EndFeishuSession()
    {
        if (!_feishuSessionActive) return;
        _feishuSessionActive = false;

        if (_settings.EnableFeishuNotify && _settings.FeishuNotifyEnterExit)
        {
            var duration = DateTime.Now - _feishuSessionStart;
            var course = CurrentCourseNameSafe();
            var normal = _sessionNormal;
            var noisy = _sessionNoisy;
            _ = SendQuietlyAsync(_feishu.SendExitAsync(course, duration, normal, noisy));
        }
    }

    public double ClockOpacity => _settings.ClockBrightness / 100d;

    private bool IsInProtection(DateTime? now = null)
        => !_settings.RecordingEnabled || _settings.SkipFirst3Min
           && ((now ?? NowVirtual) - _classStartTime).TotalSeconds < _settings.SkipFirstMinutes * 60;

    public string CurrentTime
    {
        get => _currentTime;
        set { _currentTime = value; OnPropertyChanged(); }
    }

    // ===== 翻页时钟：把 HH:mm:ss 拆成六位数字，每位一张卡片 =====

    /// <summary>是否使用翻页时钟（设置项）。false 时回到单行纯文字时钟。</summary>
    public bool UseFlipClock
    {
        get => _useFlipClock;
        private set
        {
            if (_useFlipClock == value) return;
            _useFlipClock = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(UseClassicClock));
        }
    }

    /// <summary>是否使用经典单行文字时钟（翻页时钟的反面，供 XAML 切换两套布局）。</summary>
    public bool UseClassicClock => !_useFlipClock;

    public string FlipH1 { get => _flipH1; private set => SetFlipDigit(ref _flipH1, value, nameof(FlipH1)); }
    public string FlipH2 { get => _flipH2; private set => SetFlipDigit(ref _flipH2, value, nameof(FlipH2)); }
    public string FlipM1 { get => _flipM1; private set => SetFlipDigit(ref _flipM1, value, nameof(FlipM1)); }
    public string FlipM2 { get => _flipM2; private set => SetFlipDigit(ref _flipM2, value, nameof(FlipM2)); }
    public string FlipS1 { get => _flipS1; private set => SetFlipDigit(ref _flipS1, value, nameof(FlipS1)); }
    public string FlipS2 { get => _flipS2; private set => SetFlipDigit(ref _flipS2, value, nameof(FlipS2)); }

    private void SetFlipDigit(ref string field, string value, string propertyName)
    {
        if (field == value) return;
        field = value;
        OnPropertyChanged(propertyName);
    }

    /// <summary>翻页卡片底色：深色主题在黑底上叠一层微亮白、浅色主题叠一层微亮黑，保证卡片轮廓能从背景里分出来。</summary>
    public IBrush FlipCardBackground =>
        OverlayBrush(Chrome.IsLight ? FlipFlapCoverage.CardAlphaLight : FlipFlapCoverage.CardAlphaDark);

    /// <summary>翻页卡片描边：比底色更实一档的同色系叠加色，1.5px 边在深/浅背景上都看得清。</summary>
    public IBrush FlipCardBorder => OverlayBrush(Chrome.IsLight ? (byte)0x47 : (byte)0x61);

    /// <summary>翻页卡片中缝：比描边更淡，只作上下两半的分界。</summary>
    public IBrush FlipDividerBrush => OverlayBrush(Chrome.IsLight ? (byte)0x26 : (byte)0x38);

    /// <summary>后层牌板底色：常驻当前数字，比外层卡片再抬一档，翻牌移开后露出这一块。</summary>
    public IBrush FlipPlateBackground =>
        OverlayBrush(Chrome.IsLight ? FlipFlapCoverage.PlateAlphaLight : FlipFlapCoverage.PlateAlphaDark);

    /// <summary>上层翻动牌底色：静止时与后牌同色，翻页过程中靠压扁和投影表现翻动层次。</summary>
    public IBrush FlipFlapBackground => FlipPlateBackground;

    /// <summary>
    /// 翻动牌展开时的覆盖底色：牌面本身是半透明叠加色，直接盖会把后层旧数字透出来（叠影），
    /// 所以翻动期间换成按底色合成的实色。静止时仍用 <see cref="FlipFlapBackground"/>，外观不变。
    /// </summary>
    public IBrush FlipFlapCover
    {
        get
        {
            _flipFlapCover ??= BuildFlipFlapCover();
            return _flipFlapCover;
        }
    }

    /// <summary>
    /// 翻牌是否先让旧数字淡出、再让新数字翻入。
    /// 开着自定义背景 / 玻璃时牌面是半透明的，扮不出"盖住"的效果，糊一块实色又会和背景打架，
    /// 所以改成旧数字先退场；纯色底（黑 / 白）仍用不透明覆盖，翻页时旧数字还在牌下。
    /// </summary>
    public bool FlipFadeBeforeFlip => _settings.BackgroundEnabled;

    // ===== 实体翻牌质感：顶部高光、下半暗角、中缝深槽、翻动牌下缘亮线 =====

    /// <summary>
    /// 牌面光泽：一道盖住整张牌板的渐变——顶部一条高光（塑料牌受光），
    /// 中间完全透明（数字最清楚），底部压一层很淡的暗角（下半牌受光少一点）。
    /// 深浅主题各一版，浅色牌上高光更透、暗角更轻，深色牌反过来。
    /// </summary>
    public IBrush FlipSurfaceSheen => Chrome.IsLight ? FlipSheenLight : FlipSheenDark;

    /// <summary>中缝深槽：实体翻页钟上下两半之间那条缝，比描边更实、永远比牌面暗。</summary>
    public IBrush FlipSeamBrush => BlackOverlay(Chrome.IsLight ? (byte)0x40 : (byte)0x80);

    /// <summary>缝上沿的暗边：让缝隙看着有深度，不是画上去的一条线。</summary>
    public IBrush FlipSeamTopBrush => BlackOverlay(Chrome.IsLight ? (byte)0x22 : (byte)0x50);

    /// <summary>缝下沿的亮边：实体钟下半牌的上棱会反光，这一道白线是「分体」的关键。</summary>
    public IBrush FlipSeamBottomBrush => WhiteOverlay(Chrome.IsLight ? (byte)0xA6 : (byte)0x38);

    /// <summary>翻动牌的下缘亮线：牌往下落时，前沿一条细亮边，翻动的方向才看得出来。</summary>
    public IBrush FlipFlapEdgeBrush => WhiteOverlay(Chrome.IsLight ? (byte)0xA6 : (byte)0x44);

    private static readonly IBrush FlipSheenLight = BuildSheen(true);
    private static readonly IBrush FlipSheenDark = BuildSheen(false);

    /// <summary>按明暗各生成一份牌面渐变（只建一次，六位数字共用）。</summary>
    private static IBrush BuildSheen(bool light)
    {
        static GradientStop Stop(double offset, string argb) =>
            new(Color.Parse(argb), offset);

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops =
            {
                light
                    ? Stop(0, "#3AFFFFFF")
                    : Stop(0, "#22FFFFFF"),
                light
                    ? Stop(0.16, "#0AFFFFFF")
                    : Stop(0.16, "#00FFFFFF"),
                Stop(0.80, "#00000000"),
                light
                    ? Stop(1, "#14000000")
                    : Stop(1, "#38000000"),
            }
        };
    }

    private static IBrush BlackOverlay(byte alpha) =>
        new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));

    private static IBrush WhiteOverlay(byte alpha) =>
        new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255));

    /// <summary>按当前主题明暗取叠加色：深底叠白、浅底叠黑，再套一层透明度。</summary>
    private IBrush OverlayBrush(byte alpha)
    {
        var baseColor = Chrome.IsLight ? Color.Parse("#000000") : Color.Parse("#FFFFFF");
        return new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
    }

    /// <summary>
    /// 生成翻动牌的覆盖色：按「牌面 → 卡片 → 底色」合成实色，翻页时不透出后层旧数字。
    /// 有自定义背景图时底色是图片、算不出来，交给 <see cref="FlipFlapCoverage"/> 用近不透明色兜底。
    /// </summary>
    private IBrush BuildFlipFlapCover()
    {
        var background = Color.TryParse(BackgroundColor, out var parsed)
            ? parsed
            : Chrome.IsLight ? Colors.White : Colors.Black;
        return new SolidColorBrush(FlipFlapCoverage.Build(Chrome.IsLight, background, _settings.BackgroundEnabled));
    }

    private IBrush? _flipFlapCover;

    public string CurrentDate
    {
        get => _currentDate;
        set { _currentDate = value; OnPropertyChanged(); }
    }

    private string _lunarDateText = "";

    /// <summary>农历日期文本（如「农历冬月初四」），按设置里的显示模式显隐。</summary>
    public string LunarDateText
    {
        get => _lunarDateText;
        private set
        {
            if (_lunarDateText == value) return;
            _lunarDateText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>日期显示模式：0 仅公历、1 仅农历、2 两者（上公历下农历）。</summary>
    public int DateDisplayModeIndex
    {
        get => _settings.DateDisplayMode;
        set
        {
            if (_settings.DateDisplayMode == value) return;
            _settings.DateDisplayMode = value;
            OnPropertyChanged(nameof(DateDisplayModeIndex));
            OnPropertyChanged(nameof(ShowGregorianDate));
            OnPropertyChanged(nameof(ShowLunarDate));
        }
    }

    public bool ShowGregorianDate => _settings.DateDisplayMode != 1;
    public bool ShowLunarDate => _settings.DateDisplayMode >= 1;

    public string CurrentCourseName
    {
        get => _currentCourseName;
        set { _currentCourseName = value; OnPropertyChanged(); }
    }

    private bool _openedForTargetCourse;

    public bool IsWindowVisible
    {
        get => _isWindowVisible;
        private set
        {
            if (_isWindowVisible == value) return;
            _isWindowVisible = value;
            if (!value) FinishLesson(partial: true);
            Emit(value ? ClockSignal.Opened : ClockSignal.Closed);
            if (!value) _openedForTargetCourse = false;
            OnPropertyChanged();
        }
    }

    // 这 6 个颜色就是设置里那套值：主题档只决定「切主题时把哪一套默认色写进来」，不在这里改算。
    public string BackgroundColor => _settings.BackgroundColor;
    public string FontColor => _settings.FontColor;
    public string ProgressColor => _settings.ProgressColor;
    public string CourseInfoColor => _settings.CourseInfoColor;
    // 旧版的默认标题自带透明度。仅替换这两种旧默认值，不改写手选颜色。
    public string NoiseTitleColor
    {
        get
        {
            var title = _settings.NoiseTitleColor;
            if (string.Equals(title, "#BBFFFFFF", StringComparison.OrdinalIgnoreCase)) return "#FFFFFF";
            return title == "#99000000" ? "#000000" : title;
        }
    }

    // 阴影只跟随小块文字，避免把频繁重绘的音量进度条或整块大屏放入滤镜图层。
    private static readonly IEffect LightHalo = new ImmutableDropShadowEffect(0, 1, 4, Colors.White, .35);
    private static readonly IEffect DarkHalo = new ImmutableDropShadowEffect(0, 1, 4, Colors.Black, .35);
    public IEffect? TextHalo => !_settings.BackgroundEnabled ? null : Chrome.IsLight ? LightHalo : DarkHalo;

    /// <summary>降水提醒色：不再可调，按当前天气码的强度取固定蓝（雪取蓝白）。</summary>
    public string RainColor => WeatherPalette.RainReminderColor(_weatherCode, Chrome.IsLight);

    /// <summary>
    /// 当前主题的界面「底色 / 文字」画刷（背景白/黑时整批翻转）。
    /// 界面绑 Chrome.Xxx，换主题只需通知这一个属性。
    /// </summary>
    public ClockBrushes Chrome { get; private set; } = ClockBrushes.From(ClockTheme.Dark);

    /// <summary>
    /// 时钟数字字体：跟随 CI 主界面字体（CI 里选什么字体，大屏时钟就用什么），
    /// 换掉原来的 Consolas（数字 0 中间带斜杠）。
    /// </summary>
    public FontFamily ClockFontFamily { get; private set; } = FontFamily.Parse(DefaultClockFont);

    /// <summary>数字用表格宽度（tnum）：秒数跳动时整行不左右抖。</summary>
    public FontFeatureCollection ClockFontFeatures { get; } =
        new FontFeatureCollection { FontFeature.Parse("tnum") };

    /// <summary>
    /// 翻页数字专用：内嵌的七段数码管字体（DSEG7 Classic，OFL 1.1）。
    /// 经典单行时钟仍跟随 CI 主界面字体，不受这里影响。
    /// </summary>
    public FontFamily FlipFontFamily { get; } = FontFamily.Parse(
        "avares://EveningSelfStudyClock/Assets/Fonts/DSEG7Classic-Bold.ttf#DSEG7 Classic");

    /// <summary>读不到 CI 字体设置时的回退（原来的窗口字体）。</summary>
    private const string DefaultClockFont = CiMainFont.Fallback;

    /// <summary>进度条「已进行」部分颜色（深色，不透明）。</summary>
    public IBrush ProgressFillBrush => new SolidColorBrush(Color.Parse(ProgressColor));

    /// <summary>进度带「未进行」部分颜色（随主题：深色底上的低饱和深蓝 / 浅色底上的浅灰蓝）。</summary>
    public IBrush ProgressTrackBrush => Chrome.VolumeTrack;

    /// <summary>降水提醒色（按降水强度固定，不可调）：降雨提醒块用它。</summary>
    public IBrush RainColorBrush => new SolidColorBrush(Color.Parse(RainColor));

    /// <summary>当前天气是不是降水类（按 CI 天气码判断；雾/霾/沙尘不算）。</summary>
    private bool IsPrecipitationWeather => _weatherCode is { } code && CiWeatherReader.RainCodes.Contains(code);

    /// <summary>天气块的颜色：当前在下雨/下雪时用降水色（蓝），否则用主题正文色。</summary>
    public IBrush WeatherBrush => IsPrecipitationWeather ? RainColorBrush : Chrome.TextPrimary;

    /// <summary>
    /// 触发所有外观属性变更通知，让窗口绑定重新求值。
    /// 窗口从 Hide 退出后复用时，这些表达式体 getter 不会自动刷新，需主动通知。
    /// </summary>
    private void RefreshAppearanceBindings()
    {
        OnPropertyChanged(nameof(BackgroundColor));
        OnPropertyChanged(nameof(FontColor));
        OnPropertyChanged(nameof(ProgressColor));
        OnPropertyChanged(nameof(ProgressFillBrush));
        OnPropertyChanged(nameof(ProgressTrackBrush));
        OnPropertyChanged(nameof(CourseInfoColor));
        OnPropertyChanged(nameof(NoiseTitleColor));
        OnPropertyChanged(nameof(RainColor));
        OnPropertyChanged(nameof(RainColorBrush));
        OnPropertyChanged(nameof(WeatherBrush));
        OnPropertyChanged(nameof(ClockFontSize));
        OnPropertyChanged(nameof(CourseInfoFontSize));
        OnPropertyChanged(nameof(CountFontSize));
        OnPropertyChanged(nameof(WindowTitle));
    }

    /// <summary>CI 当前是不是深色主题。取 Application 的生效变体 —— CI 的主题设置改的就是它。</summary>
    private static bool CiIsDark => Application.Current?.ActualThemeVariant != ThemeVariant.Light;

    /// <summary>按设置里的主题档位 + CI 当前亮暗刷新界面画刷与语义色（不改动颜色设置）。</summary>
    private void RefreshChrome()
    {
        Chrome = ClockBrushes.From(ClockThemeApplier.ResolvePalette(_settings, CiIsDark));
        OnPropertyChanged(nameof(Chrome));
        OnPropertyChanged(nameof(TextHalo));
        OnPropertyChanged(nameof(NoiseLevelTrackBrush));
        OnPropertyChanged(nameof(ProgressTrackBrush));
        OnPropertyChanged(nameof(WeatherBrush));   // 非降水天气的天气块用主题正文色，换主题要跟着变
        OnPropertyChanged(nameof(ReminderTextBrush));   // 文本组件没自定义颜色时也跟着主题正文色
        OnPropertyChanged(nameof(FlipCardBackground));
        OnPropertyChanged(nameof(FlipCardBorder));
        OnPropertyChanged(nameof(FlipDividerBrush));
        OnPropertyChanged(nameof(FlipPlateBackground));
        OnPropertyChanged(nameof(FlipFlapBackground));
        _flipFlapCover = BuildFlipFlapCover();
        OnPropertyChanged(nameof(FlipFlapCover));
        OnPropertyChanged(nameof(FlipFadeBeforeFlip));
        OnPropertyChanged(nameof(FlipSurfaceSheen));
        OnPropertyChanged(nameof(FlipSeamBrush));
        OnPropertyChanged(nameof(FlipSeamTopBrush));
        OnPropertyChanged(nameof(FlipSeamBottomBrush));
        OnPropertyChanged(nameof(FlipFlapEdgeBrush));
        RefreshSemanticColors();
    }

    /// <summary>
    /// 语义色（五档文字、预警等级、吵闹计数）随底色深浅换一版：
    /// 浅底上黄绿/黄的原始档位色和预警黄几乎看不见，改用同色相的压暗版。
    /// </summary>
    private void RefreshSemanticColors()
    {
        ApplySlotTheme();

        // 预警列表：就地改色，不重建列表（重建会把正在悬停的那条弹幕重置重播）
        var light = Chrome.IsLight;
        foreach (var a in AlertItems)
            a.Foreground = AlertBrush(a.Level, light);
        UpdateAlertItems();

        // 地震提醒（等级色也分明暗两版）
        NotifyEarthquakeChanged();

        // 计数片段：签名只记 黄/红/其它，换主题后签名不变会被判成「没变化」而不刷新，
        // 故清掉签名强制重建一次（下面会各自填回新颜色）
        _noisyDisplaySignature = null;
        UpdateNoisyDisplay();
        RefreshRecordingColor();

        // 预览里的示意计数直接绑这两个（不经过片段列表），换主题得单独通知
        OnPropertyChanged(nameof(CountNormalForeground));
        OnPropertyChanged(nameof(CountNoisyForeground));
    }

    /// <summary>主题变化时同步更新五档文字和当前进度，不必等到音量跨档。</summary>
    private void ApplySlotTheme()
    {
        var light = Chrome.IsLight;
        var brushes = light ? SlotTextBrushesLight : SlotTextBrushesDark;
        var reached = light ? SlotReachedBrushesLight : SlotReachedBrushesDark;
        for (var i = 0; i < _noiseLevelSlots.Count; i++)
            _noiseLevelSlots[i].SetStyle(brushes[i], reached[i]);
        OnPropertyChanged(nameof(NoiseLevelFillBrush));
        OnPropertyChanged(nameof(NoiseLevelTextBrush));
    }

    private static bool IsCountNormal(IBrush b) => ReferenceEquals(b, CountNormalBrush) || ReferenceEquals(b, CountNormalLightBrush);
    private static bool IsCountNoisy(IBrush b) => ReferenceEquals(b, CountNoisyBrush) || ReferenceEquals(b, CountNoisyLightBrush);

    /// <summary>
    /// 应用主题：生效主题变了就把 5 个颜色写成该主题的默认值（见 <see cref="ClockThemeApplier"/>），
    /// 再刷新画刷。进入大屏时钟时、以及跟随档下 CI 主题变化时调用。
    /// </summary>
    private void ApplyThemePalette()
    {
        var colorsChanged = ClockThemeApplier.Apply(_settings, CiIsDark);
        RefreshChrome();
        if (colorsChanged) RefreshAppearanceBindings();
    }

    /// <summary>刷新时钟字体：重新读 CI 设置里的主界面字体（用户可能在 CI 里改过）。</summary>
    private void RefreshClockFont()
    {
        ClockFontFamily = ResolveClockFont(CiMainFont.ReadFontString(CiDataDir));
        OnPropertyChanged(nameof(ClockFontFamily));
    }

    // 小时、分秒和日期必须能从同一字体取得所有数字和冒号。仅在读设置时检查，不在走秒时测字。
    internal static FontFamily ResolveClockFont(string? configured)
    {
        if (configured != null)
        {
            try
            {
                var family = FontFamily.Parse(configured);
                if (SupportsClock(family, FontWeight.Bold) && SupportsClock(family, FontWeight.Normal))
                    return family;
            }
            catch (Exception) { /* CI 配置的字体资源可能已被移除。 */ }
        }
        return FontFamily.Parse(DefaultClockFont);
    }

    private static bool SupportsClock(FontFamily family, FontWeight weight)
    {
        var face = new Typeface(family, FontStyle.Normal, weight).GlyphTypeface;
        foreach (var character in "0123456789:")
            if (!face.TryGetGlyph(character, out var glyph) || glyph == 0) return false;
        return true;
    }

    /// <summary>音量条当前显示的进度（0-100）：由动画向采样得到的目标进度平滑逼近，绑到进度条 Value。</summary>
    public double AnimatedProgress
    {
        get => _animatedProgress;
        private set { _animatedProgress = value; OnPropertyChanged(); }
    }
    private double _animatedProgress;
    private double _targetProgress;
    private DispatcherTimer? _progressAnimTimer;

    /// <summary>统一档位索引（0-4）：轨道位置、五档高亮、右侧状态文字全部由 AnimatedProgress 反推，条和字永远同源。</summary>
    private int CurrentSlot => LevelSlotCalculator.SlotFromProgress(AnimatedProgress);

    /// <summary>右侧状态文字：正常监测时按当前档位查表（与条同源）；无麦克风/出错时显示 Service 的提示文字。</summary>
    public string NoiseLevelText => !_decibelService.IsMonitoring ? _decibelService.NoiseLevelText
        : string.IsNullOrEmpty(_decibelService.FallbackInput) ? SlotNames[CurrentSlot]
        : $"备用麦克风：{_decibelService.FallbackInput} · {SlotNames[CurrentSlot]}";

    /// <summary>右侧状态文字的颜色：按当前档位取「已达到」色（随主题换），与下方五档文字同源。</summary>
    public IBrush NoiseLevelTextBrush => (Chrome.IsLight ? SlotReachedBrushesLight : SlotReachedBrushesDark)[CurrentSlot];

    /// <summary>音量条五档文字集合（安静/良好/一般/吵闹/嘈杂）。</summary>
    public ObservableCollection<NoiseLevelSlotItem> NoiseLevelSlots => _noiseLevelSlots;

    /// <summary>音量条轨道填充色：随当前档位可变（绿→黄→红），取缓存的画刷实例。</summary>
    public IBrush NoiseLevelFillBrush => NoiseLevelTextBrush;

    // 音量条使用实色轨道，避免透出的壁纸和进度同色。底部课程进度带仍使用原来的颜色。
    private static readonly IBrush MeterTrackDark = new SolidColorBrush(Color.Parse("#354D64"));
    private static readonly IBrush MeterTrackLight = new SolidColorBrush(Color.Parse("#B5C5D6"));
    public IBrush NoiseLevelTrackBrush => Chrome.IsLight ? MeterTrackLight : MeterTrackDark;

    /// <summary>档位变化时：刷新当前档位文字高亮 + 轨道填充色 + 右侧状态文字（全部同一档位源）。</summary>
    private void UpdateNoiseLevelSlots()
    {
        var slot = CurrentSlot;
        for (var i = 0; i < _noiseLevelSlots.Count; i++)
            _noiseLevelSlots[i].IsCurrent = i == slot;
        OnPropertyChanged(nameof(NoiseLevelText));
        OnPropertyChanged(nameof(NoiseLevelFillBrush));
        OnPropertyChanged(nameof(NoiseLevelTextBrush));
    }

    /// <summary>收到新的采样目标进度：启动（或保持）动画，让条平滑逼近目标。</summary>
    private void StartProgressAnimation()
    {
        if (_progressAnimTimer == null)
        {
            _progressAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _progressAnimTimer.Tick += OnProgressAnimTick;
        }
        if (!_progressAnimTimer.IsEnabled)
            _progressAnimTimer.Start();
    }

    /// <summary>
    /// 动画帧：把 AnimatedProgress 向目标指数逼近（无过冲），条在两个采样点之间平滑滑动；
    /// 只在跨过档位边界时刷新文字/高亮/填充色，其余帧只动进度条。
    /// </summary>
    private void OnProgressAnimTick(object? sender, EventArgs e)
    {
        var prevSlot = CurrentSlot;
        var delta = _targetProgress - AnimatedProgress;
        if (Math.Abs(delta) < 0.2)
        {
            AnimatedProgress = _targetProgress;
            _progressAnimTimer!.Stop();
        }
        else
        {
            AnimatedProgress += delta * 0.5;   // 指数平滑，视觉上匀速滑动
        }
        if (CurrentSlot != prevSlot)
            UpdateNoiseLevelSlots();
    }

    /// <summary>
    /// 计数区域的分段显示：课程名/一般（黄）/吵闹（红）/保护提示。
    /// </summary>
    public ObservableCollection<NoisyDisplaySegment> NoisyDisplaySegments { get; } = new();

    /// <summary>
    /// 底部记录规则是否显示（鼠标悬停计数区域时）。
    /// </summary>
    public bool ShowCountRules
    {
        get => _showCountRules;
        set { _showCountRules = value; OnPropertyChanged(); }
    }

    // ===== 「正在记录」提示（段起算后实时显示，一般黄 / 吵闹红） =====

    private bool _isRecordingVisible;
    private string _recordingText = "";
    private bool _showingProtection;
    private IBrush _recordingForeground = CountNormalBrush;

    /// <summary>当前主题下的「正在记录」提示色（换主题时由 <see cref="RefreshSemanticColors"/> 重算）。</summary>
    private void RefreshRecordingColor()
    {
        if (!IsRecordingVisible) return;
        RecordingForeground = _showingProtection ? Chrome.TextPrimary
            : _decibelService.CurrentSegmentLevel == NoiseLevel.Noisy ? CountNoisy : CountNormal;
    }

    /// <summary>上课期间是否显示保护倒计时或正在记录。</summary>
    public bool IsRecordingVisible
    {
        get => _isRecordingVisible;
        set
        {
            if (_isRecordingVisible == value) return;
            _isRecordingVisible = value;
            OnPropertyChanged();
            NotifyRecordingPlacement();
            // 它一亮，「暂未记录到吵闹」就得让位（见 AddIdleSegment），左边计数片段要跟着重算
            UpdateNoisyDisplay();
        }
    }

    /// <summary>
    /// 「正在记录」提示的位置：平时在音量条标题行的正中间（左边「教室音量」、右边当前档位，
    /// 中间正好空着）；音量条被关掉时回退到左下角计数行。两处共用一个 <see cref="RecordingText"/>，
    /// 可见性互补 —— Avalonia 的绑定做不了 AND 与取反，所以在 VM 里算好。
    ///
    /// 为什么占「标题行」而不是另起一行：它一出现/消失，那一整行（连玻璃）的尺寸都会变，
    /// 得重烘一块玻璃，看着就是「没有过渡、直接闪一下」。塞进本来就空着的中间，
    /// 出现/消失一个像素都不挪，一次都不用重烘。
    ///
    /// 为什么不留在计数行：它原本和计数片段共处一个「只缩不放大」的 Viewbox，
    /// 计数一变长就把整行连它一起缩小（字号忽大忽小）。挪出来以后两边互不相干。
    /// </summary>
    public bool RecordingInMeterTitle => IsRecordingVisible && ShowDecibelMeter;

    /// <summary>见 <see cref="RecordingInMeterTitle"/>：音量条关掉时「正在记录」回到计数行。</summary>
    public bool RecordingInCounter => IsRecordingVisible && !ShowDecibelMeter;

    private void NotifyRecordingPlacement()
    {
        OnPropertyChanged(nameof(RecordingInMeterTitle));
        OnPropertyChanged(nameof(RecordingInCounter));
    }

    /// <summary>上课保护倒计时或当前记录状态。</summary>
    public string RecordingText
    {
        get => _recordingText;
        set { if (_recordingText != value) { _recordingText = value; OnPropertyChanged(); } }
    }

    /// <summary>提示颜色：一般=黄，吵闹=红。</summary>
    public IBrush RecordingForeground
    {
        get => _recordingForeground;
        set { if (!ReferenceEquals(_recordingForeground, value)) { _recordingForeground = value; OnPropertyChanged(); } }
    }

    /// <summary>保护倒计时和正在记录共用同一个显示位置。</summary>
    private void UpdateRecording()
    {
        var showCounter = CanShowCounter;
        var remaining = showCounter && _settings.SkipFirst3Min
            ? _settings.SkipFirstMinutes * 60 - (NowVirtual - _classStartTime).TotalSeconds
            : 0;
        _showingProtection = remaining > 0;
        if (_showingProtection)
        {
            var seconds = (int)Math.Ceiling(Math.Min(remaining, _settings.SkipFirstMinutes * 60));
            RecordingText = $"保护中 {seconds / 60:00}:{seconds % 60:00}";
            RecordingForeground = Chrome.TextPrimary;
        }
        else if (showCounter && _decibelService.CurrentSegmentLevel is { } level)
        {
            var noisy = level == NoiseLevel.Noisy;
            RecordingText = noisy ? "正在记录：吵闹" : "正在记录：一般";
            RecordingForeground = noisy ? CountNoisy : CountNormal;
        }
        IsRecordingVisible = _showingProtection || showCounter && _decibelService.CurrentSegmentLevel.HasValue;
    }

    private bool _showDecibelMeter = true;
    private bool _showCourseInfo = true;
    private int _clockFontSize = 180;
    private int _courseInfoFontSize = 28;
    private int _countFontSize = 24;

    public bool ShowDecibelMeter
    {
        get => _showDecibelMeter;
        set
        {
            if (_showDecibelMeter == value) return;
            _showDecibelMeter = value;
            OnPropertyChanged();
            // 音量条在不在，决定「正在记录」站哪儿（见 RecordingInMeterTitle/RecordingInCounter）
            NotifyRecordingPlacement();
        }
    }

    public bool ShowCourseInfo
    {
        get => _showCourseInfo;
        set { _showCourseInfo = value; OnPropertyChanged(); }
    }

    public string CourseInfoText
    {
        get => _courseInfoText;
        set { if (_courseInfoText != value) { _courseInfoText = value; OnPropertyChanged(); } }
    }

    private string _courseTimeText = "";
    private string _courseTimeWidthSample = "";

    public string CourseTimeText => _courseTimeText;
    public string CourseTimeWidthSample => _courseTimeWidthSample;
    public bool HasCourseTime => _courseTimeText.Length != 0;

    private void SetCourseTime(string text, string widthSample)
    {
        if (_courseTimeWidthSample != widthSample)
        {
            _courseTimeWidthSample = widthSample;
            OnPropertyChanged(nameof(CourseTimeWidthSample));
        }
        if (_courseTimeText == text) return;
        var wasVisible = HasCourseTime;
        _courseTimeText = text;
        OnPropertyChanged(nameof(CourseTimeText));
        if (wasVisible != HasCourseTime) OnPropertyChanged(nameof(HasCourseTime));
    }

    private double _courseProgress;

    /// <summary>当前时段进行进度（0~100）。上课=本课进度，课间=当前休息进度。</summary>
    public double CourseProgress
    {
        get => _courseProgress;
        set { if (_courseProgress != value) { _courseProgress = value; OnPropertyChanged(); } }
    }

    private bool _showCourseProgress;

    /// <summary>是否显示进度条（当前存在时段槽时显示，放学/无课隐藏）。</summary>
    public bool ShowCourseProgress
    {
        get => _showCourseProgress;
        set { if (_showCourseProgress != value) { _showCourseProgress = value; OnPropertyChanged(); } }
    }

    public int ClockFontSize
    {
        get => _clockFontSize;
        set { _clockFontSize = value; OnPropertyChanged(); }
    }

    /// <summary>底部居中的课程信息字号（设置项，改完进大屏时钟时生效）。</summary>
    public int CourseInfoFontSize
    {
        get => _courseInfoFontSize;
        set { _courseInfoFontSize = value; OnPropertyChanged(); }
    }

    /// <summary>左下角计数与「正在记录」提示的字号（设置项）。</summary>
    public int CountFontSize
    {
        get => _countFontSize;
        set { _countFontSize = value; OnPropertyChanged(); }
    }

    public string WindowTitle => _settings.WindowTitle;

    // ===== 提醒面板（左上角）：天气 / 降雨 / 预警 / 倒计时 / 文本框，跟随 CI 配置 =====

    /// <summary>天气图标字形（无数据时用温度计兜底）。</summary>
    public string WeatherIcon => _reminderData.WeatherIcon ?? IconGlyph.Of(LucideIconKind.Thermometer);

    private string _rainReminderTitle = "";

    /// <summary>未来降雨提醒主标题（如「20小时内当前地区有降雨」）；无雨为空串。副标题「记得带伞哦」界面固定。</summary>
    public string RainReminderTitle
    {
        get => _rainReminderTitle;
        set
        {
            if (_rainReminderTitle == value) return;
            _rainReminderTitle = value;
            OnPropertyChanged(nameof(RainReminderTitle));
            OnPropertyChanged(nameof(ShowRainReminder));
        }
    }

    /// <summary>降雨提醒可见性：跟随独立「多久下雨」开关，且有降雨数据。</summary>
    public bool ShowRainReminder => _settings.ShowReminderPanel && _settings.ShowRainReminder && !string.IsNullOrEmpty(_rainReminderTitle);
    public string WeatherText => _reminderData.WeatherText ?? "";
    public string ReminderText => _reminderData.TextContent ?? "";

    /// <summary>文本组件在大屏上的颜色：CI 里勾了「自定义字体颜色」就照搬，否则跟随主题正文色。</summary>
    public IBrush ReminderTextBrush =>
        _reminderData.TextColor is { } color ? new SolidColorBrush(color) : Chrome.TextBody;

    /// <summary>文本组件在大屏上的字号（跟随 CI 主界面上的设置）。</summary>
    public double ReminderTextFontSize => _reminderData.TextFontSize ?? 16;

    /// <summary>倒计时整行文本（如「高考   还有 30 天」）。</summary>
    public string CountdownText
    {
        get
        {
            var title = _reminderData.CountdownTitle;
            var remaining = _reminderData.CountdownRemaining;
            if (string.IsNullOrEmpty(title)) return remaining ?? "";
            return string.IsNullOrEmpty(remaining) ? title : $"{title}   {remaining}";
        }
    }

    /// <summary>预警列表（按等级着色）。</summary>
    public ObservableCollection<AlertDisplayItem> AlertItems { get; } = new();

    /// <summary>当前展开预警的详情全文（顶部弹幕带显示；点「>」展开时设置，收起或刷新时清空）。</summary>
    private string? _expandedAlertDetail;
    public string? ExpandedAlertDetail
    {
        get => _expandedAlertDetail;
        set
        {
            if (_expandedAlertDetail == value) return;
            _expandedAlertDetail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasExpandedAlert));
        }
    }
    public bool HasExpandedAlert => !string.IsNullOrEmpty(_expandedAlertDetail);

    // 组合可见性：提醒总开关 && 子开关 && 有数据
    public bool ShowWeatherRow => _settings.ShowReminderPanel && _settings.ShowWeatherReminder && _reminderData.HasWeather;
    // 预警开关的过滤在 UpdateAlertItems() 里做（摄像头占用那条不受天气「预警」开关影响）
    public bool ShowAlertsRow => _settings.ShowReminderPanel && _reminderData.HasAlerts;
    public bool ShowCountdownRow => _settings.ShowReminderPanel && _settings.ShowCountdownReminder && _reminderData.HasCountdown;
    public bool ShowTextRow => _settings.ShowReminderPanel && _settings.ShowTextReminder && _reminderData.HasText;

    // 提醒面板项：未并入第一行的 降雨/倒计时/文本 才在面板显示（天气永不在面板，预警始终在面板）
    public bool ShowRainReminderPanel => ShowRainReminder && !ShowRainMergedInFirstRow;
    public bool ShowCountdownPanel => ShowCountdownRow && !ShowCountdownMergedInFirstRow;
    public bool ShowTextPanel => ShowTextRow && !ShowTextMergedInFirstRow;
    public bool ShowReminderPanel => _settings.ShowReminderPanel
        && (ShowAlertsRow || ShowRainReminderPanel || ShowCountdownPanel || ShowTextPanel);

    // ===== 地震提醒（屏幕上方弹出，内容读自「地震预警」插件） =====
    // 每分钟的行程另有其人：数据由 EarthquakeReader 反射取，组装规则在 EarthquakeAlertBuilder（纯函数）。

    /// <summary>当前这场地震的提醒；没有正在预警的地震时为 null。</summary>
    private EarthquakeAlert? _earthquakeAlert;

    /// <summary>这场地震的横波到达时刻。一旦开始显示就守着它倒数到点，中途读不到数据也不收。</summary>
    private DateTime _earthquakeEndTime;

    /// <summary>正在显示的这场地震是谁（对方的事件标识）。用来认出「对方换了一场」。</summary>
    private string? _earthquakeEventKey;

    /// <summary>是否在时钟正上方弹出地震提醒（开关开着且有正在预警的地震）。</summary>
    public bool ShowEarthquakeAlert => _settings.ShowEarthquakeReminder && _earthquakeAlert is not null;

    /// <summary>第一行：横波还有 X 秒到达。</summary>
    public string EarthquakeLine1 => _earthquakeAlert?.Line1 ?? "";

    /// <summary>第二行：震中 + 震级。</summary>
    public string EarthquakeLine2 => _earthquakeAlert?.Line2 ?? "";

    /// <summary>等级色（本地烈度分档，与地震预警插件同一套）：两行文字、描边、底色都用它。</summary>
    public IBrush EarthquakeAlertBrush => QuakeBrush(0xFF);

    /// <summary>提醒块底色：等级色的低透明版（强调用，不盖住文字）。</summary>
    public IBrush EarthquakeAlertBackground => QuakeBrush(Chrome.IsLight ? (byte)0x22 : (byte)0x33);

    /// <summary>提醒块描边：等级色的半透明版。</summary>
    public IBrush EarthquakeAlertBorder => QuakeBrush(Chrome.IsLight ? (byte)0x88 : (byte)0x99);

    /// <summary>第一行（倒计时）字号：随时钟字号缩放，太长时由 Viewbox 再缩。</summary>
    public double EarthquakeLine1FontSize => Math.Clamp(ClockFontSize * 0.18, 26, 96);

    /// <summary>第二行（震中/震级）字号。</summary>
    public double EarthquakeLine2FontSize => Math.Clamp(ClockFontSize * 0.12, 18, 64);

    private IBrush QuakeBrush(byte alpha)
    {
        var hex = SemanticColors.EarthquakeHex(_earthquakeAlert?.Intensity ?? 0, Chrome.IsLight);
        var color = Color.Parse(hex);
        return new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
    }

    /// <summary>
    /// 地震提醒：每秒从「地震预警」插件读一次（横波倒计时每秒都在变）。
    /// 内容没变就不发通知，免得每秒都重排一次布局。
    ///
    /// 一旦开始显示就「粘」住：记下横波到达时刻，之后哪怕某一秒读不到数据（对方正在更新记录、
    /// 或我们这边正好在改设置重排），也照着自己的节拍把倒计时数到点才收——不会中途闪断。
    ///
    /// 但粘住的范围只限「同一场地震」：对方换了另一场（比如测试里从四川换成云南，
    /// 或前一报已经了结）就得当场收起，不能抱着上一场往下数（用户 2026-10-01 反馈）。
    /// 靠对方的事件标识分辨这两件事。
    /// </summary>
    private void UpdateEarthquakeAlert()
    {
        var now = DateTime.Now;

        if (!_settings.ShowEarthquakeReminder)
        {
            ClearEarthquakeAlert();
            return;
        }

        var reading = _earthquakeReader.Read(now);
        if (reading.Alert is { } next)
        {
            _earthquakeEventKey = reading.EventKey ?? _earthquakeEventKey;
            _earthquakeEndTime = now.AddSeconds(next.SecondsLeft);
            if (next == _earthquakeAlert) return;   // 文案没变（同一秒内被调了两次）
            _earthquakeAlert = next;
            NotifyEarthquakeChanged();
            return;
        }

        // 这一拍没有要提醒的地震。没在显示的就算了；正在显示的得先看对方是不是换了一场
        if (_earthquakeAlert is null) return;
        if (reading.EventKey is null && !_earthquakeReader.IsAvailable()) { ClearEarthquakeAlert(); return; }
        if (reading.EventKey is not null && reading.EventKey != _earthquakeEventKey)
        {
            ClearEarthquakeAlert();
            return;
        }

        // 还是同一场、只是这拍没读到：接着数，数到横波到达才收
        var left = (int)Math.Round((_earthquakeEndTime - now).TotalSeconds);
        if (left < 1)
        {
            ClearEarthquakeAlert();
            return;
        }

        if (left == _earthquakeAlert.SecondsLeft) return;
        _earthquakeAlert = _earthquakeAlert.WithSecondsLeft(left);
        NotifyEarthquakeChanged();
    }

    private void ClearEarthquakeAlert()
    {
        _earthquakeEventKey = null;
        if (_earthquakeAlert is null) return;
        _earthquakeAlert = null;
        NotifyEarthquakeChanged();
    }

    // ===== 时钟/音量条滑块的可拖范围（百分比） =====
    // 大屏那边按限位算出「实际能落到哪」后写进来（见 FullScreenClockWindow.ApplyBodyPositions），
    // 设置页的滑块拿它当 Minimum/Maximum。不这么做滑块能一路拖到 0，
    // 而屏幕上早就顶住不动了——「还能继续调小、右边数字却不变」（用户 2026-10-01 反馈）。

    public double ClockPositionMin => _clockPositionMin;
    public double ClockPositionMax => _clockPositionMax;
    public double VolumePositionMin => _volumePositionMin;
    public double VolumePositionMax => _volumePositionMax;

    private double _clockPositionMin;
    private double _clockPositionMax = 100;
    private double _volumePositionMin;
    private double _volumePositionMax = 100;

    /// <summary>大屏那边算完限位后同步滑块范围（全屏时钟没开时是默认的 0~100，等同不限制）。</summary>
    public void SetPositionLimits(double clockMin, double clockMax, double volumeMin, double volumeMax)
    {
        SetLimit(ref _clockPositionMin, clockMin, nameof(ClockPositionMin));
        SetLimit(ref _clockPositionMax, clockMax, nameof(ClockPositionMax));
        SetLimit(ref _volumePositionMin, volumeMin, nameof(VolumePositionMin));
        SetLimit(ref _volumePositionMax, volumeMax, nameof(VolumePositionMax));
    }

    /// <summary>全屏时钟收起时恢复成整段可拖（这时没有任何限位在起作用）。</summary>
    public void ResetPositionLimits() => SetPositionLimits(0, 100, 0, 100);

    private void SetLimit(ref double field, double value, string propertyName)
    {
        if (Math.Abs(field - value) < 0.05) return;   // 布局每轮都算一遍，没变就别惊动绑定
        field = value;
        OnPropertyChanged(propertyName);
    }

    private void NotifyEarthquakeChanged()
    {
        OnPropertyChanged(nameof(ShowEarthquakeAlert));
        OnPropertyChanged(nameof(EarthquakeLine1));
        OnPropertyChanged(nameof(EarthquakeLine2));
        OnPropertyChanged(nameof(EarthquakeAlertBrush));
        OnPropertyChanged(nameof(EarthquakeAlertBackground));
        OnPropertyChanged(nameof(EarthquakeAlertBorder));
        OnPropertyChanged(nameof(EarthquakeLine1FontSize));
        OnPropertyChanged(nameof(EarthquakeLine2FontSize));
    }

    // ===== 提醒自动合并为同行（顶部第一行 = 主位块 + 预警详情弹幕 + 日期） =====
    // 用户定稿规则：
    // - 天气固定第一行，与弹幕同行；
    // - 与天气合并的优先级：降雨提醒 > 倒计时 > 文本，能放进屏幕 1/3 宽才合并，放不下该项留在提醒面板；
    // - 无天气时，第一行主位由倒计时顶替，再无就文本框；
    // - 天气预警始终单开一行/多行（面板）；
    // - 颜文字（副标题）显示在主提醒的正下方。

    private bool _showWeatherInFirstRow;
    private bool _showRainMergedInFirstRow;
    private bool _showCountdownMergedInFirstRow;
    private bool _showTextMergedInFirstRow;

    /// <summary>天气是否显示在第一行（有天气数据时恒为第一行主位）。</summary>
    public bool ShowWeatherInFirstRow
    {
        get => _showWeatherInFirstRow;
        private set
        {
            if (_showWeatherInFirstRow == value) return;
            _showWeatherInFirstRow = value;
            OnPropertyChanged();
        }
    }

    /// <summary>降雨提醒是否并入第一行。</summary>
    public bool ShowRainMergedInFirstRow
    {
        get => _showRainMergedInFirstRow;
        private set
        {
            if (_showRainMergedInFirstRow == value) return;
            _showRainMergedInFirstRow = value;
            OnPropertyChanged();
        }
    }

    /// <summary>倒计时是否并入第一行（无天气时作为第一行主位）。</summary>
    public bool ShowCountdownMergedInFirstRow
    {
        get => _showCountdownMergedInFirstRow;
        private set
        {
            if (_showCountdownMergedInFirstRow == value) return;
            _showCountdownMergedInFirstRow = value;
            OnPropertyChanged();
        }
    }

    /// <summary>文本是否并入第一行（无天气且无倒计时时作为第一行主位）。</summary>
    public bool ShowTextMergedInFirstRow
    {
        get => _showTextMergedInFirstRow;
        private set
        {
            if (_showTextMergedInFirstRow == value) return;
            _showTextMergedInFirstRow = value;
            OnPropertyChanged();
        }
    }

    /// <summary>合并判定阈值：主位块 + 并入项总宽不超过「屏幕宽 × 1/3」才并入（窗口 SizeChanged 设置）。</summary>
    public double MergeThreshold
    {
        get => _mergeThreshold;
        set
        {
            if (Math.Abs(_mergeThreshold - value) < 0.5) return;
            _mergeThreshold = value;
            OnPropertyChanged();
            UpdateReminderMerge();   // 阈值变化会改变是否并入
        }
    }
    private double _mergeThreshold = 640;

    /// <summary>按实际渲染宽度重算第一行合并：天气固定，降雨>倒计时>文本 逐项尝试并入（≤1/3 屏）。</summary>
    private void UpdateReminderMerge()
    {
        bool weather = ShowWeatherRow;
        bool rain = ShowRainReminder;
        bool countdown = ShowCountdownRow;
        bool text = ShowTextRow;

        bool rainMerged = false, countdownMerged = false, textMerged = false;
        const double spacing = 28;   // 与 XAML 里第一行 StackPanel 的 Spacing 保持一致（玻璃底要占位置）
        var threshold = MergeThreshold;

        if (weather)
        {
            var used = IconWidth(20) + 6 + TextWidth(WeatherText, 19);
            // 合并优先级：降雨提醒 > 倒计时 > 文本
            TryMerge(used, rain, rain ? IconWidth(20) + 6 + TextWidth(RainReminderTitle, 19) : 0,
                spacing, threshold, ref used, ref rainMerged);
            TryMerge(used, countdown, countdown ? IconWidth(20) + 6 + TextWidth(CountdownText, 19) : 0,
                spacing, threshold, ref used, ref countdownMerged);
            TryMerge(used, text, text ? TextWidth(ReminderText, ReminderTextFontSize) : 0,
                spacing, threshold, ref used, ref textMerged);
        }
        else if (countdown)
        {
            countdownMerged = true;   // 无天气：第一行主位由倒计时顶替
        }
        else if (text)
        {
            textMerged = true;        // 再无就文本框
        }

        ShowWeatherInFirstRow = weather;
        ShowRainMergedInFirstRow = rainMerged;
        ShowCountdownMergedInFirstRow = countdownMerged;
        ShowTextMergedInFirstRow = textMerged;

        // 面板项（未并入的）与总开关重新求值
        OnPropertyChanged(nameof(ShowRainReminderPanel));
        OnPropertyChanged(nameof(ShowCountdownPanel));
        OnPropertyChanged(nameof(ShowTextPanel));
        OnPropertyChanged(nameof(ShowReminderPanel));
    }

    /// <summary>尝试把某项并入主位块：当前已用宽度 + 间距 + 该项宽 ≤ 阈值 才并入。</summary>
    private static void TryMerge(double used, bool candidate, double candidateWidth,
        double spacing, double threshold, ref double usedOut, ref bool merged)
    {
        if (!candidate || candidateWidth <= 0) return;
        if (used + spacing + candidateWidth <= threshold)
        {
            usedOut = used + spacing + candidateWidth;
            merged = true;
        }
    }

    /// <summary>提醒面板最大宽度：由窗口按「屏幕宽 × 2/3」设置，只约束提醒面板（降雨/文本/预警）。</summary>
    public double ReminderPanelMaxWidth
    {
        get => _reminderPanelMaxWidth;
        set
        {
            if (Math.Abs(_reminderPanelMaxWidth - value) < 0.5) return;
            _reminderPanelMaxWidth = value;
            OnPropertyChanged();
        }
    }
    private double _reminderPanelMaxWidth = 520;

    /// <summary>
    /// 底部课程信息的最大宽（窗口按「整行宽 × 1/2」设置）。超过这个宽就交给 Viewbox 等比缩字，
    /// 不再被列宽裁掉——开了「显示精确打铃时间」后这行会明显变长，正中那列又不好压缩。
    /// 默认无穷大：窗口还没量出尺寸前不设限，免得一上来被压成 0 宽。
    /// </summary>
    public double CourseInfoMaxWidth
    {
        get => _courseInfoMaxWidth;
        set
        {
            if (Math.Abs(_courseInfoMaxWidth - value) < 0.5) return;
            _courseInfoMaxWidth = value;
            OnPropertyChanged();
        }
    }
    private double _courseInfoMaxWidth = double.PositiveInfinity;

    /// <summary>
    /// 地震提醒块的最大宽（窗口按「整窗宽去掉页面左右边距」设置）。两行文字太长时交给 Viewbox 等比缩字，
    /// 保证整个提醒都塞得进屏幕。默认无穷大：窗口还没量出尺寸前不设限。
    /// </summary>
    public double EarthquakeAlertMaxWidth
    {
        get => _earthquakeAlertMaxWidth;
        set
        {
            if (Math.Abs(_earthquakeAlertMaxWidth - value) < 0.5) return;
            _earthquakeAlertMaxWidth = value;
            OnPropertyChanged();
        }
    }
    private double _earthquakeAlertMaxWidth = double.PositiveInfinity;


    private string? _weatherCode;
    private (double? TodayMax, double? TodayMin, double? TomorrowMax, double? TomorrowMin) _daily;
    private DateTime _forecastDate;
    private string? _solarTermName;


    /// <summary>用 TextLayout 独立测量文本实际渲染宽度（不依赖可视树布局，中英文混合也准确）。</summary>
    private static double TextWidth(string? s, double fontSize)
        => string.IsNullOrEmpty(s)
            ? 0
            : new TextLayout(s, new Typeface("Microsoft YaHei"), fontSize,
                null, TextAlignment.Left, TextWrapping.NoWrap).Width;

    /// <summary>
    /// 矢量图标宽度：Lucide 图标为正方形，字宽≈字号（不能用 TextWidth 量——图标字形落在
    /// 私有区，用中文字体量会得到错误的宽度，导致第一行合并判定失准）。
    /// </summary>
    private static double IconWidth(double fontSize) => fontSize;

    /// <summary>进入全屏时立即同步一次提醒数据（不等定时器）。</summary>
    private void RefreshRemindersNow()
    {
        SyncTimePointSettings();
        RefreshComponents();
        RefreshWeather();
    }

    /// <summary>从 CI 组件配置读取倒计时/文本框（每 3 秒）；用户增删组件自动跟随。</summary>
    private void RefreshComponents()
    {
        try
        {
            var compService = _serviceProvider.GetService<IComponentsService>();
            var profile = compService?.CurrentComponents;
            if (profile is null) return;

            string? title = null, remaining = null;
            var texts = new List<string>();
            CiTextComponent? style = null;
            foreach (var line in profile.Lines)
                foreach (var child in line.Children)
                    CollectComponents(child, ref title, ref remaining, texts, ref style);

            _reminderData.CountdownTitle = title;
            _reminderData.CountdownRemaining = remaining;
            _reminderData.TextContent = texts.Count > 0 ? string.Join("\n", texts) : null;
            _reminderData.TextColor = style?.Color;
            _reminderData.TextFontSize = style?.FontSize;
            NotifyReminderChanged();
        }
        catch { /* CI 组件服务暂不可用时保持上次数据 */ }
    }

    /// <summary>递归收集组件设置里的倒计时/文本框（容器组件也遍历 Children）。</summary>
    /// <remarks>
    /// 不过滤 <see cref="ComponentSettings.IsActive"/>：实测 CI 布局文件里该字段对已显示组件也常为 false，
    /// 并非「是否显示」的可靠标志；用户要求「加了组件就显示」，故只按是否提取到内容判定。
    /// </remarks>
    private void CollectComponents(
        ComponentSettings c,
        ref string? title, ref string? remaining, List<string> texts, ref CiTextComponent? style)
    {
        if (c.Settings is not null)
        {
            var (t, r, txt) = CiComponentsReader.Extract(c.Settings, NowVirtual);
            if (!string.IsNullOrEmpty(t)) title ??= t;
            if (!string.IsNullOrEmpty(r)) remaining ??= r;
            if (txt is { } text)
            {
                texts.Add(text.Text);
                style ??= text;   // 多个文本组件时取第一个的字体设置（顶栏就一行）
            }
        }
        if (c.Children is not null)
            foreach (var child in c.Children)
                CollectComponents(child, ref title, ref remaining, texts, ref style);
    }

    private bool _readingWeather;

    private async void RefreshWeather()
    {
        var now = DateTime.Now;
        if (_readingWeather || (now.Date == _lastWeatherRead.Date && now >= _lastWeatherRead
            && (now - _lastWeatherRead).TotalSeconds < 60)) return;
        _readingWeather = true;
        _lastWeatherRead = now;
        try
        {
            var path = Path.Combine(CiDataDir, "Settings.json");
            var data = await Task.Run(async () =>
            {
                var first = CiWeatherReader.ReadSnapshot(path);
                if (!first.Retry) return first;
                await Task.Delay(200).ConfigureAwait(false);
                return CiWeatherReader.ReadSnapshot(path);
            });
            var code = data.Code;
            var temp = data.Temperature;
            // CI 在内存里更新预报后未必立即写盘。只读日预报，旧版 CI 没有该属性时保留文件结果。
            try
            {
                if (GetCiSettingsObject() is { } settings &&
                    GetCiSetting<object?>(settings, "LastWeatherInfo", null) is ClassIsland.Core.Models.Weather.WeatherInfo live
                    && live.UpdateTimeUnix > data.Updated && live.ForecastDaily != null)
                {
                    var updated = DateTimeOffset.FromUnixTimeMilliseconds(live.UpdateTimeUnix);
                    var reference = DateTimeOffset.Now;
                    if (reference >= updated && reference - updated <= TimeSpan.FromHours(36))
                    {
                        var daily = CiWeatherReader.ParseDaily(JsonSerializer.SerializeToElement(live.ForecastDaily), updated, reference);
                        if (daily.TomorrowMax != null || daily.TomorrowMin != null) data.Daily = daily;
                    }
                }
            }
            catch (Exception ex) { BackgroundDiagnostics.Write("daily-forecast", ex.GetType().Name); }
            if (now.Date != DateTime.Today) return;
            if (!data.Retry || data.Daily != default)
            {
                _daily = data.Daily;
                _forecastDate = now.Date;
            }
            _weatherAlerts.Clear();
            _weatherAlerts.AddRange(data.Alerts);
            UpdateAlertItems();

            if (string.IsNullOrEmpty(code))
            {
                _reminderData.WeatherIcon = null;
                _reminderData.WeatherText = null;
            }
            else
            {
                var desc = CiWeatherReader.GetWeatherDescription(code) ?? code;
                _reminderData.WeatherText = string.IsNullOrEmpty(temp) ? desc : $"{temp}° {desc}";

                // 天气图标：按天气码查 Lucide 图标名再转字形，用 CI 自带图标字体画成矢量图标。
                // （CI 的天气图标模板按小米天气码查表、码表在 CI 内部私有初始化，插件接不到，
                //   故这里自建 weathercn 码 → Lucide 图标映射。）
                _reminderData.WeatherIcon = CiWeatherReader.WeatherIcons.TryGetValue(code, out var iconName)
                    ? IconGlyph.Of(iconName)
                    : IconGlyph.Of(LucideIconKind.Thermometer);
            }

            _weatherCode = string.IsNullOrEmpty(code) ? null : code;
            if (_weatherCode != null) _lastWeatherSuccess = now;
            OnPropertyChanged(nameof(RainColorBrush));
            RainReminderTitle = data.Rain ?? "";
            NotifyReminderChanged();
        }
        catch (Exception ex) { BackgroundDiagnostics.Write("weather-refresh", ex.GetType().Name); }
        finally { _readingWeather = false; }
    }

    // CI 主界面的设置是内存里的对象，改完马上变；Settings.json 要等 CI 自己存盘才更新。
    // 只轮询文件会慢半拍（甚至一直读到旧值），所以优先反射读 CI 的 SettingsService。
    private object? _ciSettings;
    private readonly Dictionary<string, PropertyInfo?> _ciSettingProps = new();

    private object? GetCiSettingsObject()
    {
        if (_ciSettings is not null) return _ciSettings;
        try
        {
            var serviceType = Type.GetType("ClassIsland.Services.SettingsService, ClassIsland");
            if (serviceType is not null && _serviceProvider.GetService(serviceType) is { } service)
                _ciSettings = serviceType.GetProperty("Settings")?.GetValue(service);

            // 设置服务没注册上时，退回从 CI 的 App 实例上取（同一份设置对象）
            if (_ciSettings is null && Avalonia.Application.Current is { } app)
                _ciSettings = app.GetType().GetProperty("Settings")?.GetValue(app);

            return _ciSettings;
        }
        catch { return null; }
    }

    private T GetCiSetting<T>(object settings, string name, T fallback)
    {
        if (!_ciSettingProps.TryGetValue(name, out var prop))
            _ciSettingProps[name] = prop = settings.GetType().GetProperty(name);
        return prop?.GetValue(settings) is T value ? value : fallback;
    }

    /// <summary>
    /// 同步 CI 的「时间点附加信息」设置（主界面 → 组件 → 课程表）：
    /// 是否显示、显示哪种、倒计时开关与时长、「剩余时间」切秒级显示的阈值。
    /// 与 CI 主界面同一个取法：先看当前时间点/课程/班级计划上挂了没有（附加设置），
    /// 没有才用全局设置。改完最多 3 秒生效。
    /// </summary>
    private void SyncTimePointSettings()
    {
        // 附加设置（课程表组件里「要显示的附加信息」那个下拉框改的就是它）
        if (GetAttachedLessonControlSettings() is { } attached)
        {
            try
            {
                _showTimePointExtra = attached.ShowExtraInfoOnTimePoint;
                _timePointExtraType = Math.Clamp(attached.ExtraInfoType, 0, 5);
                _countdownEnabled = attached.IsCountdownEnabled;
                _countdownSeconds = Math.Clamp(attached.CountdownSeconds, 0, 3600);
                _extraInfo4ShowSeconds = Math.Clamp(attached.ExtraInfo4ShowSecondsSeconds, 0, 3600);
                _nonExactCountdown = attached.IsNonExactCountdownEnabled;
                return;
            }
            catch { /* 读不到就用全局设置 */ }
        }

        // 全局设置（CI 内存里的设置对象）
        if (GetCiSettingsObject() is { } settings)
        {
            try
            {
                _showTimePointExtra = GetCiSetting(settings, "ShowExtraInfoOnTimePoint", _showTimePointExtra);
                _timePointExtraType = Math.Clamp(GetCiSetting(settings, "ExtraInfoType", _timePointExtraType), 0, 5);
                _countdownEnabled = GetCiSetting(settings, "IsCountdownEnabled", _countdownEnabled);
                _countdownSeconds = Math.Clamp(GetCiSetting(settings, "CountdownSeconds", _countdownSeconds), 0, 3600);
                _extraInfo4ShowSeconds = Math.Clamp(GetCiSetting(settings, "ExtraInfo4ShowSecondsSeconds", _extraInfo4ShowSeconds), 0, 3600);
                _nonExactCountdown = GetCiSetting(settings, "IsNonExactCountdownEnabled", _nonExactCountdown);
                return;
            }
            catch { /* 字段对不上就退回读文件 */ }
        }

        ReadTimePointExtraSettings(Path.Combine(CiDataDir, "Settings.json"));
    }

    /// <summary>CI 课程表组件那套附加设置的 ID（CI 里写死的常量）。</summary>
    private static readonly Guid LessonControlSettingsId = new("58e5b69a-764a-472b-bcf7-003b6a8c7fdf");

    /// <summary>
    /// 取 CI 当前时间点生效的课程表附加设置。
    /// 走的是 CI 自己的 <c>GetAttachedSettingsByPriority</c>：课程 → 时间点 → 班级计划 → 课表，
    /// 第一个启用的就是 CI 主界面正在用的那份；都没启用时返回 null（回落到全局设置）。
    /// </summary>
    private LessonControlAttachedSettings? GetAttachedLessonControlSettings()
    {
        try
        {
            if (_serviceProvider.GetService<ILessonsService>() is not { } lessons) return null;
            var plan = lessons.CurrentClassPlan;
            if (plan is null) return null;

            // 这是 CI 接口里的静态默认实现，直接按类型名调
            return IAttachedSettingsHostService.GetAttachedSettingsByPriority<LessonControlAttachedSettings>(
                LessonControlSettingsId, lessons.CurrentSubject, lessons.CurrentTimeLayoutItem, plan, plan.TimeLayout);
        }
        catch { return null; }
    }

    /// <summary>
    /// 从 Settings.json 兜底读「时间点附加信息」设置（拿不到 CI 的设置服务时才走这里）。
    /// </summary>
    private void ReadTimePointExtraSettings(string settingsPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            var root = doc.RootElement;

            if (root.TryGetProperty("ShowExtraInfoOnTimePoint", out var show))
                _showTimePointExtra = show.GetBoolean();
            if (root.TryGetProperty("ExtraInfoType", out var type))
                _timePointExtraType = Math.Clamp(type.GetInt32(), 0, 5);
            if (root.TryGetProperty("IsCountdownEnabled", out var countdown))
                _countdownEnabled = countdown.GetBoolean();
            if (root.TryGetProperty("CountdownSeconds", out var seconds))
                _countdownSeconds = Math.Clamp(seconds.GetInt32(), 0, 3600);
            if (root.TryGetProperty("ExtraInfo4ShowSecondsSeconds", out var extra4))
                _extraInfo4ShowSeconds = Math.Clamp(extra4.GetInt32(), 0, 3600);
            if (root.TryGetProperty("IsNonExactCountdownEnabled", out var nonExact))
                _nonExactCountdown = nonExact.GetBoolean();
        }
        catch { /* 设置文件读不到就沿用上一次的 */ }
    }

    /// <summary>
    /// 课程信息行末尾的「时间点附加信息」，格式与 CI 主界面完全一致（见 <see cref="CiTimePointFormat"/>）：
    /// 起止时刻跟随行内的课程名，课间预告显示下一节课的起止时刻。
    /// 其余类型按 CI 的写法显示一个（如「4m/1h30m」「-1h25m」「6%」「-1:24:51」）。
    /// 进度、剩余时间和临近打铃的倒计时仍跟随 CI 当前时段。
    /// </summary>
    private (string Text, string WidthSample) FormatTimePointExtra(TimeSlot? current, TimeSlot? lesson, TimeSpan now)
    {
        if (!_showTimePointExtra || current is null || lesson is null) return ("", "");

        var total = (long)Math.Floor(Math.Max(0, (current.End - current.Start).TotalSeconds));
        var elapsed = Math.Max(0, (long)(now - current.Start).TotalSeconds);
        var left = Math.Max(0, (long)(current.End - now).TotalSeconds);

        var offset = _settings.ShowBellTime ? TimeSpan.FromSeconds(_timeOffsetSeconds) : TimeSpan.Zero;
        var range = CiTimePointFormat.Range(lesson.Start - offset, lesson.End - offset,
            _settings.ShowBellTime && _timeOffsetSeconds % 60 != 0);
        return CiTimePointFormat.SelectDisplay(_timePointExtraType, range, elapsed, left, total,
            _countdownEnabled, _countdownSeconds, _extraInfo4ShowSeconds, _nonExactCountdown);
    }

    private (bool Camera, bool Panel, bool Configured, int Selected, int Occupied, int Matched)? _lastCameraAlertState;

    /// <summary>
    /// 合成预警列表并显示：天气预警（按「预警」开关过滤）+ 摄像头占用提醒（按「摄像头占用」开关过滤）。
    /// 内容与上次一致就不重建——重建会把正在悬停的条目整链移除、触发 PointerExited/Entered，
    /// 导致顶部详情弹幕（天气 60 秒一刷、摄像头每秒一算）重置重播一次。
    /// </summary>
    private void UpdateAlertItems()
    {
        // 一次读取同一个占用快照，使筛选结果和诊断记录一致。
        var occupancy = _cameraService.Occupancy;
        var cameraAlerts = _settings.ShowCameraReminder
            ? CameraAlertBuilder.Build(_settings.MonitoredCameras, occupancy,
                                       _settings.CameraAlertFontSize, _settings.CameraListFilled,
                                       _cameraService.FindUsbCameraParent)
            : new List<AlertInfo>();

        var state = (Camera: _settings.ShowCameraReminder, Panel: _settings.ShowReminderPanel,
            Configured: _settings.CameraListFilled, Selected: _settings.MonitoredCameras.Count,
            Occupied: occupancy.Count, Matched: cameraAlerts.Count);
        if (_lastCameraAlertState != state)
        {
            _lastCameraAlertState = state;
            BackgroundDiagnostics.Write("camera-alert-filter",
                $"cameraEnabled={state.Camera} panelEnabled={state.Panel} selectionInitialized={state.Configured} selected={state.Selected} occupied={state.Occupied} matched={state.Matched}");
        }

        var merged = new List<AlertInfo>();
        if (_settings.ShowAlertsReminder) merged.AddRange(_weatherAlerts);
        merged.AddRange(cameraAlerts);
        merged.AddRange(BuildSolarTermAlert());
        merged.AddRange(BuildCoolingAlert());

        var changed = merged.Count != _reminderData.Alerts.Count
            || !merged.Zip(_reminderData.Alerts).All(p =>
                p.First.Title == p.Second.Title && p.First.Level == p.Second.Level
                && p.First.Detail == p.Second.Detail && Math.Abs(p.First.FontSize - p.Second.FontSize) < 0.01);
        if (!changed)
        {
            for (var i = 0; i < merged.Count; i++)
            {
                var color = merged[i].ColorHex;
                if (color is not { Length: > 0 }) continue;
                var parsed = Color.Parse(color);
                if (AlertItems[i].Foreground is not ISolidColorBrush brush || brush.Color != parsed)
                    AlertItems[i].Foreground = new SolidColorBrush(parsed);
            }
            return;
        }

        AlertItems.Clear();
        ExpandedAlertDetail = null;   // 预警内容更新，收起旧展开态（弹幕尺寸按旧文本算会错位）
        foreach (var a in merged)
            AlertItems.Add(new AlertDisplayItem
            {
                DisplayText = a.Title,
                Icon = IconGlyph.Of(a.IconName),
                Level = a.Level,
                Foreground = a.ColorHex is { Length: > 0 } hex
                    ? new SolidColorBrush(Color.Parse(hex))
                    : AlertBrush(a.Level, Chrome.IsLight),
                Detail = a.Detail,
                FontSize = a.FontSize,
            });

        _reminderData.Alerts.Clear();
        _reminderData.Alerts.AddRange(merged);
        NotifyReminderChanged();   // 条目增减会影响面板/第一行的可见性
    }

    /// <summary>当天是二十四节气时的提醒（颜色按节气的固定主题色）。</summary>
    private IEnumerable<AlertInfo> BuildSolarTermAlert()
    {
        if (!_settings.ShowSolarTermReminder || _solarTermName is not { Length: > 0 } term) yield break;
        yield return new AlertInfo
        {
            Title = $"今日{term}",
            Detail = "二十四节气",
            IconName = "Sprout",
            ColorHex = SolarTermInfo.ColorHex(term, Chrome.IsLight),
        };
    }

    private IEnumerable<AlertInfo> BuildCoolingAlert()
    {
        if (!_settings.ShowCoolingReminder || _forecastDate != DateTime.Today ||
            CiWeatherReader.Cooling(_daily, _settings.CoolingAlertThreshold) is not { } alert) yield break;
        yield return new AlertInfo
        {
            Title = alert.Title,
            Detail = alert.Detail,
            IconName = "ThermometerSnowflake",
            ColorHex = SolarTermInfo.CoolingColor(Chrome.IsLight),
        };
    }

    /// <summary>预警等级 → 显示颜色（蓝/黄/橙/红，浅底上取压暗版）。等级缺失时用主题正文色。</summary>
    private IBrush AlertBrush(string? level, bool light)
    {
        var hex = SemanticColors.AlertHex(level, light);
        return hex is null ? Chrome.TextPrimary : new SolidColorBrush(Color.Parse(hex));
    }

    /// <summary>触发所有提醒相关属性变更通知（数据或开关变化后调用）。</summary>
    private void NotifyReminderChanged()
    {
        OnPropertyChanged(nameof(WeatherIcon));
        OnPropertyChanged(nameof(WeatherText));
        OnPropertyChanged(nameof(WeatherBrush));
        OnPropertyChanged(nameof(RainReminderTitle));
        OnPropertyChanged(nameof(ShowRainReminder));
        OnPropertyChanged(nameof(ReminderText));
        OnPropertyChanged(nameof(ReminderTextBrush));
        OnPropertyChanged(nameof(ReminderTextFontSize));
        OnPropertyChanged(nameof(CountdownText));
        OnPropertyChanged(nameof(ShowWeatherRow));
        OnPropertyChanged(nameof(ShowAlertsRow));
        OnPropertyChanged(nameof(ShowCountdownRow));
        OnPropertyChanged(nameof(ShowTextRow));
        OnPropertyChanged(nameof(ShowReminderPanel));
        UpdateReminderMerge();   // 内容/开关变化后重算第一行合并
        OnPropertyChanged(nameof(ShowReminderPanel));
    }

    /// <summary>CI 数据目录（data\，位于插件配置目录的上一级）。</summary>
    private string CiDataDir => Path.GetFullPath(Path.Combine(Plugin.ConfigFolder!, "..", "..", ".."));

    /// <summary>
    /// 记录规则（鼠标悬停计数区域时以提示显示）。
    /// </summary>
    public string CountRulesText
    {
        get
        {
            var parts = new List<string>
            {
                $"一段噪音累计满 {_settings.NoisySustainSeconds:0.#} 秒，段结束时记一次",
                $"一段内回落不超过 {_settings.FallWindowSeconds:0.#} 秒并成一次",
            };
            if (_settings.NoiseAlgorithmVersion == 2)
                parts.Add("一段噪音按一般/吵闹的时长占比归属：吵闹占一半及以上记「吵闹」，否则记「一般」");
            else
                parts.Add($"连续吵闹 {_settings.NoisyContinuousSeconds:0.#} 秒，或最近 {NoiseEventDetector.NoisyWindowSeconds:0.#} 秒内累计吵闹 {_settings.NoisyWindowRequiredSeconds:0.#} 秒后，本段锁定为「吵闹」，否则记「一般」");
            if (_settings.SkipFirst3Min) parts.Add($"上课开始后 {_settings.SkipFirstMinutes} 分钟内不记录");
            return string.Join("，", parts);
        }
    }

    /// <summary>
    /// 把「平时只在 <see cref="Show"/> 里同步一次」的那几项（字号、音量条/课程信息开关、五个颜色、时钟字体、
    /// 提醒数据）当场从设置里重读一遍，供设置页的预览调用。
    ///
    /// 为什么需要它：预览绑的就是这个实例，但字号、颜色这些平时只有「进大屏」那一刻才从设置里搬过来，
    /// 不重读的话，在设置页改了字号、拖了颜色，预览要等下一次进大屏才跟上 —— 那就等于没有预览。
    ///
    /// 与 <see cref="Show"/> 的区别：这里不碰窗口、不开始监测、不重置计数，纯粹是把显示值刷一遍，
    /// 所以设置页可以随时调，也能在大屏正开着的时候调（等于顺手帮大屏也刷新一次，没有副作用）。
    /// </summary>
    public void RefreshForPreview()
    {
        UpdateClockText(NowVirtual);
        ShowDecibelMeter = _settings.ShowDecibelMeter;
        ShowCourseInfo = _settings.ShowCourseInfo;
        ClockFontSize = _settings.ClockFontSize;
        CourseInfoFontSize = _settings.CourseInfoFontSize;
        CountFontSize = _settings.CountFontSize;
        UseFlipClock = _settings.FlipClockEnabled;

        // 主题色不在这里 Apply 回设置（那是设置页自己的事），只按当前生效的颜色重算画刷
        RefreshChrome();
        RefreshAppearanceBindings();
        RefreshClockFont();
        RefreshRemindersNow();
    }

    public void Show() => ShowCore(forTargetCourse: false);

    internal void ShowForTargetCourse() => ShowCore(forTargetCourse: true);

    private void ShowCore(bool forTargetCourse)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowCore(forTargetCourse));
            return;
        }
        // 用户主动打开时接管显示。之后进入触发课程也保留这个选择。
        if (!forTargetCourse) _openedForTargetCourse = false;

        // 必须在创建窗口前同步，否则绑定读到的是旧值
        ShowDecibelMeter = _settings.ShowDecibelMeter;
        ShowCourseInfo = _settings.ShowCourseInfo;
        ClockFontSize = _settings.ClockFontSize;
        CourseInfoFontSize = _settings.CourseInfoFontSize;
        CountFontSize = _settings.CountFontSize;
        UseFlipClock = _settings.FlipClockEnabled;
        // 主题：跟随档下 CI 主题可能在别处被改过 → 先按当前生效主题写好颜色，再刷新外观绑定
        ApplyThemePalette();
        RefreshClockFont();
        // 外观颜色属性是直接读 _settings 的 getter，窗口从 Hide 退出后复用不自动刷新，
        // 主动触发通知让绑定重新求值（修复：改完颜色后要重启 CI 才生效的问题）
        RefreshAppearanceBindings();
        RefreshRemindersNow();
        UpdateEarthquakeAlert();   // 正赶上一场地震时，开屏就有（否则等下个整秒的刷新）

        if (_window == null)
        {
            _window = new FullScreenClockWindow { DataContext = this };
            _window.Closed += (_, _) =>
            {
                IsWindowVisible = false;
                CancelMinimizePause();
                _pausedForMinimize = false;
                StopAntiScreensaver();   // 窗口是用户直接关的（不走 Hide）时，也得把屏幕睡眠限制撤掉
                StopUpdateTimer();
                _decibelService.StopMonitoring();
                _cameraService.StopMonitoring();
                UnsubscribeToClassEvents();
                EndFeishuSession();   // 用户直接关窗口也要发「退出」通知
                _window = null;
            };
            // 最小化后从任务栏点回：恢复即触发 Activated（Avalonia 11.3 无 WindowStateChanged 事件），
            // 若 OS 把全屏窗口恢复到 Normal 就在此兜底拉回全屏（守卫见 EnsureFullScreen，Minimized 态不打扰）。
            _window.Activated += (_, _) => EnsureFullScreen();
            // 跟随档：CI 主题在明亮/黑暗间切换时，大屏正开着也即时换配色
            _window.ActualThemeVariantChanged += (_, _) => ApplyThemePalette();
        }

        if (_window.IsVisible)
        {
            // 淡出尚未完成时重新打开，沿当前透明度返回，保留同一节课与推送会话。
            _window.ResumeIfExiting();
            // 已最小化时再触发 Show（设置页按钮/托盘菜单）→ 先拉回全屏再刷新
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
                _window.Show();
                _window.WindowState = WindowState.FullScreen;
            }
            ResumeFromMinimizePause();   // 最小化超过设定时间被暂停的话，这里恢复运行
            RefreshAll();
            return;
        }

        // 重置新一轮记录
        _counter.StartNewClass();
        _counter.SetBreak(false);
        _currentClassName = "";
        _classStartTime = DateTime.MinValue;
        _decibelService.SetCountingBlocked(!_settings.RecordingEnabled, newPeriod: true);
        _isInBreak = false;
        _noisyDisplaySignature = null;
        CourseInfoText = "";
        SetCourseTime("", "");
        LoadTodaySchedule(NowVirtual.Date);
        SubscribeToClassEvents();

        // 重新订阅分贝事件（先退订再订阅，保证不累积）
        _decibelService.PropertyChanged -= OnDecibelPropertyChanged;
        _decibelService.PropertyChanged += OnDecibelPropertyChanged;

        StartUpdateTimer();
        StartAntiScreensaver();
        _decibelService.StartMonitoring();
        // 摄像头占用检测：跟着大屏时钟的显示周期开关（用不上时不占系统资源）
        if (_settings.ShowCameraReminder) _cameraService.StartMonitoring();
        RefreshAll();

        _window.WindowState = WindowState.FullScreen;
        _window.Show();
        _openedForTargetCourse = forTargetCourse;
        IsWindowVisible = true;
        BeginFeishuSession();   // 进入大屏时钟：发「进入」通知
    }

    /// <summary>
    /// 最小化到任务栏（收进任务栏可点回）。收起本身不停运行；只有按设置「最小化超过 N 分钟」
    /// 才暂停（见 <see cref="ScheduleMinimizePause"/>），点回任务栏图标即恢复全屏与运行。
    /// </summary>
    public void Minimize()
    {
        // 与退出保持一致：按钮事件已经在 UI 线程，不再多排一次队列。
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Minimize);
            return;
        }

        if (_window == null || !IsWindowVisible || _window.WindowState == WindowState.Minimized) return;
        _window.FadeToTaskbar(FinishMinimize);
    }

    private void FinishMinimize()
    {
        // 最小化保留本节计数和推送会话，暂停计时从实际收起的时刻开始。
        if (_window == null || !IsWindowVisible || !_window.IsVisible) return;
        if (_window.WindowState != WindowState.Minimized) _window.WindowState = WindowState.Minimized;
        ShowCiMainWindow();
        ScheduleMinimizePause();
    }

    // ===== 最小化暂停 =====

    private System.Timers.Timer? _minimizePauseTimer;
    private bool _pausedForMinimize;

    /// <summary>按设置排一个「最小化够久了就暂停」的闹钟。没开这项设置就直接不排。</summary>
    private void ScheduleMinimizePause()
    {
        CancelMinimizePause();
        if (!_settings.PauseWhenMinimized) return;

        var minutes = Math.Clamp(_settings.MinimizePauseMinutes, 1, 30);
        var timer = new System.Timers.Timer(minutes * 60_000.0) { AutoReset = false };
        timer.Elapsed += (_, _) =>
        {
            timer.Dispose();
            Dispatcher.UIThread.Post(() =>
            {
                // 中途点回任务栏会把这支闹钟取消掉（CancelMinimizePause），落地前再确认一次
                if (!ReferenceEquals(_minimizePauseTimer, timer)) return;
                _minimizePauseTimer = null;
                if (_window is null || !IsWindowVisible) return;
                if (_window.WindowState != WindowState.Minimized) return;
                PauseForMinimize();
            });
        };
        _minimizePauseTimer = timer;
        timer.Start();
    }

    private void CancelMinimizePause()
    {
        _minimizePauseTimer?.Dispose();
        _minimizePauseTimer = null;
    }

    /// <summary>
    /// 停掉所有「跟着大屏跑」的后台工作，**不关窗口、不动任务栏入口** ——
    /// 与 <see cref="Hide"/>（退出大屏）的区别就在这里：人暂时不在，先歇着，点回就继续。
    /// </summary>
    private void PauseForMinimize()
    {
        if (_pausedForMinimize) return;
        _pausedForMinimize = true;

        StopUpdateTimer();
        StopAntiScreensaver();
        _decibelService.StopMonitoring();
        _cameraService.StopMonitoring();
        UnsubscribeToClassEvents();
        _progressAnimTimer?.Stop();
    }

    /// <summary>点回任务栏（或从托盘/设置页再次打开）时，把最小化期间暂停掉的运行恢复回来。</summary>
    private void ResumeFromMinimizePause()
    {
        if (!_pausedForMinimize) return;
        _pausedForMinimize = false;
        CancelMinimizePause();

        LoadTodaySchedule(NowVirtual.Date); // 期间可能已经换课
        SubscribeToClassEvents();     // 顺带立刻按当前时间状态重算一次
        StartUpdateTimer();
        StartAntiScreensaver();
        _decibelService.StartMonitoring();
        if (_settings.ShowCameraReminder) _cameraService.StartMonitoring();
        RefreshAll();
    }

    /// <summary>
    /// 收起大屏时钟后把 ClassIsland 主界面拉出来。以前只最小化自己，屏幕一片空，
    /// 得自己去托盘里把主界面点回来。主界面若被隐藏/最小化就显示并还原，再提到最前。
    /// </summary>
    private static void ShowCiMainWindow()
    {
        if (AppBase.Current?.MainWindow is not { } main) return;
        main.Show();
        main.WindowState = WindowState.Normal;
        main.Activate();
    }

    /// <summary>
    /// 兜底拉回全屏：窗口可见、非全屏、非最小化时（如任务栏点回落到 Normal），
    /// Show() 后设回 FullScreen。最小化/不可见/退出流程一律短路，不打扰、不自激。
    /// </summary>
    private void EnsureFullScreen()
    {
        if (_window == null || !IsWindowVisible || !_window.IsVisible) return;
        if (_window.WindowState is WindowState.FullScreen or WindowState.Minimized) return;
        ResumeFromMinimizePause();   // 从任务栏点回：最小化暂停过的运行在这里恢复（没暂停则什么都不做）
        _window.Show();   // 幂等：窗口已可见时再次 Show 把后台/非活动窗口置前
        _window.WindowState = WindowState.FullScreen;
    }

    internal void HideForNonTargetCourse()
    {
        if (!IsWindowVisible || !_openedForTargetCourse) return;
        BackgroundDiagnostics.Write("auto-trigger", "action=hide reason=non-target-course");
        Hide();
    }

    public void Hide()
    {
        // 手动和自动退出共用窗口过渡，结束后再释放玻璃和会话资源。
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Hide);
            return;
        }

        if (_window == null) return;
        _window.FadeOut(FinishHide);
    }

    private void FinishHide()
    {
        CancelMinimizePause();
        _pausedForMinimize = false;
        _window?.Hide();
        StopUpdateTimer();
        StopAntiScreensaver();
        _decibelService.StopMonitoring();
        _cameraService.StopMonitoring();
        UnsubscribeToClassEvents();
        IsWindowVisible = false;
        EndFeishuSession();   // 退出大屏时钟：发「退出」通知（附本节汇总）
    }

    private int _stallCount;
    private double _longestStallMs;

    internal BackdropSnapshot? ReadDiagnostics(ClockDiagnostics report)
    {
        var minimized = _pausedForMinimize || _window?.WindowState == WindowState.Minimized;
        var visible = IsWindowVisible && !minimized && _window is { IsVisible: true };
        report.Runtime.Add(new("大屏状态", minimized ? "已最小化" : visible ? "显示中" : "未显示"));
        report.Runtime.Add(new("界面停顿", _stallCount == 0 ? "本次运行未记录到停顿" :
            $"本次运行 {_stallCount} 次，最长 {_longestStallMs / 1000:F1} 秒"));
        if (visible)
        {
            var size = PixelSize.FromSize(_window!.ClientSize, _window.RenderScaling);
            report.Display.Add(new("窗口像素", $"{size.Width} × {size.Height} · 缩放 {_window.RenderScaling:P0}"));
        }
        // 不读取输入设备名称、课程名、摄像头路径或异常原文。
        report.Devices.Add(new("麦克风", !_decibelService.IsMonitoring ? (visible ? "未采集到音量" : "未采集") :
            string.IsNullOrEmpty(_decibelService.FallbackInput) ? "正在采集 · 默认设备" : "正在采集 · 备用设备"));
        report.Devices.Add(new("摄像头检测", !_settings.ShowCameraReminder ? "未开启" :
            _cameraService.IsMonitoring ? $"监测中 · 占用 {_cameraService.Occupancy.Count} 台" :
            visible && _cameraService.LastError != null ? "启动失败，请查看诊断日志" : "未运行"));
        report.Devices.Add(new("今日课表", _today.Date != NowVirtual.Date ? "尚未读取" :
            _today.Message ?? $"已读取 {_today.Slots.Count(slot => slot.IsClass && !string.IsNullOrWhiteSpace(slot.SubjectName))} 节课"));
        report.Devices.Add(new("天气数据", _readingWeather ? "读取中" : _lastWeatherRead == DateTime.MinValue ? "尚未读取" :
            _lastWeatherSuccess == DateTime.MinValue ? "暂无天气数据" :
            _lastWeatherSuccess == _lastWeatherRead ? $"已读取 · {_lastWeatherSuccess:MM-dd HH:mm}" :
            $"最近读取失败，上次成功 {_lastWeatherSuccess:MM-dd HH:mm}"));
        return visible ? _window!.ReadDiagnostics() : null;
    }

    private void StartUpdateTimer()
    {
        if (_updateTimer != null) return;
        var clockPulse = new ClockDisplayPulse(UpdateClockText);
        _clockTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var lastPulse = TimeSpan.Zero;
        var lastSample = TimeSpan.Zero;
        _clockTimer.Tick += (_, _) =>
        {
            var now = elapsed.Elapsed;
            var gap = now - lastPulse;
            lastPulse = now;
            var clockNow = NowVirtual;
            _decibelService.SetCountingBlocked(_isInBreak || IsInProtection(clockNow));
            clockPulse.Tick(clockNow);
            if (_window is not { IsVisible: true, WindowState: not WindowState.Minimized } window) return;
            if (gap.TotalMilliseconds >= AdaptiveGlassQuality.StallMilliseconds)
            {
                BackgroundDiagnostics.Write("ui-stall", $"gapMs={gap.TotalMilliseconds:F0} mode={window.EffectiveGlassMode}");
                if (gap <= TimeSpan.FromSeconds(30))
                {
                    _stallCount++;
                    _longestStallMs = Math.Max(_longestStallMs, gap.TotalMilliseconds);
                    window.ObserveUiStall(now, gap.TotalMilliseconds);
                }
            }
            if (now - lastSample < TimeSpan.FromSeconds(30)) return;
            lastSample = now;
            var (batches, panels) = window.GlassBakeTotals;
            BackgroundDiagnostics.Write("display-sample",
                $"mode={window.EffectiveGlassMode} scaling={window.RenderScaling:F2} glassBatches={batches} glassPanels={panels}");
        };
        clockPulse.Tick(NowVirtual);
        _clockTimer.Start();
        var refreshWork = new CoalescedUiWork(
            static action => Dispatcher.UIThread.Post(action), RefreshAll);
        _refreshWork = refreshWork;
        _updateTimer = new System.Timers.Timer(1000); // 时间只显示到秒，1s 足够
        _updateTimer.Elapsed += (_, _) => refreshWork.Request();
        _updateTimer.AutoReset = true;
        _updateTimer.Start();
    }

    private void StopUpdateTimer()
    {
        // 先作废旧会话，已经进入 UI 队列的刷新也不能在退出/暂停后继续分配资源。
        _clockTimer?.Stop();
        _clockTimer = null;
        _refreshWork?.Dispose();
        _refreshWork = null;
        if (_updateTimer == null) return;
        _updateTimer.Stop();
        _updateTimer.Dispose();
        _updateTimer = null;
    }

    private void UpdateClockText(DateTime now)
    {
        var time = now.ToString("HH:mm:ss");
        var date = now.ToString("yyyy年M月d日 dddd");
        if (CurrentTime != time) CurrentTime = time;
        if (CurrentDate != date) CurrentDate = date;

        // 农历与节气按天变，每秒重算一次也只多几微秒
        var lunar = LunarCalendarHelper.FormatFull(now);
        if (LunarDateText != lunar) LunarDateText = lunar;
        var term = LunarCalendarHelper.SolarTermOf(now);
        if (_solarTermName != term)
        {
            _solarTermName = term;
            UpdateAlertItems();
        }
        // HH:mm:ss 定长 8 位：0,1 时；3,4 分；6,7 秒
        FlipH1 = time[0].ToString();
        FlipH2 = time[1].ToString();
        FlipM1 = time[3].ToString();
        FlipM2 = time[4].ToString();
        FlipS1 = time[6].ToString();
        FlipS2 = time[7].ToString();
    }

    private void RefreshAll()
    {
        var now = NowVirtual;
        try
        {
            var lessonsService = _serviceProvider.GetRequiredService<ILessonsService>();
            CurrentCourseName = lessonsService.CurrentSubject?.Name ?? "";
            // 临时换课可能不触发 CurrentTimeStateChanged。
            if (IsWindowVisible && lessonsService.CurrentState == ClassIsland.Shared.Enums.TimeState.OnClass
                && (_currentClassName != CurrentCourseName || _isInBreak ||
                    (_today.Current(now) is { IsClass: true } current &&
                     _classStartTime != now.Date + current.Start && current.SubjectName == CurrentCourseName)))
                OnTimeStateChanged(null, EventArgs.Empty);
        }
        catch { }

        // 课程定位用 CI 虚拟时间（与实际打铃对齐）
        if (_reminderTick % 3 == 0 && _today.Date == now.Date)
            _today = CiTimetable.Read(_serviceProvider, now);
        UpdateCourseInfo(now);
        if (IsWindowVisible) ActiveLesson(now);
        _window?.RefreshOverlays(now);

        // 保护倒计时与实时录制状态共用提示位，主计数列表只在内容变化时更新。
        UpdateRecording();
        UpdateNoisyDisplay();

        // 摄像头占用：占用快照由后台监视器事件驱动更新，这里每秒取一次并合成提醒条目
        // （内容没变时 UpdateAlertItems 直接返回，不会打断正在看的预警详情弹幕）
        UpdateAlertItems();

        // 地震提醒：横波倒计时每秒都在变，跟着这一秒的节拍刷新
        UpdateEarthquakeAlert();

        // 提醒面板：组件配置每 3 秒同步一次（用户改 CI 组件自动跟随），天气缓存每 60 秒读一次
        _reminderTick++;
        if (_reminderTick % 3 == 0)
        {
            RefreshComponents();
            // 时间点附加信息设置：改完最多 3 秒生效（读 CI 内存里的设置对象）
            SyncTimePointSettings();
        }
        RefreshWeather();
    }

    /// <summary>CI 的虚拟当前时间（含时间偏移）。课前预烘要跟大屏用同一口钟。</summary>
    public DateTime VirtualNow => NowVirtual;

    /// <summary>
    /// 今天还没开始的目标课程里最早的那节的上课时刻；没有目标课、或者正在上的就是目标课，返回 null。
    /// 课前预烘（<see cref="Services.BackdropPreloadService"/>）靠它判断「离点亮就剩两分钟了」。
    /// 课表按天缓存，跨天才重读（每 20 秒读一遍 Settings.json + 课表太浪费）。
    /// </summary>
    public DateTime? GetNextTargetCourseStart()
    {
        var now = NowVirtual;
        EnsureScheduleDate(now);

        if (_todaySlots.Count == 0) return null;

        var slots = new List<ClassStartSchedule.Slot>(_todaySlots.Count);
        foreach (var s in _todaySlots)
            slots.Add(new ClassStartSchedule.Slot(s.Start, s.End, s.IsClass, s.SubjectName));

        return ClassStartSchedule.NextTargetStart(slots, _settings.IsTargetCourse, now);
    }

    private void EnsureScheduleDate(DateTime now)
    {
        if (_today.Date != now.Date) LoadTodaySchedule(now.Date);
    }

    private void LoadTodaySchedule(DateTime date)
    {
        _today = CiTimetable.Read(_serviceProvider, date);
        try
        {
            var settingsPath = Path.GetFullPath(Path.Combine(Plugin.ConfigFolder!, "..", "..", "..", "Settings.json"));
            if (!File.Exists(settingsPath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (doc.RootElement.TryGetProperty("TimeOffsetSeconds", out var offset))
                _timeOffsetSeconds = offset.GetInt32();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ViewModel] 读取时间偏移: {ex}");
        }
    }

    internal DaySchedule ScheduleFor(DateTime date, bool refreshToday)
    {
        if (date.Date != _today.Date) return CiTimetable.Read(_serviceProvider, date);
        if (refreshToday) _today = CiTimetable.Read(_serviceProvider, date);
        return _today;
    }

    private void UpdateCourseInfo(DateTime now)
    {
        EnsureScheduleDate(now);
        var time = now.TimeOfDay;
        var current = _today.Current(now);
        _hasCurrentLesson = current is { IsClass: true } && !string.IsNullOrWhiteSpace(current.SubjectName);
        var lesson = _hasCurrentLesson ? current : null;
        if (current is { IsClass: false })
        {
            // 按课表顺序找课间后的第一节有效课，同名连堂也取对应的课位。
            var afterBreak = false;
            foreach (var slot in _todaySlots)
            {
                if (!afterBreak)
                    afterBreak = ReferenceEquals(slot, current);
                else if (slot.IsClass && !string.IsNullOrWhiteSpace(slot.SubjectName))
                {
                    lesson = slot;
                    break;
                }
            }
        }

        CourseInfoText = lesson is null ? "" : _hasCurrentLesson
            ? $"当前课程为 {lesson.SubjectName}"
            : $"下节课程为 {lesson.SubjectName}";
        var (extra, width) = FormatTimePointExtra(current, lesson, time);
        SetCourseTime(extra, width);

        // 进度条：上课槽或课间槽都显示「当前时间状态」的进行进度。
        if (current != null)
        {
            CourseProgress = ProgressCalculator.Calc(time, current.Start, current.End);
            ShowCourseProgress = true;
        }
        else
        {
            ShowCourseProgress = false;
            CourseProgress = 0;
        }
    }

    private void SubscribeToClassEvents()
    {
        try
        {
            var lessonsService = _serviceProvider.GetRequiredService<ILessonsService>();
            // 幂等订阅：先退订再订阅，避免 Show/Hide 多次叠加（P0 修复）
            lessonsService.CurrentTimeStateChanged -= OnTimeStateChanged;
            lessonsService.CurrentTimeStateChanged += OnTimeStateChanged;
            // 立即检查当前状态（用户可能在打开时钟时已经在上课）
            Dispatcher.UIThread.Post(() => OnTimeStateChanged(null, EventArgs.Empty));
        }
        catch { }
    }

    private void UnsubscribeToClassEvents()
    {
        try
        {
            var lessonsService = _serviceProvider.GetRequiredService<ILessonsService>();
            lessonsService.CurrentTimeStateChanged -= OnTimeStateChanged;
        }
        catch { }
    }

    /// <summary>
    /// 从课表里查出当前课程的开始时间（用 CI 虚拟时间定位，与实际打铃对齐）。
    /// 如果课表没加载或找不到，返回 null，调用方降级使用虚拟时间。
    /// </summary>
    private DateTime? LookupActualClassStart(string subjectName)
    {
        if (string.IsNullOrEmpty(subjectName)) return null;
        var now = NowVirtual;
        EnsureScheduleDate(now);
        foreach (var slot in _todaySlots)
        {
            if (slot.IsClass && slot.SubjectName == subjectName
                && now.TimeOfDay >= slot.Start && now.TimeOfDay < slot.End)
            {
                return now.Date + slot.Start;
            }
        }
        return null;
    }

    private void OnTimeStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var lessonsService = _serviceProvider.GetRequiredService<ILessonsService>();
                if (!IsWindowVisible) return;
                var state = lessonsService.CurrentState;
                var subjectName = lessonsService.CurrentSubject?.Name ?? "";

                if (state == ClassIsland.Shared.Enums.TimeState.OnClass)
                {
                    var start = LookupActualClassStart(subjectName);
                    if (!_isInBreak && _classStartTime != DateTime.MinValue && _currentClassName == subjectName
                        && (start is null || start == _classStartTime)) return;
                    _currentClassName = subjectName;
                    _counter.SetBreak(false);
                    _counter.StartNewClass();
                    _classStartTime = start ?? NowVirtual;
                    _isInBreak = false;
                    _decibelService.SetCountingBlocked(IsInProtection(), newPeriod: true);
                    UpdateNoisyDisplay();
                    UpdateRecording();
                }
                else if (state == ClassIsland.Shared.Enums.TimeState.Breaking)
                {
                    FinishLesson(partial: false);
                    _counter.SetBreak(true);
                    _isInBreak = true;
                    _decibelService.SetCountingBlocked(true, newPeriod: true);
                    UpdateNoisyDisplay();
                    UpdateRecording();
                }
            }
            catch { }
        });
    }

    /// <summary>
    /// 构建计数区域分段（课程名/一般黄/吵闹红）。
    /// 只在上课期间显示；课间/非上课时段内部仍可记录，但显示隐藏。
    /// </summary>
    private List<NoisyDisplaySegment> BuildNoisySegments()
    {
        var list = new List<NoisyDisplaySegment>();
        if (!CanShowCounter) return list;

        // 课程名不是「数据」而是标签，用主题正文色（白/黑）。
        // 着色只留给一般/吵闹的计数，否则一整行都是荧光黄，浅底上整行读不出来。
        // 课程信息正显示着时就不再重复写一遍课名：正中那行已经写着「当前课程为 X」，
        // 左边再来一遍既啰嗦，又把大半列宽占掉（课程信息一长，计数就被列宽裁掉）。
        if (!ShowCourseInfo)
            list.Add(new NoisyDisplaySegment { Text = _currentClassName, Foreground = Chrome.TextPrimary });
        AddNoisyCountSegments(list);
        return list;
    }

    /// <summary>追加一般/吵闹计数段（计数为 0 时按设置显示保护提示或「暂未记录」）。</summary>
    private void AddNoisyCountSegments(List<NoisyDisplaySegment> list)
    {
        if (_counter.NormalCount > 0 || _counter.NoisyCount > 0)
        {
            if (_counter.NormalCount > 0)
                list.Add(new NoisyDisplaySegment { Text = $"一般 {_counter.NormalCount} 次", Foreground = CountNormal });
            if (_counter.NoisyCount > 0)
                list.Add(new NoisyDisplaySegment { Text = $"吵闹 {_counter.NoisyCount} 次", Foreground = CountNoisy });
        }
        else
        {
            AddIdleSegment(list);
        }
    }

    /// <summary>
    /// 「暂未记录到吵闹」那一段。右边的「正在记录」已经亮着时不再显示：
    /// 正记着还说「没记录到」自相矛盾，两句叠一行又把左边的课程名挤到列外被裁掉。
    /// </summary>
    private void AddIdleSegment(List<NoisyDisplaySegment> list)
    {
        if (IsRecordingVisible) return;
        list.Add(new NoisyDisplaySegment { Text = "暂未记录到吵闹", Icon = CheckIcon, Foreground = Chrome.TextPrimary });
    }

    private void UpdateNoisyDisplay()
    {
        var segments = BuildNoisySegments();
        var signature = string.Join("|", segments.Select(s =>
            s.Text + ":" + s.Icon + ":" + (IsCountNoisy(s.Foreground) ? "R"
                : IsCountNormal(s.Foreground) ? "Y" : "P")));
        if (signature == _noisyDisplaySignature) return;

        _noisyDisplaySignature = signature;

        // 增量同步：复用现有片段只改文字/颜色/图标，不清空重建。
        // 清空重建会把鼠标下的 TextBlock 整链移除重建、触发 PointerExited/Entered 循环，
        // 导致上课初期保护期间每秒刷新时记录规则 Popup 一秒闪一次。
        for (var i = 0; i < NoisyDisplaySegments.Count && i < segments.Count; i++)
        {
            NoisyDisplaySegments[i].Text = segments[i].Text;
            NoisyDisplaySegments[i].Icon = segments[i].Icon;
            NoisyDisplaySegments[i].Foreground = segments[i].Foreground;
        }
        while (NoisyDisplaySegments.Count < segments.Count)
            NoisyDisplaySegments.Add(segments[NoisyDisplaySegments.Count]);
        while (NoisyDisplaySegments.Count > segments.Count)
            NoisyDisplaySegments.RemoveAt(NoisyDisplaySegments.Count - 1);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;

    /// <summary>
    /// 大屏开着期间别让屏幕睡过去。注意：这个 API **挡不住屏保**（屏保另有系统策略），
    /// 只能阻止「显示器/系统进入睡眠」—— 所以文案上别写成「防屏保」。
    ///
    /// ES_CONTINUOUS 记的是**调用线程**的执行状态：在 A 线程设、B 线程清是清不掉的。
    /// 所以刷新必须回到 UI 线程，与 Start/Stop 同一个线程，才能保证停的时候真能撤掉。
    /// </summary>
    private void StartAntiScreensaver()
    {
        _antiScreensaverTimer?.Dispose();
        _antiScreensaverTimer = new System.Timers.Timer(25 * 60 * 1000); // 每 25 分钟续一次
        _antiScreensaverTimer.Elapsed += (_, _) => Dispatcher.UIThread.Post(ApplyAntiScreensaver);
        _antiScreensaverTimer.Start();
        ApplyAntiScreensaver();   // 立即执行一次
    }

    private static void ApplyAntiScreensaver()
        => SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);

    private void StopAntiScreensaver()
    {
        _antiScreensaverTimer?.Dispose();
        _antiScreensaverTimer = null;
        // 光停定时器是不够的：之前设的执行状态会一直挂在系统上，屏幕从此不许关。
        // 必须显式清成 ES_CONTINUOUS（= 不再阻止睡眠）。
        SetThreadExecutionState(ES_CONTINUOUS);
    }

    public void ExitFullScreen() => Hide();

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

internal sealed record TimeSlot
{
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }
    public bool IsClass { get; set; }
    public string? SubjectName { get; set; }
    public string? TeacherName { get; init; }
    public bool IsChangedClass { get; init; }
}


/// <summary>
/// 计数区域的单个显示片段（带颜色，用于一般/吵闹不同色）。
/// 实现 INotifyPropertyChanged：UpdateNoisyDisplay 增量同步时只更新已存在项的文字/颜色，
/// 不清空重建列表（重建会触发鼠标下元素的 PointerExited/Entered 循环）。
/// </summary>
public class NoisyDisplaySegment : INotifyPropertyChanged
{
    private string _text = "";
    public string Text
    {
        get => _text;
        set { if (_text != value) { _text = value; OnPropertyChanged(nameof(Text)); } }
    }

    // 兜底值：实际每个片段都由 VM 按主题显式给色（见 BuildNoisySegments）。
    // 这里以前是写死的荧光黄 #ffff44，浅底主题下漏改一处就是一整行看不见。
    private IBrush _foreground = Brushes.White;

    public IBrush Foreground
    {
        get => _foreground;
        set { if (!ReferenceEquals(_foreground, value)) { _foreground = value; OnPropertyChanged(nameof(Foreground)); } }
    }

    /// <summary>图标矢量字形（空 = 该片段不带图标，如「一般 2 次」纯文字）。</summary>
    private string _icon = "";
    public string Icon
    {
        get => _icon;
        set
        {
            if (_icon == value) return;
            _icon = value;
            OnPropertyChanged(nameof(Icon));
            OnPropertyChanged(nameof(HasIcon));
        }
    }

    public bool HasIcon => !string.IsNullOrEmpty(_icon);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>提醒面板中单条预警的显示项（等级着色 + 详情全文，鼠标悬停即在顶部弹幕带显示）。</summary>
public class AlertDisplayItem : INotifyPropertyChanged
{
    public required string DisplayText { get; init; }

    /// <summary>图标矢量字形（警告三角，XAML 用 Lucide 字体渲染）。</summary>
    public string? Icon { get; init; }

    /// <summary>预警等级（蓝/黄/橙/红），换主题时据此重算颜色。</summary>
    public string? Level { get; init; }

    private IBrush _foreground = Brushes.White;

    /// <summary>等级色（可写：切主题时就地换压暗版，不重建列表）。</summary>
    public required IBrush Foreground
    {
        get => _foreground;
        set
        {
            _foreground = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Foreground)));
        }
    }

    /// <summary>预警详情全文（alerts[].detail），鼠标悬停该条时显示。</summary>
    public string? Detail { get; init; }

    /// <summary>面板上这条的字号（天气预警用默认值，摄像头占用那条由设置调）。</summary>
    public double FontSize { get; init; } = AlertInfo.DefaultFontSize;

    /// <summary>图标字号：比正文小一点，与正文一起缩放。</summary>
    public double IconFontSize => Math.Max(8, FontSize - 1);

    public event PropertyChangedEventHandler? PropertyChanged;
}
