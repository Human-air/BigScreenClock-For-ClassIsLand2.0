namespace EveningSelfStudyClock.Models;

public enum ClockScene { Original, Nap, Study, Custom }

// 保留旧版场景字段，读取旧配置时从默认场景补齐新增的选项。
public sealed record SceneProfile(
    int Brightness, bool Meter, bool Counter, bool Recording, bool Course, bool AutoTimetable,
    bool Reminders, bool Weather, bool Rain, bool Countdown, bool Text, bool Solar, bool Cooling,
    int Theme, bool Wallpaper, int WallpaperTheme, int Glass, double Dim,
    double Quiet, double Good, double Normal, double Noisy)
{
    public SceneOptions? Options { get; init; }

    internal static SceneProfile Capture(PluginSettings s) => new(
        s.ClockBrightness, s.ShowDecibelMeter, s.ShowNoisyCounter, s.RecordingEnabled, s.ShowCourseInfo, s.AutoShowTimetable,
        s.ShowReminderPanel, s.ShowWeatherReminder, s.ShowRainReminder, s.ShowCountdownReminder,
        s.ShowTextReminder, s.ShowSolarTermReminder, s.ShowCoolingReminder,
        s.ThemeMode, s.BackgroundEnabled, s.BackgroundThemeMode, s.GlassMode, s.BackgroundDim,
        s.DecibelQuietThreshold, s.DecibelGoodThreshold, s.DecibelNormalThreshold, s.DecibelNoisyThreshold) { Options = SceneOptions.Capture(s) };

    internal SceneProfile NapDefaults() => this with
    {
        Brightness = 55, Meter = true, Recording = false, Course = false, AutoTimetable = false,
        Weather = false, Rain = false, Countdown = false, Text = false, Solar = false, Cooling = false,
        Theme = (int)ClockThemeMode.Dark, WallpaperTheme = 1, Dim = Math.Min(Dim, -70), Counter = false,
        Quiet = Stricter(Quiet), Good = Stricter(Good), Normal = Stricter(Normal), Noisy = Stricter(Noisy)
    };

    private static double Stricter(double threshold) => Math.Max(.001, Math.Round(threshold * .8, 4));

    internal void Apply(PluginSettings s)
    {
        Options?.Apply(s);
        s.ClockBrightness = Brightness;
        s.RecordingEnabled = Recording;
        if (s.ShowDecibelMeter != Meter) s.ShowDecibelMeter = Meter;
        if (s.ShowNoisyCounter != Counter) s.ShowNoisyCounter = Counter;
        if (s.ShowCourseInfo != Course) s.ShowCourseInfo = Course;
        if (s.AutoShowTimetable != AutoTimetable) s.AutoShowTimetable = AutoTimetable;
        if (s.ShowReminderPanel != Reminders) s.ShowReminderPanel = Reminders;
        if (s.ShowWeatherReminder != Weather) s.ShowWeatherReminder = Weather;
        if (s.ShowRainReminder != Rain) s.ShowRainReminder = Rain;
        if (s.ShowCountdownReminder != Countdown) s.ShowCountdownReminder = Countdown;
        if (s.ShowTextReminder != Text) s.ShowTextReminder = Text;
        if (s.ShowSolarTermReminder != Solar) s.ShowSolarTermReminder = Solar;
        if (s.ShowCoolingReminder != Cooling) s.ShowCoolingReminder = Cooling;
        if (s.ThemeMode != Theme) s.ThemeMode = Math.Clamp(Theme, 0, 3);
        if (s.BackgroundThemeMode != WallpaperTheme) s.BackgroundThemeMode = WallpaperTheme;
        if (s.BackgroundDim != Dim) s.BackgroundDim = Dim;
        if (s.GlassMode != Glass) s.GlassMode = Glass;
        if (s.BackgroundEnabled != Wallpaper) s.BackgroundEnabled = Wallpaper;
        s.DecibelQuietThreshold = Math.Clamp(Quiet, .001, 1);
        s.DecibelGoodThreshold = Math.Clamp(Good, s.DecibelQuietThreshold, 1);
        s.DecibelNormalThreshold = Math.Clamp(Normal, s.DecibelGoodThreshold, 1);
        s.DecibelNoisyThreshold = Math.Clamp(Noisy, s.DecibelNormalThreshold, 1);
    }
}

public sealed record ClockScenes
{
    public ClockScene Active { get; init; }
    public SceneProfile? Original { get; init; }
    public SceneProfile? Nap { get; init; }
    public SceneProfile? Study { get; init; }

    public string? CustomId { get; init; }
    public List<NamedScene> Custom { get; init; } = [];
    public Dictionary<string, SceneProfile> Drafts { get; init; } = [];
    public Dictionary<string, string> Names { get; init; } = [];
    internal string Key => Active == ClockScene.Custom ? CustomId ?? "" : Active.ToString();

    internal IEnumerable<(string Key, string Name)> Choices()
    {
        yield return ("Original", "默认场景");
        yield return ("Nap", Names.GetValueOrDefault("Nap", "午休"));
        yield return ("Study", Names.GetValueOrDefault("Study", "晚自习"));
        foreach (var item in Custom) yield return (item.Id, item.Name);
    }

    internal SceneProfile? Profile(PluginSettings s, string key, bool reset = false)
    {
        var baseline = Active == ClockScene.Original ? SceneProfile.Capture(s) : Original ?? SceneProfile.Capture(s);
        var result = key switch
        {
            "Original" => baseline,
            "Nap" => !reset && Nap != null ? Nap : baseline.NapDefaults(),
            "Study" => !reset && Study != null ? Study : baseline with
                { Brightness = 100, Meter = true, Course = true, Counter = true, Recording = true },
            _ => Custom.FirstOrDefault(item => item.Id == key)?.Profile
        };
        return result is { Options: null } ? result with { Options = baseline.Options } : result;
    }

    // .13 的场景只存了部分参数。切换之前固定当时共用的外观等选项，
    // 防止编辑当前场景时覆盖默认场景的背景或让旧场景反复显示为未保存。
    internal static void Upgrade(PluginSettings settings)
    {
        var state = settings.Scenes;
        if (state.Original is not { Options: null } && state.Nap is not { Options: null } &&
            state.Study is not { Options: null }) return;
        var shared = SceneOptions.Capture(settings);
        SceneProfile? Fill(SceneProfile? profile) => profile is { Options: null }
            ? profile with { Options = shared } : profile;
        settings.Scenes = state with
        {
            Original = Fill(state.Original), Nap = Fill(state.Nap), Study = Fill(state.Study)
        };
    }

    internal bool Changed(PluginSettings s) => Active != ClockScene.Original && Profile(s, Key) != SceneProfile.Capture(s);

    internal ClockScenes Store(string key, SceneProfile profile)
    {
        var drafts = new Dictionary<string, SceneProfile>(Drafts);
        drafts.Remove(key);
        var state = this with { Drafts = drafts };
        return key switch
        {
            "Nap" => state with { Nap = profile },
            "Study" => state with { Study = profile },
            _ => state with { Custom = Custom.Select(x => x.Id == key ? x with { Profile = profile } : x).ToList() }
        };
    }

    internal static void Switch(PluginSettings settings, ClockScene target) => Switch(settings, target.ToString());

    // 自动化切换前保留当前草稿；手动放弃时明确传入 discard。激活中的草稿由当前配置直接持久化。
    internal static void Switch(PluginSettings settings, string key, bool discard = false, bool reset = false)
    {
        var state = settings.Scenes;
        if (key == state.Key && !discard && !reset) return;
        if (state.Profile(settings, key, reset) is not { } saved) return;
        var baseline = state.Active == ClockScene.Original ? SceneProfile.Capture(settings) : state.Original;
        var drafts = new Dictionary<string, SceneProfile>(state.Drafts);
        if (!discard && state.Changed(settings)) drafts[state.Key] = SceneProfile.Capture(settings);
        var restoreDraft = drafts.Remove(key, out var draft) && !reset && key != state.Key;
        var target = key switch
        {
            "Original" => ClockScene.Original, "Nap" => ClockScene.Nap, "Study" => ClockScene.Study, _ => ClockScene.Custom
        };
        settings.ApplyingScene = true;
        try { (restoreDraft ? draft! : saved).Apply(settings); }
        finally { settings.ApplyingScene = false; }
        settings.Scenes = state with
        {
            Active = target, CustomId = target == ClockScene.Custom ? key : null, Drafts = drafts,
            Original = target == ClockScene.Original ? null : baseline
        };
        if (key == state.Key) settings.RefreshScene();
    }

    internal IEnumerable<SceneProfile> AllProfiles() =>
        new[] { Original, Nap, Study }.OfType<SceneProfile>().Concat(Custom.Select(x => x.Profile)).Concat(Drafts.Values);
}

public sealed record NamedScene(string Id, string Name, SceneProfile Profile);

// 只列出可以随场景切换的设置。身份、密码、设备、日志、网络地址与授权永远留在全局。
public sealed record SceneOptions
{
    public int ClockFontSize { get; init; }
    public bool FlipClockEnabled { get; init; }
    public int CourseInfoFontSize { get; init; }
    public int CountFontSize { get; init; }
    public double ClockPositionPercent { get; init; }
    public double VolumePositionPercent { get; init; }
    public bool CourseInfoBetweenClockAndMeter { get; init; }
    public double CourseInfoPositionPercent { get; init; }
    public double VisibleWidthPercent { get; init; }
    public int DisplayRegion { get; init; }
    public bool ShowCiMainWindow { get; init; }
    public bool ShowBellTime { get; init; }
    public TimeSpan TimetableStart { get; init; }
    public TimeSpan TimetableEnd { get; init; }
    public int DateDisplayMode { get; init; }
    public bool ShowAlertsReminder { get; init; }
    public bool ShowCameraReminder { get; init; }
    public double CameraAlertFontSize { get; init; }
    public bool ShowEarthquakeReminder { get; init; }
    public double CoolingAlertThreshold { get; init; }
    public bool SkipFirst3Min { get; init; }
    public int SkipFirstMinutes { get; init; }
    public double NoisySustainSeconds { get; init; }
    public double NoisyContinuousSeconds { get; init; }
    public double NoisyWindowRequiredSeconds { get; init; }
    public double FallWindowSeconds { get; init; }
    public double SamplingIntervalSeconds { get; init; }
    public int NoiseAlgorithmVersion { get; init; }
    public int BackgroundImageStretch { get; init; }
    public double GlassOpacity { get; init; }
    public double GlassBlurRadius { get; init; }
    public double GlassRefraction { get; init; }
    public double GlassFrost { get; init; }
    public bool FeishuNotifyNoise { get; init; }
    public bool FeishuNotifyNormal { get; init; }
    public bool FeishuLessonSummary { get; init; }
    public bool FeishuNotifyEnterExit { get; init; }
    public string? WallpaperFile { get; init; }
    public ThemeColorSet? Light { get; init; }
    public ThemeColorSet? Dark { get; init; }

    internal static SceneOptions Capture(PluginSettings s)
    {
        var colors = new ThemeColorSet
        {
            Background = s.BackgroundColor, Font = s.FontColor, CourseInfo = s.CourseInfoColor,
            NoiseTitle = s.NoiseTitleColor, Progress = s.ProgressColor, Rain = s.RainColor
        };
        return new()
        {
            Light = s.AppliedPaletteVariant == ClockTheme.VariantLight ? colors : s.LightColors with { },
            Dark = s.AppliedPaletteVariant == ClockTheme.VariantLight ? s.DarkColors with { } : colors,
            WallpaperFile = s.BackgroundImageFile,
            ClockFontSize = s.ClockFontSize,
            FlipClockEnabled = s.FlipClockEnabled,
            CourseInfoFontSize = s.CourseInfoFontSize,
            CountFontSize = s.CountFontSize,
            ClockPositionPercent = s.ClockPositionPercent,
            VolumePositionPercent = s.VolumePositionPercent,
            CourseInfoBetweenClockAndMeter = s.CourseInfoBetweenClockAndMeter,
            CourseInfoPositionPercent = s.CourseInfoPositionPercent,
            VisibleWidthPercent = s.VisibleWidthPercent,
            DisplayRegion = s.DisplayRegion,
            ShowCiMainWindow = s.ShowCiMainWindow,
            ShowBellTime = s.ShowBellTime,
            TimetableStart = s.TimetableStart,
            TimetableEnd = s.TimetableEnd,
            DateDisplayMode = s.DateDisplayMode,
            ShowAlertsReminder = s.ShowAlertsReminder,
            ShowCameraReminder = s.ShowCameraReminder,
            CameraAlertFontSize = s.CameraAlertFontSize,
            ShowEarthquakeReminder = s.ShowEarthquakeReminder,
            CoolingAlertThreshold = s.CoolingAlertThreshold,
            SkipFirst3Min = s.SkipFirst3Min,
            SkipFirstMinutes = s.SkipFirstMinutes,
            NoisySustainSeconds = s.NoisySustainSeconds,
            NoisyContinuousSeconds = s.NoisyContinuousSeconds,
            NoisyWindowRequiredSeconds = s.NoisyWindowRequiredSeconds,
            FallWindowSeconds = s.FallWindowSeconds,
            SamplingIntervalSeconds = s.SamplingIntervalSeconds,
            NoiseAlgorithmVersion = s.NoiseAlgorithmVersion,
            BackgroundImageStretch = s.BackgroundImageStretch,
            GlassOpacity = s.GlassOpacity,
            GlassBlurRadius = s.GlassBlurRadius,
            GlassRefraction = s.GlassRefraction,
            GlassFrost = s.GlassFrost,
            FeishuNotifyNoise = s.FeishuNotifyNoise,
            FeishuNotifyNormal = s.FeishuNotifyNormal,
            FeishuLessonSummary = s.FeishuLessonSummary,
            FeishuNotifyEnterExit = s.FeishuNotifyEnterExit,
        };
    }

    internal void Apply(PluginSettings s)
    {
        if (WallpaperFile != null && s.BackgroundImageFile != WallpaperFile) s.BackgroundImageFile = WallpaperFile;
        if (Light != null && Dark != null)
        {
            s.LightColors = Light with { };
            s.DarkColors = Dark with { };
            var c = s.AppliedPaletteVariant == ClockTheme.VariantLight ? Light : Dark;
            if (s.BackgroundColor != c.Background) s.BackgroundColor = c.Background;
            if (s.FontColor != c.Font) s.FontColor = c.Font;
            if (s.CourseInfoColor != c.CourseInfo) s.CourseInfoColor = c.CourseInfo;
            if (s.NoiseTitleColor != c.NoiseTitle) s.NoiseTitleColor = c.NoiseTitle;
            if (s.ProgressColor != c.Progress) s.ProgressColor = c.Progress;
            if (s.RainColor != c.Rain) s.RainColor = c.Rain;
        }
        if (s.ClockFontSize != ClockFontSize) s.ClockFontSize = ClockFontSize;
        if (s.FlipClockEnabled != FlipClockEnabled) s.FlipClockEnabled = FlipClockEnabled;
        if (s.CourseInfoFontSize != CourseInfoFontSize) s.CourseInfoFontSize = CourseInfoFontSize;
        if (s.CountFontSize != CountFontSize) s.CountFontSize = CountFontSize;
        if (s.ClockPositionPercent != ClockPositionPercent) s.ClockPositionPercent = ClockPositionPercent;
        if (s.VolumePositionPercent != VolumePositionPercent) s.VolumePositionPercent = VolumePositionPercent;
        if (s.CourseInfoBetweenClockAndMeter != CourseInfoBetweenClockAndMeter) s.CourseInfoBetweenClockAndMeter = CourseInfoBetweenClockAndMeter;
        if (s.CourseInfoPositionPercent != CourseInfoPositionPercent) s.CourseInfoPositionPercent = CourseInfoPositionPercent;
        if (s.VisibleWidthPercent != VisibleWidthPercent) s.VisibleWidthPercent = VisibleWidthPercent;
        if (s.DisplayRegion != DisplayRegion) s.DisplayRegion = DisplayRegion;
        if (s.ShowCiMainWindow != ShowCiMainWindow) s.ShowCiMainWindow = ShowCiMainWindow;
        if (s.ShowBellTime != ShowBellTime) s.ShowBellTime = ShowBellTime;
        if (s.TimetableStart != TimetableStart) s.TimetableStart = TimetableStart;
        if (s.TimetableEnd != TimetableEnd) s.TimetableEnd = TimetableEnd;
        if (s.DateDisplayMode != DateDisplayMode) s.DateDisplayMode = DateDisplayMode;
        if (s.ShowAlertsReminder != ShowAlertsReminder) s.ShowAlertsReminder = ShowAlertsReminder;
        if (s.ShowCameraReminder != ShowCameraReminder) s.ShowCameraReminder = ShowCameraReminder;
        if (s.CameraAlertFontSize != CameraAlertFontSize) s.CameraAlertFontSize = CameraAlertFontSize;
        if (s.ShowEarthquakeReminder != ShowEarthquakeReminder) s.ShowEarthquakeReminder = ShowEarthquakeReminder;
        if (s.CoolingAlertThreshold != CoolingAlertThreshold) s.CoolingAlertThreshold = CoolingAlertThreshold;
        if (s.SkipFirst3Min != SkipFirst3Min) s.SkipFirst3Min = SkipFirst3Min;
        if (s.SkipFirstMinutes != SkipFirstMinutes) s.SkipFirstMinutes = SkipFirstMinutes;
        if (s.NoisySustainSeconds != NoisySustainSeconds) s.NoisySustainSeconds = NoisySustainSeconds;
        if (s.NoisyContinuousSeconds != NoisyContinuousSeconds) s.NoisyContinuousSeconds = NoisyContinuousSeconds;
        if (s.NoisyWindowRequiredSeconds != NoisyWindowRequiredSeconds) s.NoisyWindowRequiredSeconds = NoisyWindowRequiredSeconds;
        if (s.FallWindowSeconds != FallWindowSeconds) s.FallWindowSeconds = FallWindowSeconds;
        if (s.SamplingIntervalSeconds != SamplingIntervalSeconds) s.SamplingIntervalSeconds = SamplingIntervalSeconds;
        if (s.NoiseAlgorithmVersion != NoiseAlgorithmVersion) s.NoiseAlgorithmVersion = NoiseAlgorithmVersion;
        if (s.BackgroundImageStretch != BackgroundImageStretch) s.BackgroundImageStretch = BackgroundImageStretch;
        if (s.GlassOpacity != GlassOpacity) s.GlassOpacity = GlassOpacity;
        if (s.GlassBlurRadius != GlassBlurRadius) s.GlassBlurRadius = GlassBlurRadius;
        if (s.GlassRefraction != GlassRefraction) s.GlassRefraction = GlassRefraction;
        if (s.GlassFrost != GlassFrost) s.GlassFrost = GlassFrost;
        if (s.FeishuNotifyNoise != FeishuNotifyNoise) s.FeishuNotifyNoise = FeishuNotifyNoise;
        if (s.FeishuNotifyNormal != FeishuNotifyNormal) s.FeishuNotifyNormal = FeishuNotifyNormal;
        if (s.FeishuLessonSummary != FeishuLessonSummary) s.FeishuLessonSummary = FeishuLessonSummary;
        if (s.FeishuNotifyEnterExit != FeishuNotifyEnterExit) s.FeishuNotifyEnterExit = FeishuNotifyEnterExit;
    }
}
