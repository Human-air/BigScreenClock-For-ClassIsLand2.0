namespace EveningSelfStudyClock.Models;

public enum ClockScene { Original, Nap, Study }

// 场景只保存与课堂有关的选项。壁纸文件、设备、密码和推送地址始终由全局设置管理。
public sealed record SceneProfile(
    int Brightness, bool Meter, bool Counter, bool Recording, bool Course, bool AutoTimetable,
    bool Reminders, bool Weather, bool Rain, bool Countdown, bool Text, bool Solar, bool Cooling,
    int Theme, bool Wallpaper, int WallpaperTheme, int Glass, double Dim,
    double Quiet, double Good, double Normal, double Noisy)
{
    internal static SceneProfile Capture(PluginSettings s) => new(
        s.ClockBrightness, s.ShowDecibelMeter, s.ShowNoisyCounter, s.RecordingEnabled, s.ShowCourseInfo, s.AutoShowTimetable,
        s.ShowReminderPanel, s.ShowWeatherReminder, s.ShowRainReminder, s.ShowCountdownReminder,
        s.ShowTextReminder, s.ShowSolarTermReminder, s.ShowCoolingReminder,
        s.ThemeMode, s.BackgroundEnabled, s.BackgroundThemeMode, s.GlassMode, s.BackgroundDim,
        s.DecibelQuietThreshold, s.DecibelGoodThreshold, s.DecibelNormalThreshold, s.DecibelNoisyThreshold);

    internal SceneProfile NapDefaults() => this with
    {
        Brightness = 55, Meter = true, Recording = false, Course = false, AutoTimetable = false,
        Weather = false, Rain = false, Countdown = false, Text = false, Solar = false, Cooling = false,
        Theme = (int)ClockThemeMode.Dark, Wallpaper = false,
        Quiet = Stricter(Quiet), Good = Stricter(Good), Normal = Stricter(Normal), Noisy = Stricter(Noisy)
    };

    private static double Stricter(double threshold) => Math.Max(.001, Math.Round(threshold * .8, 4));

    internal void Apply(PluginSettings s)
    {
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

    internal static void Switch(PluginSettings settings, ClockScene target)
    {
        var state = settings.Scenes;
        if (target == state.Active || !Enum.IsDefined(target)) return;
        // 连续切换场景仍从最初配置取值，避免反复下调午休阈值。
        var baseline = state.Original ?? SceneProfile.Capture(settings);
        var profile = target switch
        {
            ClockScene.Nap => state.Nap ?? baseline.NapDefaults(),
            ClockScene.Study => state.Study ?? baseline with { Brightness = 100, Meter = true, Course = true, Counter = true, Recording = true },
            _ => baseline
        };
        settings.ApplyingScene = true;
        try { profile.Apply(settings); }
        finally { settings.ApplyingScene = false; }
        settings.Scenes = state with { Active = target, Original = target == ClockScene.Original ? null : baseline };
    }
}
