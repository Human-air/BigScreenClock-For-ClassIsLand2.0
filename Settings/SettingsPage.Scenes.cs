using Avalonia.Controls;
using Avalonia.Interactivity;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    public bool SceneControlsLocked => IsAppearanceLocked || IsRecordParamsLocked || IsShowSwitchesLocked;
    public bool SceneActive => _settings.ActiveScene != ClockScene.Original;
    public string CurrentSceneName => _settings.ActiveScene switch
    {
        ClockScene.Nap => "午休",
        ClockScene.Study => "晚自习",
        _ => "原设置"
    };

    public string BackgroundStatus
    {
        get
        {
            if (!_settings.BackgroundEnabled) return "默认纯色";
            if (BackgroundImageStore.ResolvePath(_settings.BackgroundImageFile) == null)
                return "纯色背景（未找到背景图片）";
            var runtime = _settings.RuntimeGlassAppearance;
            var mode = (GlassMode)(runtime.Mode ?? _settings.GlassMode);
            var prefix = runtime.Mode == null ? "自定义背景 · 设定" : "自定义背景 · 当前";
            return $"{prefix}玻璃档位为{GlassModeNames.Name(mode)}" + (runtime.Reduced ? "（清晰度已降低）" : "");
        }
    }

    public int ClockBrightness
    {
        get => _settings.ClockBrightness;
        set => _settings.ClockBrightness = value;
    }
    public string ClockBrightnessText => $"{ClockBrightness}%";

    public bool RecordingEnabled
    {
        get => _settings.RecordingEnabled;
        set => _settings.RecordingEnabled = value;
    }

    public bool GlassAvailable => _settings.BackgroundEnabled &&
        BackgroundImageStore.ResolvePath(_settings.BackgroundImageFile) != null;

    private void OpenAppearance(object? sender, RoutedEventArgs e)
    {
        IsBackgroundSectionExpanded = true;
        JumpToSetting(AppearanceCategory, BackgroundOptions);
    }

    private void SelectScene(object? sender, RoutedEventArgs e)
    {
        if (SceneControlsLocked || sender is not Button { Tag: string tag } ||
            !Enum.TryParse<ClockScene>(tag, out var scene)) return;
        ClockScenes.Switch(_settings, scene);
    }

    private void SaveScene(object? sender, RoutedEventArgs e)
    {
        if (SceneControlsLocked || sender is not Button { Tag: string tag }) return;
        var profile = SceneProfile.Capture(_settings);
        var scenes = _settings.Scenes;
        _settings.Scenes = tag == "Nap" ? scenes with { Nap = profile } : scenes with { Study = profile };
        SceneFeedback.Text = tag == "Nap" ? "已保存为午休场景" : "已保存为晚自习场景";
    }

    private void RefreshSceneControls()
    {
        SceneFeedback.Text = "";
        OnPropertyChanged(nameof(CurrentSceneName));
        OnPropertyChanged(nameof(SceneActive));
        OnPropertyChanged(nameof(GlassAvailable));
        OnPropertyChanged(nameof(BackgroundStatus));
    }

    private void RefreshAfterSceneChange()
    {
        EndCalibration();
        NotifyThresholdsChanged();
        NotifyGlassAppearance();
        NotifyAllColorsChanged();
        foreach (var property in new[]
        {
            nameof(ShowCourseInfo), nameof(ShowNoisyCounter), nameof(ShowDecibelMeter),
            nameof(ShowReminderPanel), nameof(ShowWeatherReminder), nameof(ShowTextReminder),
            nameof(ShowRainReminder), nameof(ShowCountdownReminder), nameof(ShowCoolingReminder),
            nameof(ShowSolarTermReminder), nameof(BackgroundEnabled), nameof(BackgroundSectionOpacity),
            nameof(IsAppearanceThemeEnabled), nameof(ThemeModeIndex), nameof(BackgroundThemeModeIndex),
            nameof(BackgroundDim), nameof(BackgroundDimText)
        }) OnPropertyChanged(property);
    }

    // 自动化不借用设置页的临时解锁状态。
    internal static bool SceneAutomationLocked(PluginSettings settings)
    {
        const SettingsSection sections = SettingsSection.Appearance | SettingsSection.ShowSwitches | SettingsSection.RecordParams;
        return ((SettingsSection)settings.ProtectedSections & sections) != 0 &&
               (SettingsPassword.IsSet(settings.SettingsPasswordHash) ||
                settings.LockWithManagementPassword && ComputeNeedsManagementPassword());
    }
}
