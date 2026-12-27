using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Timers;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Abstractions.Services.Management;
using ClassIsland.Shared;
using ClassIsland.Shared.Enums;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Enums.SettingsWindow;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.NoiseDetection;
using EveningSelfStudyClock.Services;
using EveningSelfStudyClock.ViewModels;
using EveningSelfStudyClock.Views;
using Microsoft.Extensions.DependencyInjection;

namespace EveningSelfStudyClock.Settings;

[SettingsPageInfo("com.bigscreen.clock.settings", "大屏时钟", SettingsPageCategory.External)]
// 全宽页：不加这个，CI 会把页面标题限制在 960 宽并居中，窗口一变大标题就往中间跑，
// 和下面铺满的设置卡片对不齐。加了这个标题固定靠左（左距与卡片一致），缩放窗口不再移动。
[FullWidthPage]
public partial class SettingsPage : SettingsPageBase, INotifyPropertyChanged
{
    private readonly PluginSettings _settings;
    private List<string> _allCourseNames = new();

    public ObservableCollection<CourseSelectionItem> SelectedCourses { get; } = new();

    /// <summary>
    /// 右栏「更新说明」：打开设置页时从 GitHub 拉。拉不到就整块不显示（见 <see cref="ReleaseNotesCatalog"/>）。
    /// 只展开当前运行的这一版；往期版本连版本号一起收在「往期版本」里，每次打开都默认折叠。
    /// </summary>
    public ReleaseNote? CurrentRelease { get; private set; }

    public ObservableCollection<ReleaseNote> PastReleases { get; } = new();

    public bool HasReleaseNotes => CurrentRelease is not null;

    public bool HasPastReleases => PastReleases.Count > 0;

    public string PastReleasesHeader => $"往期版本（{PastReleases.Count}）";

    /// <summary>
    /// 打开设置页时在后台拉 GitHub 上的更新说明。拉不到（没网 / 被墙 / 限流）就不显示整块内容，
    /// 不用内嵌快照兜底——插件市场本身就在 GitHub 上，连不上 GitHub 的机器也装不了这个插件。
    /// </summary>
    private async Task RefreshReleaseNotesAsync()
    {
        // 拉到这一版的说明就落盘，以后重开设置页、重启程序都不再请求；没拉到则每次启动试一次
        var cachePath = Plugin.ConfigFolder is { } folder
            ? Path.Combine(folder, "release-notes.json")
            : null;
        var notes = await ReleaseNotesCatalog.FetchFromGitHubAsync(cachePath, PluginVersion.Current);
        if (notes is null || notes.Count == 0) return;

        var current = ReleaseNotesCatalog.FindCurrent(notes, PluginVersion.Current);
        if (current is null) return;

        CurrentRelease = current;

        PastReleases.Clear();
        foreach (var note in notes)
            if (!ReferenceEquals(note, current))
                PastReleases.Add(note);

        OnPropertyChanged(nameof(CurrentRelease));
        OnPropertyChanged(nameof(HasReleaseNotes));
        OnPropertyChanged(nameof(HasPastReleases));
        OnPropertyChanged(nameof(PastReleasesHeader));
        OnPropertyChanged(nameof(ShowReleaseNotesPanel));
        OnPropertyChanged(nameof(ShowSatisfactionPrompt));
    }

    /// <summary>「在 GitHub 查看」：用系统默认浏览器打开该版本的发布页。</summary>
    private void ReleaseLink_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url } || url.Length == 0) return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    /// <summary>
    /// 嵌入模式：这份页面被塞进大屏里的快速设置面板，不是 CI 设置窗口里的那一页。
    /// 右栏预览要藏掉（大屏就在后面，看真的比看缩略图强），也不该在这里弹信、拉更新说明。
    /// </summary>
    public bool Embedded { get; }
    private readonly ClockSurface? _previewSurface;

    internal double ScrollPosition
    {
        get => SettingsScroll.Offset.Y;
        set => SettingsScroll.Offset = new Vector(SettingsScroll.Offset.X, value);
    }

    public SettingsPage() : this(embedded: false) { }

    /// <param name="embedded">true = 大屏里的快速设置面板。</param>
    public SettingsPage(bool embedded)
    {
        InitializeComponent();
        Embedded = embedded;
        SetupNavigation();
        IndexSettingLabels();
        _settings = Plugin.Settings!;
        _earthquakePluginAvailable = CheckEarthquakePlugin();
        _earthquakeCheck.Tick += RefreshEarthquakeAvailability;
        try { _clockViewModel = Plugin.ServiceProvider?.GetService<FullScreenClockViewModel>(); } catch { }
        if (!Embedded)
        {
            _previewSurface = new ClockSurface
            {
                IsPreview = true,
                IsHitTestVisible = false,
                BackdropCornerRadius = new CornerRadius(12),
                DataContext = _clockViewModel,
            };
            PreviewHost.Children.Add(_previewSurface);
        }

        // 这几项订阅的都是**页面外面**的对象（设置、ViewModel），页面一收起就必须摘掉：
        // CI 每打开一次设置页都可能新建一个页面，不摘的话旧页面永远活着，还接着干 UI 活。
        Loaded += (_, _) =>
        {
            RefreshEarthquakeAvailability(null, EventArgs.Empty);
            _earthquakeCheck.Start();
            _previewSurface?.ResumeVisualWork();
            HookPositionLimits();
            HookLayoutSliders();
            SubscribeSharedEvents();
            if (ShowCameraReminder && CameraDevices.Count == 0) _ = LoadCameraDevicesAsync();
            if (!Embedded)
            {
                // 先弹「致用户的一封信」，关掉后再弹算法选择；信已「不再显示」就直接弹算法
                // 提示位（信 / 选算法 / 满意度）由绑定控制，不需要在这里弹模态窗
                PastReleasesExpander.IsExpanded = false;   // 每次打开都从一个默认折叠的状态开始
                _ = RefreshReleaseNotesAsync();
            }
        };
        Unloaded += (_, _) =>
        {
            EndCalibration();
            _earthquakeCheck.Stop();
            _previewSurface?.SuspendVisualWork();
            UnhookPositionLimits();
            StopLayoutAdjust();
            UnsubscribeSharedEvents();
            _settingsUnlocked = false;
            NewPassword = ConfirmPassword = "";
            PasswordActionStatus = "";
        };

        if (Embedded) ApplyEmbeddedLayout();

        DataContext = this;

        // 预览按当前生效主题呈现：跟随档下 CI 的亮暗就是这里的亮暗
        ClockThemeApplier.Apply(_settings, CiIsDark);
        ApplyThemeFromSettings();
        // 上面这一步刚换过颜色，而 DataContext 早一步就赋好了、绑定已经按旧颜色求过一次值：
        // 不在这里补通知，几个色块会停在切换前那套颜色上（色块与右边 hex 对不上）
        NotifyAllColorsChanged();

        LoadAllCourseNames();
        RestoreSelectedCourses();
        if (!Embedded) StartPreviewSync();

        // CI 主题在明亮/黑暗间切换（跟随档）→ 重新套色，预览跟着变
        ActualThemeVariantChanged += (_, _) => ApplyThemeFromSettings();
    }

    /// <summary>嵌入大屏时把右栏整列收掉：预览框、更新说明在这里没意义，也省一次布局。</summary>
    private void ApplyEmbeddedLayout()
    {
        RootGrid.ColumnDefinitions[1].Width = new GridLength(0);
        PreviewPanel.IsVisible = false;
        // 隐藏并不等于离开视觉树：快速设置无需另一份预览，直接摘掉右栏内容。
        PreviewPanel.Children.Clear();
    }

    /// <summary>
    /// 右栏提示位：一封信、选计数算法、V3 满 30 天的满意度三选一，谁先来谁占，
    /// 更新说明永远在它下面单独一行，不会被盖住。
    /// </summary>
    public bool ShowLetterPrompt => !Embedded && !_settings.LetterDismissed;

    public bool ShowAlgorithmPrompt =>
        !Embedded
        && !ShowLetterPrompt
        && !IsRecordParamsLocked
        && !_settings.AlgorithmChoicePrompted
        && AlgorithmChoiceReporter.IsCollectionOpen;

    /// <summary>只有开了「上传我的选择」才问满意度：没开就没有可反馈的去处。</summary>
    public bool ShowSatisfactionPrompt =>
        !Embedded
        && !ShowLetterPrompt
        && !ShowAlgorithmPrompt
        && _settings.ShareAlgorithmChoice
        && SatisfactionPrompt.ShouldShow(_settings, DateTimeOffset.UtcNow);

    public bool ShowPromptPanel => ShowLetterPrompt || ShowAlgorithmPrompt || ShowSatisfactionPrompt;

    /// <summary>更新说明：提示位在上面单独一行，这里始终显示（有内容的话）。</summary>
    public bool ShowReleaseNotesPanel => HasReleaseNotes;

    /// <summary>「不再显示这封信」：勾了再关，以后就不再占这个位置。</summary>
    public bool LetterDontShowAgain { get; set; }

    /// <summary>选算法卡片上的两个单选。</summary>
    public bool AlgorithmChoiceIsV3
    {
        get => _settings.NoiseAlgorithmVersion != 2;
        set { if (value) SetAlgorithmChoice(3); }
    }

    public bool AlgorithmChoiceIsV2
    {
        get => _settings.NoiseAlgorithmVersion == 2;
        set { if (value) SetAlgorithmChoice(2); }
    }

    public bool AlgorithmShareChecked
    {
        get => ShareAlgorithmChoice;
        set => ShareAlgorithmChoice = value;
    }

    private void SetAlgorithmChoice(int version)
    {
        if (IsRecordParamsLocked || _settings.NoiseAlgorithmVersion == version) return;
        _settings.NoiseAlgorithmVersion = version;
        if (version == 3 && string.IsNullOrEmpty(_settings.V3ChosenAtUtc))
            _settings.V3ChosenAtUtc = DateTimeOffset.UtcNow.ToString("O");
        else if (version == 2)
            _settings.V3ChosenAtUtc = "";
        AlgorithmChoiceReporter.TrySend(_settings);
    }

    private void LetterDismiss_Click(object? sender, RoutedEventArgs e)
    {
        if (LetterDontShowAgain) _settings.LetterDismissed = true;
        Plugin.SaveSettings();
        NotifyPromptPanel();
    }

    private void AlgorithmConfirm_Click(object? sender, RoutedEventArgs e)
    {
        if (IsRecordParamsLocked) return;
        _settings.AlgorithmUploadConsent ??= false;
        _settings.AlgorithmChoicePrompted = true;
        Plugin.SaveSettings();
        AlgorithmChoiceReporter.TrySend(_settings);
        NotifyPromptPanel();
    }

    private void NotifyPromptPanel()
    {
        OnPropertyChanged(nameof(ShowLetterPrompt));
        OnPropertyChanged(nameof(ShowAlgorithmPrompt));
        OnPropertyChanged(nameof(ShowSatisfactionPrompt));
        OnPropertyChanged(nameof(ShowPromptPanel));
        OnPropertyChanged(nameof(ShowReleaseNotesPanel));
    }

    /// <summary>
    /// 挂 / 摘「页面外面那些对象」的订阅。配对调用的地方在 Loaded / Unloaded 里。
    /// 先减后加，免得 CI 复用页面时（Loaded 来了两遍）叠成两份。
    /// </summary>
    private void SubscribeSharedEvents()
    {
        _settings.PropertyChanged -= OnSettingsPropertyChanged;
        _settings.PropertyChanged += OnSettingsPropertyChanged;
        NotifyGlassAppearance();
        RaiseLockStateChanged();
        NotifyAlgorithmSettings();
    }

    private void NotifyAlgorithmSettings()
    {
        OnPropertyChanged(nameof(AlgorithmChoiceIsV3));
        OnPropertyChanged(nameof(AlgorithmChoiceIsV2));
        OnPropertyChanged(nameof(NoiseAlgorithmVersionIndex));
        OnPropertyChanged(nameof(IsNoiseAlgorithmV3));
        OnPropertyChanged(nameof(RecordRulesHeader));
        OnPropertyChanged(nameof(NoisyPromotionRuleText));
        OnPropertyChanged(nameof(ShareAlgorithmChoice));
        OnPropertyChanged(nameof(AlgorithmShareChecked));
        OnPropertyChanged(nameof(IsCollectionOpen));
        NotifyPromptPanel();
    }

    private void UnsubscribeSharedEvents()
    {
        _settings.PropertyChanged -= OnSettingsPropertyChanged;
        // 页面都收起来了，没必要再为「设置变了」去刷新看不见的预览
        _previewSyncTimer?.Stop();
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PluginSettings.Scenes)) RefreshSceneControls();
        if (e.PropertyName is nameof(PluginSettings.BackgroundEnabled) or nameof(PluginSettings.BackgroundImageFile))
        {
            OnPropertyChanged(nameof(BackgroundStatus));
            OnPropertyChanged(nameof(GlassAvailable));
        }
        if (e.PropertyName == nameof(PluginSettings.ClockBrightness))
        {
            OnPropertyChanged(nameof(ClockBrightness));
            OnPropertyChanged(nameof(ClockBrightnessText));
        }
        if (e.PropertyName == nameof(PluginSettings.RecordingEnabled))
            OnPropertyChanged(nameof(RecordingEnabled));
        if (e.PropertyName == nameof(PluginSettings.ActiveScene)) RefreshAfterSceneChange();
        // 时钟/音量条的位置会被大屏那边按限位改写（写回实际位置），滑块要跟着动
        if (e.PropertyName is nameof(PluginSettings.ClockPositionPercent))
        {
            OnPropertyChanged(nameof(ClockPositionPercent));
            OnPropertyChanged(nameof(ClockPositionPercentText));
        }
        else if (e.PropertyName is nameof(PluginSettings.VolumePositionPercent))
        {
            OnPropertyChanged(nameof(VolumePositionPercent));
            OnPropertyChanged(nameof(VolumePositionPercentText));
        }
        else if (e.PropertyName is nameof(PluginSettings.InterfaceAnimations))
            OnPropertyChanged(nameof(InterfaceAnimations));
        else if (e.PropertyName is nameof(PluginSettings.ShowCiMainWindow))
            OnPropertyChanged(nameof(ShowCiMainWindow));
        else if (e.PropertyName is nameof(PluginSettings.CourseInfoBetweenClockAndMeter))
        {
            OnPropertyChanged(nameof(CourseInfoBetweenClockAndMeter));
            OnPropertyChanged(nameof(CanAdjustCourseInfoPosition));
        }
        else if (e.PropertyName is nameof(PluginSettings.ShowCourseInfo))
        {
            OnPropertyChanged(nameof(CanAdjustCourseInfoPosition));
        }
        else if (e.PropertyName is nameof(PluginSettings.CourseInfoPositionPercent))
        {
            OnPropertyChanged(nameof(CourseInfoPositionPercent));
            OnPropertyChanged(nameof(CourseInfoPositionPercentText));
        }
        else if (e.PropertyName is nameof(PluginSettings.RuntimeGlassAppearance) or nameof(PluginSettings.GlassMode))
        {
            NotifyGlassAppearance();
            if (e.PropertyName == nameof(PluginSettings.RuntimeGlassAppearance)) return;
        }
        else if (e.PropertyName is nameof(PluginSettings.NoisyContinuousSeconds) or nameof(PluginSettings.NoisyWindowRequiredSeconds))
        {
            OnPropertyChanged(e.PropertyName);
            OnPropertyChanged(nameof(NoisyContinuousSecondsText));
            OnPropertyChanged(nameof(NoisyWindowRequiredSecondsText));
            OnPropertyChanged(nameof(NoisyPromotionRuleText));
            return;
        }
        else if (e.PropertyName is nameof(PluginSettings.NoiseAlgorithmVersion) or nameof(PluginSettings.ShareAlgorithmChoice)
            or nameof(PluginSettings.AlgorithmChoicePrompted) or nameof(PluginSettings.Satisfaction) or nameof(PluginSettings.V3ChosenAtUtc))
        {
            NotifyAlgorithmSettings();
            return;
        }
        else if (e.PropertyName is nameof(PluginSettings.SettingsPasswordHash) or nameof(PluginSettings.SettingsPasswordSalt)
            or nameof(PluginSettings.ProtectedSections) or nameof(PluginSettings.LockWithManagementPassword)
            or nameof(PluginSettings.ManagementPasswordLevel))
        {
            if (e.PropertyName is nameof(PluginSettings.SettingsPasswordHash) or nameof(PluginSettings.SettingsPasswordSalt))
                _settingsUnlocked = false;
            RaiseLockStateChanged();
            RaiseProtectChanged();
            OnPropertyChanged(nameof(LockWithManagementPassword));
            OnPropertyChanged(nameof(ManagementPasswordLevelIndex));
            return;
        }
        else if (e.PropertyName is nameof(PluginSettings.AutoGlassRecovery))
            OnPropertyChanged(nameof(AutoGlassRecovery));
        else if (e.PropertyName is nameof(PluginSettings.AutoGlassFallback))
            OnPropertyChanged(nameof(AutoGlassFallback));
        else if (e.PropertyName is nameof(PluginSettings.DisplayRegion) or nameof(PluginSettings.VisibleWidthPercent))
        {
            // 大屏三击切换半屏/全屏时直接改设置，设置页这边要跟着刷新下拉框和宽度
            OnPropertyChanged(nameof(DisplayRegionIndex));
            OnPropertyChanged(nameof(VisibleWidthPercent));
            OnPropertyChanged(nameof(VisibleWidthPercentText));
            OnPropertyChanged(nameof(IsHalfScreen));
            OnPropertyChanged(nameof(IsFullScreen));
        }

        else if (e.PropertyName is nameof(PluginSettings.ShowEarthquakeReminder))
            OnPropertyChanged(nameof(ShowEarthquakeReminder));
        else if (e.PropertyName is nameof(PluginSettings.FlipClockEnabled))
        {
            // 掉帧降级会自动把翻页时钟切回单行（SwitchToClassicClock 改的就是这个设置），复选框要跟着变
            OnPropertyChanged(nameof(FlipClockEnabled));
        }
        else if (e.PropertyName is nameof(PluginSettings.DateDisplayMode))
        {
            OnPropertyChanged(nameof(DateDisplayModeIndex));
        }
        else if (e.PropertyName is nameof(PluginSettings.BackgroundColor) or nameof(PluginSettings.FontColor)
            or nameof(PluginSettings.ProgressColor) or nameof(PluginSettings.CourseInfoColor)
            or nameof(PluginSettings.NoiseTitleColor))
        {
            // 主题跟随 / 背景明暗切换时 ClockThemeApplier 会自动重写这些颜色，颜色选择器要跟着变
            NotifyThemeColors(e.PropertyName!);
        }

        SchedulePreviewSync();
    }

    /// <summary>把某个被自动重写的主题颜色同步到设置页的颜色选择器（值/画刷/hex 三个绑定一起通知）。</summary>
    private void NotifyThemeColors(string propertyName)
    {
        switch (propertyName)
        {
            case nameof(PluginSettings.BackgroundColor):
                OnPropertyChanged(nameof(BackgroundColorValue));
                OnPropertyChanged(nameof(BackgroundColorBrush));
                OnPropertyChanged(nameof(BackgroundColorHex));
                break;
            case nameof(PluginSettings.FontColor):
                OnPropertyChanged(nameof(FontColorValue));
                OnPropertyChanged(nameof(FontColorBrush));
                OnPropertyChanged(nameof(FontColorHex));
                break;
            case nameof(PluginSettings.ProgressColor):
                OnPropertyChanged(nameof(ProgressColorValue));
                OnPropertyChanged(nameof(ProgressColorBrush));
                OnPropertyChanged(nameof(ProgressColorHex));
                break;
            case nameof(PluginSettings.CourseInfoColor):
                OnPropertyChanged(nameof(CourseInfoColorValue));
                OnPropertyChanged(nameof(CourseInfoColorBrush));
                OnPropertyChanged(nameof(CourseInfoColorHex));
                break;
            case nameof(PluginSettings.NoiseTitleColor):
                OnPropertyChanged(nameof(NoiseTitleColorValue));
                OnPropertyChanged(nameof(NoiseTitleColorBrush));
                OnPropertyChanged(nameof(NoiseTitleColorHex));
                break;
        }
    }

    // ===== 右栏的实时预览 =====
    //
    // 预览放的是大屏那面墙本身（ClockSurface），只是等比缩小塞进预览框 —— 布局、字号、
    // 颜色、时钟与音量条的位置全出自同一份 XAML，不存在「预览一套、大屏另一套」。
    // 尺寸按大屏那块屏幕取，预览框整体缩放，所以看到的就是真实比例的观感。

    /// <summary>预览绑的大屏 ViewModel：与大屏用的是 DI 里的同一个单例，
    /// 所以预览里的数据、颜色、字号就是大屏当时真正会显示的那一套。</summary>

    private Size _previewSize = new(1920, 1080);

    /// <summary>预览用的逻辑宽度（= 大屏那块屏幕的逻辑宽度；全屏窗口的 Bounds 就是这个值）。</summary>
    public double PreviewWidth => _previewSize.Width;

    /// <summary>预览用的逻辑高度。</summary>
    public double PreviewHeight => _previewSize.Height;

    /// <summary>
    /// 按大屏所在显示器的长宽比定预览尺寸。用逻辑尺寸（物理 ÷ 缩放）而不是物理像素：
    /// 大屏窗口的实测宽度就是逻辑值，字号、边距全是按它算的，预览要跟它同一把尺子。
    /// </summary>
    private void UpdatePreviewSize()
    {
        try
        {
            // 大屏是开在 CI 主窗口所在那块屏幕上的，跟着它取，多屏时预览才对得上
            var top = TopLevel.GetTopLevel(this);
            var screens = top?.Screens;
            var screen = screens?.Primary;
            if (top is Window window && screens?.ScreenFromWindow(window) is { } own)
                screen = own;

            if (screen is { } s && s.Bounds.Width > 0 && s.Bounds.Height > 0)
            {
                var scale = s.Scaling > 0 ? s.Scaling : 1.0;
                _previewSize = new Size(s.Bounds.Width / scale, s.Bounds.Height / scale);
            }
        }
        catch
        {
            _previewSize = new Size(1920, 1080);   // 取不到就按最常见的班级大屏来
        }

        OnPropertyChanged(nameof(PreviewWidth));
        OnPropertyChanged(nameof(PreviewHeight));
    }

    /// <summary>
    /// 预览的刷新：尺寸取一次 + 让 ViewModel 把「平时只在进大屏时才同步一次」的那几项
    /// （字号、颜色、音量条/课程信息开关）从设置里重读一遍。
    ///
    /// 防抖 200 毫秒：拖字号/颜色滑块会连着触发很多次，每次都去读组件与天气缓存太浪费；
    /// 通知只在 UI 线程上发，所以这里用 DispatcherTimer 而不是 System.Timers.Timer。
    /// </summary>
    private void StartPreviewSync()
    {
        UpdatePreviewSize();

        _previewSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _previewSyncTimer.Tick += (_, _) =>
        {
            _previewSyncTimer!.Stop();
            _previewSyncing = true;
            try { _clockViewModel?.RefreshForPreview(); }
            finally { _previewSyncing = false; }
        };

        Loaded += (_, _) => UpdatePreviewSize();
        // 设置变化的订阅不在这里挂：它跟着页面的 Loaded/Unloaded 走（见 SubscribeSharedEvents）
        _clockViewModel?.RefreshForPreview();   // 首次进来先把数据填上（没进过大屏时预览也有内容）
    }

    private DispatcherTimer? _previewSyncTimer;

    /// <summary>正在刷新预览。刷新过程本身可能牵动设置（换主题那类），别让它再排一轮、来回刷。</summary>
    private bool _previewSyncing;

    private void SchedulePreviewSync()
    {
        if (_previewSyncing) return;
        if (_previewSyncTimer is not { } timer) return;
        timer.Stop();
        timer.Start();
    }


    // ===== 主题 =====

    // 快速设置本身固定使用深色，跟随主题应读取 ClassIsland 的应用变体。
    private bool CiIsDark => (Embedded ? Application.Current?.ActualThemeVariant : ActualThemeVariant) != ThemeVariant.Light;

    /// <summary>CI 数据目录（data\），插件配置目录往上三级。</summary>
    private string CiDataDir => Path.GetFullPath(Path.Combine(Plugin.ConfigFolder!, "..", "..", ".."));

    /// <summary>外观主题档位：0 = 跟随 ClassIsland，1 = 明亮，2 = 黑暗。背景开关打开时整项失效。</summary>
    public int ThemeModeIndex
    {
        get => _settings.ThemeMode;
        set
        {
            if (_settings.ThemeMode == value) return;
            _settings.ThemeMode = value;
            // 切主题即套用该主题的颜色默认值（之后仍可手动微调），预览立刻跟着变
            ClockThemeApplier.Apply(_settings, CiIsDark);
            OnPropertyChanged(nameof(ThemeModeIndex));
            NotifyAllColorsChanged();
            ApplyThemeFromSettings();
        }
    }

    /// <summary>背景开关打开后，外观里那项「主题」就不起作用了，置灰。</summary>
    public bool IsAppearanceThemeEnabled => !_settings.BackgroundEnabled;

    /// <summary>
    /// 显示区域：0 = 全屏，1 = 左半屏，2 = 右半屏。
    /// 教室推拉黑板会从一侧遮掉一半屏幕，画面收进看得见的那一条里。
    /// </summary>
    public int DisplayRegionIndex
    {
        get => _settings.DisplayRegion;
        set
        {
            if (_settings.DisplayRegion == value) return;
            _settings.DisplayRegion = value;   // 换区域的过渡由 ClockSurface 截旧画面淡出，不再先冻结成白线

            OnPropertyChanged(nameof(DisplayRegionIndex));
            OnPropertyChanged(nameof(IsHalfScreen));
            OnPropertyChanged(nameof(IsFullScreen));
        }
    }

    /// <summary>选了半屏才露出「可见宽度」那根滑块、并把背景填充方式锁成铺满。</summary>
    public bool IsHalfScreen => _settings.DisplayRegion != 0;

    /// <summary>大屏上连点黑屏区（七下）快速切换全屏/半屏。</summary>
    public bool HalfScreenQuickToggle
    {
        get => _settings.HalfScreenQuickToggle;
        set
        {
            if (_settings.HalfScreenQuickToggle == value) return;
            _settings.HalfScreenQuickToggle = value;
            OnPropertyChanged(nameof(HalfScreenQuickToggle));
        }
    }

    /// <summary>全屏时才允许改背景填充方式（半屏固定铺满整屏）。</summary>
    public bool IsFullScreen => _settings.DisplayRegion == 0;

    /// <summary>可见区域宽度占整屏的百分比（30~100）。</summary>
    public double VisibleWidthPercent
    {
        get => _settings.VisibleWidthPercent;
        set
        {
            BeginLayoutAdjust();
            _settings.VisibleWidthPercent = value;
            OnPropertyChanged(nameof(VisibleWidthPercent));
            OnPropertyChanged(nameof(VisibleWidthPercentText));
        }
    }

    public string VisibleWidthPercentText => $"{_settings.VisibleWidthPercent:0}%";

    /// <summary>
    /// 背景总开关：关着一整组背景/玻璃设置都不生效，外观与没有这套功能时逐像素一致。
    /// 默认关闭 —— 升级上来的配置没这个字段，默认开着会在用户没点过任何东西的情况下换掉他的主题。
    /// </summary>
    public bool BackgroundEnabled
    {
        get => _settings.BackgroundEnabled;
        set
        {
            if (_settings.BackgroundEnabled == value) return;
            _settings.BackgroundEnabled = value;
            OnPropertyChanged(nameof(BackgroundEnabled));
            OnPropertyChanged(nameof(IsAppearanceThemeEnabled));
            OnPropertyChanged(nameof(BackgroundSectionOpacity));
            // 打开就把这一组展开，省得再点一下
            if (value) IsBackgroundSectionExpanded = true;
            RefreshThemeFromBackground();
        }
    }

    /// <summary>
    /// 「背景与玻璃」那一组在开关关着时整体压暗用的透明度。
    /// Expander 上的 IsEnabled=false 只会让下拉、按钮这些模板自带禁用态的控件变灰，
    /// 那几行说明文字各自写了 Foreground，不跟着变 —— 只靠 IsEnabled 看着像还能调。
    /// </summary>
    public double BackgroundSectionOpacity => _settings.BackgroundEnabled ? 1.0 : 0.4;

    /// <summary>「背景与玻璃」那一组是不是展开着。默认收起，拨开上面的开关会自动展开。</summary>
    public bool IsBackgroundSectionExpanded
    {
        get => _settings.BackgroundSectionExpanded;
        set
        {
            if (_settings.BackgroundSectionExpanded == value) return;
            _settings.BackgroundSectionExpanded = value;
            OnPropertyChanged(nameof(IsBackgroundSectionExpanded));
        }
    }

    /// <summary>
    /// 背景主题档位：0 = 自动（跟着背景图），1 = 暗底白字，2 = 亮底黑字。
    /// 只在背景开关打开时生效——名字按看到的玻璃和字来叫，免得「黑暗」在亮壁纸上反而调出一屏白字。
    /// </summary>
    public int BackgroundThemeModeIndex
    {
        get => _settings.BackgroundThemeMode;
        set
        {
            if (_settings.BackgroundThemeMode == value) return;
            _settings.BackgroundThemeMode = value;
            OnPropertyChanged(nameof(BackgroundThemeModeIndex));
            RefreshThemeFromBackground();
        }
    }

    /// <summary>
    /// 背景图 / 明暗遮罩变了：「自动」主题档判的就是它俩，可能整批翻主题。
    /// 没翻就只刷新预览（不然拖遮罩滑块时每格都要重读一次字体等无关东西）。
    /// </summary>
    private void RefreshThemeFromBackground()
    {
        if (ClockThemeApplier.Apply(_settings, CiIsDark))
        {
            NotifyAllColorsChanged();
            ApplyThemeFromSettings();   // 里面会再刷一次预览
            return;
        }
        SchedulePreviewSync();
    }

    // ===== 背景图片 =====

    /// <summary>当前背景图的文件名；没选就是空。</summary>
    public string BackgroundImageSummary
        => BackgroundImageStore.ResolvePath(_settings.BackgroundImageFile) is null
            ? "未选择（纯色底）"
            : _settings.BackgroundImageFile;

    public string BackgroundImageHint { get; private set; } = "选中的图片会复制一份到插件配置目录，原图之后挪走也不影响";

    /// <summary>填充方式：0 铺满裁切 / 1 完整显示 / 2 拉伸。</summary>
    public int BackgroundImageStretchIndex
    {
        get => _settings.BackgroundImageStretch;
        set
        {
            if (_settings.BackgroundImageStretch == value) return;
            _settings.BackgroundImageStretch = value;
            OnPropertyChanged(nameof(BackgroundImageStretchIndex));
            SchedulePreviewSync();
        }
    }

    /// <summary>背景明暗：负数把整张背景压暗、正数提亮（0 = 不调），保证背景再花字也读得清。</summary>
    public double BackgroundDim
    {
        get => _settings.BackgroundDim;
        set
        {
            if (Math.Abs(_settings.BackgroundDim - value) < 0.01) return;
            _settings.BackgroundDim = value;
            OnPropertyChanged(nameof(BackgroundDim));
            OnPropertyChanged(nameof(BackgroundDimText));
            RefreshThemeFromBackground();
        }
    }

    public string BackgroundDimText => _settings.BackgroundDim switch
    {
        > 0.5 => $"提亮 {_settings.BackgroundDim:0}%",
        < -0.5 => $"压暗 {-_settings.BackgroundDim:0}%",
        _ => "不调",
    };

    private async void PickBackgroundImage_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择背景图片",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("图片")
                    {
                        Patterns = ["*.jpg", "*.jpeg", "*.png", "*.bmp", "*.webp", "*.gif"],
                    },
                ],
            });

            if (files.Count == 0) return;
            var source = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) return;

            BackgroundImageStore.Replace(source, _settings);
            BackgroundImageHint = $"已复制到插件配置目录：{Path.GetFileName(source)}";
            NotifyBackgroundChanged();
        }
        catch (Exception ex)
        {
            BackgroundImageHint = "选择失败：" + ex.Message;
            OnPropertyChanged(nameof(BackgroundImageHint));
        }
    }

    private void ClearBackgroundImage_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        BackgroundImageStore.Clear(_settings);
        BackgroundImageHint = "已清除，回到纯色底";
        NotifyBackgroundChanged();
    }

    private void NotifyBackgroundChanged()
    {
        OnPropertyChanged(nameof(BackgroundImageSummary));
        OnPropertyChanged(nameof(BackgroundImageHint));
        RefreshThemeFromBackground();   // 「自动」主题档要按新图重判一次
    }

    private bool _exportingDiagnostics;

    private async void ExportSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || TopLevel.GetTopLevel(this) is not { } top) return;
        button.IsEnabled = false;
        try
        {
            if (!SettingsMigration.SupportsVersion(PluginVersion.Current))
                throw new InvalidDataException("请升级到支持设置迁移的插件版本。");

            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出大屏时钟设置",
                SuggestedFileName = "BigScreenClock.Settings.json",
                DefaultExtension = "json"
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            if (IsMigrationLocked) return;
            stream.SetLength(0);
            await SettingsMigration.ExportAsync(stream, _settings);
            SettingsMigrationStatus.Text = "设置已导出。";
        }
        catch (Exception ex)
        {
            SettingsMigrationStatus.Text = ex is InvalidDataException ? ex.Message : "导出失败，请检查目标文件是否可写。";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async void ImportSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || TopLevel.GetTopLevel(this) is not { } top ||
            Plugin.ConfigFolder is not { } folder) return;
        button.IsEnabled = false;
        try
        {
            if (!SettingsMigration.SupportsVersion(PluginVersion.Current))
                throw new InvalidDataException("请升级到支持设置迁移的插件版本。");

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入大屏时钟设置",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON 设置") { Patterns = ["*.json"] }]
            });
            if (files.Count == 0) return;
            await using var stream = await files[0].OpenReadAsync();
            if (IsMigrationLocked) return;
            await SettingsMigration.QueueAsync(stream, folder, _settings);
            SettingsMigrationStatus.Text = "重启 ClassIsland 后应用导入的设置，原设置会自动备份。";
        }
        catch (Exception ex)
        {
            SettingsMigrationStatus.Text = ex is InvalidDataException ? ex.Message : "导入失败，请检查文件格式和设置目录权限。";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async void ExportDiagnostics_Click(object? sender, RoutedEventArgs e)
    {
        if (_exportingDiagnostics || sender is not Button button || TopLevel.GetTopLevel(this) is not { } top) return;

        _exportingDiagnostics = true;
        button.IsEnabled = false;
        DiagnosticsExportStatus.Text = "";
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出大屏时钟诊断",
                SuggestedFileName = $"大屏时钟诊断-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                DefaultExtension = "zip",
                FileTypeChoices = [new FilePickerFileType("ZIP 压缩包") { Patterns = ["*.zip"] }],
                ShowOverwritePrompt = true,
            });
            if (file is null) return;
            using (file)
            {
                var version = PluginVersion.Current;
                var configured = (GlassMode)_settings.GlassMode;
                var automatic = _settings.AutoGlassFallback;
                var recovery = _settings.AutoGlassRecovery;
                var reduced = IsGlassResolutionReduced;
                var enabled = _settings.BackgroundEnabled;
                var region = _settings.DisplayRegion;
                var width = region == 0 ? 100 : _settings.VisibleWidthPercent;
                var path = enabled ? BackgroundImageStore.ResolvePath(_settings.BackgroundImageFile) : null;
                var effective = Plugin.ServiceProvider?.GetService<FullScreenClockViewModel>()?.ActiveGlassMode;
                var bytes = await Task.Run(() =>
                {
                    var size = path is null ? null : ImageHeader.ReadSize(path);
                    var summary = $"""
                        大屏时钟诊断
                        导出时间 = {DateTimeOffset.Now:O}
                        插件版本 = {version}
                        自定义背景启用 = {enabled}
                        原图像素 = {size?.ToString() ?? "未知或未设置"}
                        设置玻璃模式 = {configured}
                        当前玻璃模式 = {effective?.ToString() ?? "大屏未显示"}
                        自动降级启用 = {automatic}
                        自动恢复启用 = {recovery}
                        液态玻璃降低清晰度 = {reduced}
                        显示区域 = {region}（0 全屏，1 左半屏，2 右半屏）
                        可见宽度 = {width}%
                        """;
                    return BackgroundDiagnostics.CreateArchive(summary);
                });
                await using var output = await file.OpenWriteAsync();
                if (output.CanSeek) output.SetLength(0);
                await output.WriteAsync(bytes);
                await output.FlushAsync();
                DiagnosticsExportStatus.Text = $"已保存 {file.Name}";
            }
        }
        catch (Exception ex)
        {
            DiagnosticsExportStatus.Text = $"导出失败（{ex.GetType().Name}），请检查目标文件夹是否可写。";
        }
        finally
        {
            button.IsEnabled = true;
            _exportingDiagnostics = false;
        }
    }

    // ===== 玻璃底 =====

    public bool AutoGlassRecovery
    {
        get => _settings.AutoGlassRecovery;
        set => _settings.AutoGlassRecovery = value;
    }

    public bool AutoGlassFallback
    {
        get => _settings.AutoGlassFallback;
        set => _settings.AutoGlassFallback = value;
    }

    /// <summary>玻璃档：0 关闭 / 1 半透明 / 2 磨砂 / 3 真•高光折射。</summary>
    public int GlassModeIndex
    {
        get => _settings.RuntimeGlassAppearance.Mode ?? _settings.GlassMode;
        set
        {
            if (value is < 0 or > 3 || value == GlassModeIndex) return;
            _settings.GlassMode = value;
            NotifyGlassAppearance();
            SchedulePreviewSync();
        }
    }

    public bool IsGlassResolutionReduced => _settings.RuntimeGlassAppearance.Reduced;

    private void NotifyGlassAppearance()
    {
        OnPropertyChanged(nameof(BackgroundStatus));
        OnPropertyChanged(nameof(GlassModeIndex));
        OnPropertyChanged(nameof(IsOpacityRowVisible));
        OnPropertyChanged(nameof(IsGrainRowVisible));
        OnPropertyChanged(nameof(IsLiquidRowVisible));
        OnPropertyChanged(nameof(IsGlassResolutionReduced));
    }

    // 每档只露自己用得上的旋钮，省得「磨砂颗粒度」和「雾面浓度」摆在一起分不清谁是谁。
    // 唯独「不透明度」三档都露：它管的是玻璃底色压多实，半透明档它就是那层底色本身，
    // 磨砂档是压在糊底图上那层，折射档烘进折射图里 —— 哪一档都用得上，
    // 藏起来只会让人换档以后找不到它。剩下的：磨砂档另加颗粒度；折射档是折射强度 + 雾面浓度。

    public bool IsOpacityRowVisible => GlassModeIndex != (int)GlassMode.Off;
    public bool IsGrainRowVisible => GlassModeIndex == (int)GlassMode.Frosted;
    public bool IsLiquidRowVisible => GlassModeIndex == (int)GlassMode.Liquid;

    /// <summary>折射强度：边缘把背后画面推弯的力度。</summary>
    public double GlassRefraction
    {
        get => _settings.GlassRefraction;
        set
        {
            if (Math.Abs(_settings.GlassRefraction - value) < 0.01) return;
            _settings.GlassRefraction = value;
            OnPropertyChanged(nameof(GlassRefraction));
            OnPropertyChanged(nameof(GlassRefractionText));
            SchedulePreviewSync();
        }
    }

    public string GlassRefractionText => $"{_settings.GlassRefraction:0}";

    /// <summary>雾面浓度：清晰画面里掺多少糊底图，给文字可读性兜底。</summary>
    public double GlassFrost
    {
        get => _settings.GlassFrost;
        set
        {
            if (Math.Abs(_settings.GlassFrost - value) < 0.01) return;
            _settings.GlassFrost = value;
            OnPropertyChanged(nameof(GlassFrost));
            OnPropertyChanged(nameof(GlassFrostText));
            SchedulePreviewSync();
        }
    }

    public string GlassFrostText => $"{_settings.GlassFrost:0}%";

    /// <summary>玻璃浓度：玻璃底色（黑暗主题=黑、明亮主题=白）的不透明度百分比。</summary>
    public double GlassOpacity
    {
        get => _settings.GlassOpacity;
        set
        {
            if (Math.Abs(_settings.GlassOpacity - value) < 0.01) return;
            _settings.GlassOpacity = value;
            OnPropertyChanged(nameof(GlassOpacity));
            OnPropertyChanged(nameof(GlassOpacityText));
            SchedulePreviewSync();
        }
    }

    public string GlassOpacityText => $"{_settings.GlassOpacity:0}%";

    /// <summary>磨砂颗粒度（模糊半径，单位按屏幕像素算）。</summary>
    public double GlassBlurRadius
    {
        get => _settings.GlassBlurRadius;
        set
        {
            if (Math.Abs(_settings.GlassBlurRadius - value) < 0.01) return;
            _settings.GlassBlurRadius = value;
            OnPropertyChanged(nameof(GlassBlurRadius));
            OnPropertyChanged(nameof(GlassBlurRadiusText));
            SchedulePreviewSync();
        }
    }

    public string GlassBlurRadiusText => $"{_settings.GlassBlurRadius:0}";

    /// <summary>
    /// 换主题后设置页这半边要跟着翻（色块、hex），预览那半边由 ClockSurface 自己盯着 ViewModel 走，
    /// 不用在这里另刷一遍。
    /// </summary>
    private void ApplyThemeFromSettings()
    {
        NotifyAllColorsChanged();
        SchedulePreviewSync();
    }

    /// <summary>5 个颜色设置的值/色块/hex 全部重新求值（主题切换、颜色被改写后调用）。</summary>
    private void NotifyAllColorsChanged()
    {
        OnPropertyChanged(nameof(BackgroundColorValue));
        OnPropertyChanged(nameof(BackgroundColorBrush));
        OnPropertyChanged(nameof(BackgroundColorHex));
        OnPropertyChanged(nameof(FontColorValue));
        OnPropertyChanged(nameof(FontColorBrush));
        OnPropertyChanged(nameof(FontColorHex));
        OnPropertyChanged(nameof(ProgressColorValue));
        OnPropertyChanged(nameof(ProgressColorBrush));
        OnPropertyChanged(nameof(ProgressColorHex));
        OnPropertyChanged(nameof(CourseInfoColorValue));
        OnPropertyChanged(nameof(CourseInfoColorBrush));
        OnPropertyChanged(nameof(CourseInfoColorHex));
        OnPropertyChanged(nameof(NoiseTitleColorValue));
        OnPropertyChanged(nameof(NoiseTitleColorBrush));
        OnPropertyChanged(nameof(NoiseTitleColorHex));
    }

    // 滑块绑定需要 double
    public double ClockFontSize
    {
        get => _settings.ClockFontSize;
        set { BeginLayoutAdjust(); _settings.ClockFontSize = (int)value; OnPropertyChanged(nameof(ClockFontSize)); OnPropertyChanged(nameof(ClockFontSizeText)); }
    }

    /// <summary>底部居中的课程信息字号（改完进大屏时钟生效）。</summary>
    public double CourseInfoFontSize
    {
        get => _settings.CourseInfoFontSize;
        set { BeginLayoutAdjust(); _settings.CourseInfoFontSize = (int)value; OnPropertyChanged(nameof(CourseInfoFontSize)); OnPropertyChanged(nameof(CourseInfoFontSizeText)); }
    }

    /// <summary>左下角计数字号（改完进大屏时钟生效）。</summary>
    public double CountFontSize
    {
        get => _settings.CountFontSize;
        set { BeginLayoutAdjust(); _settings.CountFontSize = (int)value; OnPropertyChanged(nameof(CountFontSize)); OnPropertyChanged(nameof(CountFontSizeText)); }
    }

    /// <summary>时钟垂直位置：中心落在主体区高度的百分之几（大屏时钟开着时拖动即时生效）。</summary>
    public double ClockPositionPercent
    {
        get => _settings.ClockPositionPercent;
        set { BeginLayoutAdjust(); _settings.ClockPositionPercent = value; OnPropertyChanged(nameof(ClockPositionPercent)); OnPropertyChanged(nameof(ClockPositionPercentText)); }
    }

    /// <summary>音量条垂直位置：同上。</summary>
    public double VolumePositionPercent
    {
        get => _settings.VolumePositionPercent;
        set { BeginLayoutAdjust(); _settings.VolumePositionPercent = value; OnPropertyChanged(nameof(VolumePositionPercent)); OnPropertyChanged(nameof(VolumePositionPercentText)); }
    }

    // ===== 调位置/字号的「让玻璃歇一会儿」=====
    //
    // 这几个滑块一动，大屏和预览每一帧都要重排；而玻璃那一层每帧要画十二块圆角投影 + 各块折射图 +
    // 整屏清晰图，Skia 每帧出的好几个大中间面排着队释放不掉，内存顶着 CI 的看门狗上限走
    // （现象就是「一调位置大小就闪退」），画面本身也只是一片拖影。
    //
    // 「什么时候把手松开」以前是拿 300 毫秒没有新值来猜的，于是**按住不动停 300 毫秒**就被当成松手、
    // 玻璃按中间态烘了出来，接着手一拖又是错的 —— 用户在大屏上看到的就是「玻璃比文字慢一拍」。
    // 现在按的是真事件：按下置 pin，松开/丢捕获/页面收起清 pin，外加一条兜底轮询。

    private DispatcherTimer? _layoutAdjustTimer;

    /// <summary>手还按在位置/字号滑块的手柄上。</summary>
    private bool _layoutPinned;

    /// <summary>按下去那一下的指针，兜底轮询靠它问「还抓着没」（见 <see cref="IsLayoutPointerBusy"/>）。</summary>
    private IPointer? _layoutPointer;

    private readonly List<Slider> _layoutSliders = new();
    private DispatcherTimer? _layoutPinWatch;

    private void BeginLayoutAdjust()
    {
        _settings.AdjustingLayout = true;
        _layoutAdjustTimer ??= CreateLayoutAdjustTimer();
        _layoutAdjustTimer.Stop();
        _layoutAdjustTimer.Start();
    }

    private DispatcherTimer CreateLayoutAdjustTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            // 手还没松开就什么都不做（也不停表，下一拍再看一眼）
            if (_layoutPinned)
            {
                StartLayoutPinWatch();
                return;
            }

            timer.Stop();
            _settings.AdjustingLayout = false;
        };
        return timer;
    }

    /// <summary>
    /// 给「改布局」和「改玻璃」的那几根滑块接上真按下/松开。
    ///
    /// 玻璃那几根（明暗 / 不透明度 / 颗粒度 / 折射 / 雾面）也在这里：每动一格预览就要按新参数重画整屏，
    /// 而预览是整屏大小塞在一个 Viewbox 里，高质量缩放每帧都会给 Skia 造一大批临时面。
    /// 拖起来不冻结的话，几秒钟就能把内存顶到 CI 看门狗那条线（学校开会拖滑块被强杀就是这条）。
    ///
    /// 必须走**隧道**且 <c>handledEventsToo</c>：Slider 模板里的 Thumb 会把 PointerPressed 标成
    /// Handled，冒泡那一遍根本收不到；而且事件源是 Thumb 不是 Slider，按在滑块空白处更是什么都不发。
    /// </summary>
    private void HookLayoutSliders()
    {
        if (_layoutSliders.Count > 0) return;

        _layoutSliders.AddRange(new[]
        {
            SceneBrightnessSlider, ClockBrightnessSlider, ClockFontSlider, CourseInfoFontSlider, CountFontSlider,
            ClockPositionSlider, VolumePositionSlider, CourseInfoPositionSlider, CameraAlertFontSlider,
            VisibleWidthSlider,
            BackgroundDimSlider, GlassOpacitySlider, GlassBlurRadiusSlider,
            GlassRefractionSlider, GlassFrostSlider,
        });

        foreach (var slider in _layoutSliders)
        {
            slider.AddHandler(PointerPressedEvent, OnLayoutSliderPressed, RoutingStrategies.Tunnel, true);
            slider.AddHandler(PointerReleasedEvent, OnLayoutSliderReleased, RoutingStrategies.Tunnel, true);
            slider.AddHandler(PointerCaptureLostEvent, OnLayoutSliderReleased, RoutingStrategies.Tunnel, true);
        }
    }

    private void OnLayoutSliderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        _layoutPointer = e.Pointer;
        _layoutPinned = true;
        BeginLayoutAdjust();
        StartLayoutPinWatch();
    }

    private void OnLayoutSliderReleased(object? sender, RoutedEventArgs e)
    {
        if (!_layoutPinned) return;
        ReleaseLayoutPin();
        BeginLayoutAdjust();   // 松手：再等 300 毫秒让最后的布局落定，然后放玻璃出来
    }

    /// <summary>
    /// 兜底轮询：手明明松了、松手事件却没送到（鼠标在窗口外松开、拖到别的窗口上、窗口失焦……），
    /// pin 就会一直挂着，大屏和预览的玻璃会**永久**不画。所以按着期间每 300 毫秒核一次。
    /// </summary>
    private void StartLayoutPinWatch()
    {
        if (!_layoutPinned) return;

        _layoutPinWatch ??= CreateLayoutPinWatch();
        if (!_layoutPinWatch.IsEnabled) _layoutPinWatch.Start();
    }

    private DispatcherTimer CreateLayoutPinWatch()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            if (IsLayoutPointerBusy()) return;

            ReleaseLayoutPin();
            BeginLayoutAdjust();
        };
        return timer;
    }

    /// <summary>
    /// 指针是不是还被这几根滑块（或它们模板里的手柄）抓着。滑块按下手柄时会 Capture 住指针、
    /// 松手就还回来，所以「还抓着」等价于「这一拖还没结束」。
    ///
    /// 只认这几根滑块：被别的控件抓着跟这次拖动无关，那就当它已经结束了 ——
    /// 兜底轮询宁可早放不能晚放，晚放就是玻璃永久不画。
    /// </summary>
    private bool IsLayoutPointerBusy()
    {
        if (_layoutPointer?.Captured is not Visual captured) return false;

        foreach (var slider in _layoutSliders)
            if (ReferenceEquals(captured, slider) || slider.GetVisualDescendants().Contains(captured))
                return true;

        return false;
    }

    /// <summary>清 pin 并停下兜底轮询。</summary>
    private void ReleaseLayoutPin()
    {
        _layoutPinned = false;
        _layoutPointer = null;
        _layoutPinWatch?.Stop();
    }

    /// <summary>
    /// 页面收起：pin 与两个定时器一起收掉，并把冻结点解开 —— 定时器是 DispatcherTimer，
    /// 攥着这一页（连带里面的预览、绑定）不放就是一份泄漏；而冻结不解开的话，
    /// 下次进设置页预览的玻璃会一直不画。
    /// </summary>
    private void StopLayoutAdjust()
    {
        ReleaseLayoutPin();
        _layoutAdjustTimer?.Stop();
        _settings.AdjustingLayout = false;
    }

    // 两个位置滑块能拖到哪儿，由大屏那边按当前限位（地震提醒下沿、两块互顶、屏幕边缘）算出来。
    // 直接把它当 Slider 的 Minimum/Maximum：否则滑块能一路拖进「屏幕上早就顶住、数字却不变」的死区。
    public double ClockPositionMin => _clockViewModel?.ClockPositionMin ?? 0;
    public double ClockPositionMax => _clockViewModel?.ClockPositionMax ?? 100;
    public double VolumePositionMin => _clockViewModel?.VolumePositionMin ?? 0;
    public double VolumePositionMax => _clockViewModel?.VolumePositionMax ?? 100;

    /// <summary>大屏时钟的 ViewModel（全屏时钟窗口和这里是同一个实例），拿它的限位。</summary>
    private readonly FullScreenClockViewModel? _clockViewModel;

    private void HookPositionLimits()
    {
        if (_clockViewModel is null) return;
        _clockViewModel.PropertyChanged -= OnClockViewModelChanged;
        _clockViewModel.PropertyChanged += OnClockViewModelChanged;
        OnClockViewModelChanged(null, new PropertyChangedEventArgs(nameof(FullScreenClockViewModel.ClockPositionMin)));
        OnClockViewModelChanged(null, new PropertyChangedEventArgs(nameof(FullScreenClockViewModel.VolumePositionMin)));
        OnClockViewModelChanged(null, new PropertyChangedEventArgs(nameof(FullScreenClockViewModel.ClockPositionMax)));
        OnClockViewModelChanged(null, new PropertyChangedEventArgs(nameof(FullScreenClockViewModel.VolumePositionMax)));
    }

    private void UnhookPositionLimits()
    {
        if (_clockViewModel is null) return;
        _clockViewModel.PropertyChanged -= OnClockViewModelChanged;
    }

    private void OnClockViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FullScreenClockViewModel.ClockPositionMin)
            or nameof(FullScreenClockViewModel.ClockPositionMax))
        {
            OnPropertyChanged(nameof(ClockPositionMin));
            OnPropertyChanged(nameof(ClockPositionMax));
        }
        else if (e.PropertyName is nameof(FullScreenClockViewModel.VolumePositionMin)
            or nameof(FullScreenClockViewModel.VolumePositionMax))
        {
            OnPropertyChanged(nameof(VolumePositionMin));
            OnPropertyChanged(nameof(VolumePositionMax));
        }
    }

    private void LoadAllCourseNames()
    {
        try
        {
            if (Plugin.ServiceProvider?.GetService<ClassIsland.Core.Abstractions.Services.IProfileService>()?.Profile is { } profile)
            {
                _allCourseNames.AddRange(profile.Subjects.Values.Select(subject => subject.Name)
                    .Where(name => !string.IsNullOrWhiteSpace(name)));
                return;
            }

            var dataDir = CiDataDir;
            var settingsPath = Path.Combine(dataDir, "Settings.json");
            var profileFileName = "7.json";
            if (File.Exists(settingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                if (doc.RootElement.TryGetProperty("SelectedProfile", out var sp))
                    profileFileName = sp.GetString() ?? "7.json";
            }
            var profilePath = Path.Combine(dataDir, "Profiles", profileFileName);
            if (!File.Exists(profilePath)) return;
            using var profileDoc = JsonDocument.Parse(File.ReadAllText(profilePath));
            if (!profileDoc.RootElement.TryGetProperty("Subjects", out var subjectsEl)) return;
            foreach (var subject in subjectsEl.EnumerateObject())
                if (subject.Value.TryGetProperty("Name", out var ne) && !string.IsNullOrWhiteSpace(ne.GetString()))
                    _allCourseNames.Add(ne.GetString()!);
        }
        catch { }
    }

    private void RestoreSelectedCourses()
    {
        SelectedCourses.Clear();
        foreach (var name in _settings.TargetCourseNames)
            SelectedCourses.Add(new CourseSelectionItem(_allCourseNames, name, this));
        if (SelectedCourses.Count == 0)
            SelectedCourses.Add(new CourseSelectionItem(_allCourseNames, null, this));
    }

    public void AddCourse_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SelectedCourses.Add(new CourseSelectionItem(_allCourseNames, null, this));
        SaveCourses();
    }

    internal void OnCourseSelectionChanged() => SaveCourses();

    internal void RemoveCourse(CourseSelectionItem item)
    {
        SelectedCourses.Remove(item);
        if (SelectedCourses.Count == 0)
            SelectedCourses.Add(new CourseSelectionItem(_allCourseNames, null, this));
        SaveCourses();
    }

    private void SaveCourses()
    {
        var names = SelectedCourses.Where(c => !string.IsNullOrWhiteSpace(c.SelectedName))
                                   .Select(c => c.SelectedName!).Distinct().ToList();
        _settings.TargetCourseNames.Clear();
        foreach (var n in names) _settings.TargetCourseNames.Add(n);
        Plugin.SaveSettings(); // 强制写盘
    }

    // ===== 摄像头占用 =====

    /// <summary>已枚举到的摄像头（勾选状态写回设置，见 <see cref="SaveCameraSelection"/>）。</summary>
    public ObservableCollection<CameraDeviceItem> CameraDevices { get; } = new();

    private string _cameraHint = "";

    /// <summary>设备列表下方的提示（枚举出错/没找到设备时才有内容）。</summary>
    public string CameraHint
    {
        get => _cameraHint;
        private set
        {
            _cameraHint = value;
            OnPropertyChanged(nameof(CameraHint));
            OnPropertyChanged(nameof(HasCameraHint));
        }
    }

    public bool HasCameraHint => _cameraHint.Length > 0;

    private CameraActivityService? CameraService
    {
        get
        {
            try { return Plugin.ServiceProvider?.GetService<CameraActivityService>(); }
            catch { return null; }
        }
    }

    /// <summary>
    /// 枚举本机摄像头填进列表。首次使用（还没填过默认值）时全部勾上——开箱即用，
    /// 用户之后取消勾选就真的不再提醒。
    /// </summary>
    private bool _loadingCameraDevices;

    private async Task LoadCameraDevicesAsync()
    {
        if (_loadingCameraDevices) return;
        _loadingCameraDevices = true;
        try
        {
            var devices = await CameraActivityService.EnumerateDevicesAsync();
            if (IsLoaded) ApplyCameraDevices(devices);
        }
        catch (Exception ex)
        {
            if (IsLoaded) CameraHint = $"设备列表加载失败（{ex.GetType().Name}）。";
        }
        finally { _loadingCameraDevices = false; }
    }

    private void ApplyCameraDevices(List<CameraDevice> devices)
    {

        CameraDevices.Clear();
        if (devices.Count == 0)
        {
            CameraHint = CameraService?.LastError ?? "没有找到摄像头设备（外接摄像头插上后点「刷新设备列表」）。";
            return;
        }

        if (!_settings.CameraListFilled)
        {
            if (_settings.MonitoredCameras.Count == 0)
                foreach (var d in devices)
                    _settings.MonitoredCameras.Add(new MonitoredCamera(d.Name, d.SymbolicLink).ToSettingValue());
            _settings.CameraListFilled = true;
            Plugin.SaveSettings();
        }

        var displayNames = CameraDeviceNaming.DisplayNames(devices);
        for (var i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            CameraDevices.Add(new CameraDeviceItem(d, displayNames[i], IsMonitored(d.Name, d.SymbolicLink), this));
        }

        CameraHint = CameraService?.LastError ?? "";
    }

    /// <summary>设置里勾选的项里有没有这一台（按路径认，认不出才退回按名字，见 <see cref="MonitoredCamera.Matches"/>）。</summary>
    private bool IsMonitored(string name, string link)
        => _settings.MonitoredCameras
            .Select(MonitoredCamera.Parse)
            .Any(m => m.Matches(name, link));

    /// <summary>勾选/取消勾选设备后，把当前勾选写回设置（供 <see cref="CameraDeviceItem"/> 调用）。</summary>
    internal void SaveCameraSelection()
    {
        _settings.MonitoredCameras.Clear();
        foreach (var d in CameraDevices.Where(d => d.IsSelected))
            _settings.MonitoredCameras.Add(d.SettingValue);
        _settings.CameraListFilled = true;
        Plugin.SaveSettings(); // 强制写盘
    }

    public void RefreshCameras_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => _ = LoadCameraDevicesAsync();

    public void TestButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try { Plugin.ServiceProvider?.GetRequiredService<FullScreenClockViewModel>().Show(); }
        catch { }
    }

    // ===== 分贝阈值（滑块用对数刻度 0.001~1.0，也支持直接填数字） =====

    // 对数刻度：Slider 范围 -3~0 映射阈值 0.001~1.0（阈值 = 10^index）。
    // 低值区（0.04~0.14）在线性滑块上挤成一团，对数刻度才能精细拖动。
    // 递增联动：安静 < 良好 < 一般 < 吵闹 必须依次递增——后一级滑块的最小值
    // 就是前一级的当前值（对数刻度），保证永远有序。
    private const double ThresholdSliderMin = -3.0;
    private const double ThresholdSliderMax = 0.0;
    private const double ThresholdMin = 0.001;
    private const double ThresholdMax = 1.0;

    // 动态滑块最小值（对数刻度），供 XAML 上 良好/一般/吵闹 Slider 的 Minimum 绑定。
    // 例如安静设为 0.01，良好的可拖范围就变成 0.01~1.00。
    public double GoodThresholdSliderMin => Math.Log10(_settings.DecibelQuietThreshold);
    public double NormalThresholdSliderMin => Math.Log10(_settings.DecibelGoodThreshold);
    public double NoisyThresholdSliderMin => Math.Log10(_settings.DecibelNormalThreshold);

    private bool _syncingThresholds;

    public double DecibelQuietThresholdIndex
    {
        get => Math.Log10(_settings.DecibelQuietThreshold);
        set
        {
            if (_syncingThresholds) return;
            _settings.DecibelQuietThreshold = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }
    public double DecibelGoodThresholdIndex
    {
        get => Math.Log10(_settings.DecibelGoodThreshold);
        set
        {
            if (_syncingThresholds) return;
            _settings.DecibelGoodThreshold = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }
    public double DecibelNormalThresholdIndex
    {
        get => Math.Log10(_settings.DecibelNormalThreshold);
        set
        {
            if (_syncingThresholds) return;
            _settings.DecibelNormalThreshold = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }
    public double DecibelNoisyThresholdIndex
    {
        get => Math.Log10(_settings.DecibelNoisyThreshold);
        set
        {
            if (_syncingThresholds) return;
            _settings.DecibelNoisyThreshold = Math.Clamp(Math.Pow(10, value), ThresholdMin, ThresholdMax);
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }

    public string DecibelQuietThresholdText
    {
        get => _settings.DecibelQuietThreshold.ToString("F4");
        set { SetThreshold(nameof(DecibelQuietThresholdText), value, v => _settings.DecibelQuietThreshold = v); }
    }
    public string DecibelGoodThresholdText
    {
        get => _settings.DecibelGoodThreshold.ToString("F4");
        set { SetThreshold(nameof(DecibelGoodThresholdText), value, v => _settings.DecibelGoodThreshold = v); }
    }
    public string DecibelNormalThresholdText
    {
        get => _settings.DecibelNormalThreshold.ToString("F4");
        set { SetThreshold(nameof(DecibelNormalThresholdText), value, v => _settings.DecibelNormalThreshold = v); }
    }
    public string DecibelNoisyThresholdText
    {
        get => _settings.DecibelNoisyThreshold.ToString("F4");
        set { SetThreshold(nameof(DecibelNoisyThresholdText), value, v => _settings.DecibelNoisyThreshold = v); }
    }

    private void SetThreshold(string propName, string value, Action<double> setter)
    {
        if (_syncingThresholds) return;
        if (double.TryParse(value, out var v))
        {
            setter(Math.Clamp(v, ThresholdMin, ThresholdMax));
            ClampThresholds();
            NotifyThresholdsChanged();
        }
    }

    /// <summary>
    /// 链式约束：强制 安静 ≤ 良好 ≤ 一般 ≤ 吵闹。后一级若低于前一级则被钳回前一级的值，
    /// 保证拖动/填数后阈值永远递增有序。
    /// </summary>
    private void ClampThresholds()
    {
        _settings.DecibelGoodThreshold = Math.Max(_settings.DecibelGoodThreshold, _settings.DecibelQuietThreshold);
        _settings.DecibelNormalThreshold = Math.Max(_settings.DecibelNormalThreshold, _settings.DecibelGoodThreshold);
        _settings.DecibelNoisyThreshold = Math.Max(_settings.DecibelNoisyThreshold, _settings.DecibelNormalThreshold);
    }

    /// <summary>
    /// 阈值相关属性统一通知：四个文本框、四个滑块位置、以及后一级滑块的 Minimum。
    /// </summary>
    private void NotifyThresholdsChanged()
    {
        // 先更新滑块下限，再显示新值。批量下调时，旧下限会把建议值钳回并通过双向绑定写回。
        _syncingThresholds = true;
        try
        {
            OnPropertyChanged(nameof(GoodThresholdSliderMin));
            OnPropertyChanged(nameof(NormalThresholdSliderMin));
            OnPropertyChanged(nameof(NoisyThresholdSliderMin));
            OnPropertyChanged(nameof(DecibelQuietThresholdIndex));
            OnPropertyChanged(nameof(DecibelGoodThresholdIndex));
            OnPropertyChanged(nameof(DecibelNormalThresholdIndex));
            OnPropertyChanged(nameof(DecibelNoisyThresholdIndex));
            OnPropertyChanged(nameof(DecibelQuietThresholdText));
            OnPropertyChanged(nameof(DecibelGoodThresholdText));
            OnPropertyChanged(nameof(DecibelNormalThresholdText));
            OnPropertyChanged(nameof(DecibelNoisyThresholdText));
        }
        finally { _syncingThresholds = false; }
    }

    // ===== 记录参数 =====
    public double NoisySustainSeconds
    {
        get => _settings.NoisySustainSeconds;
        set
        {
            _settings.NoisySustainSeconds = value;
            OnPropertyChanged(nameof(NoisySustainSeconds));
            OnPropertyChanged(nameof(NoisySustainSecondsText));
        }
    }
    public string NoisySustainSecondsText => $"{_settings.NoisySustainSeconds:0.#} 秒";

    /// <summary>「记录规则」标题带上当前算法，例如「记录规则（V3）」。</summary>
    public string RecordRulesHeader => _settings.NoiseAlgorithmVersion == 2 ? "记录规则（V2）" : "记录规则（V3）";

    /// <summary>标题旁的 PR 徽标（#14 · by xxx）点击后用浏览器打开对应 PR。</summary>
    private void PrBadge_PointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (sender is not Control { Tag: string url } || url.Length == 0) return;
        e.Handled = true;   // 让哥嵌套在外层 Button 里时不会连带触发展开/收起
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // 打不开浏览器不影响设置页
        }
    }

    public int NoiseAlgorithmVersionIndex
    {
        get => _settings.NoiseAlgorithmVersion == 2 ? 0 : 1;
        set { if (value is 0 or 1) SetAlgorithmChoice(value == 0 ? 2 : 3); }
    }

    public bool IsNoiseAlgorithmV3 => _settings.NoiseAlgorithmVersion != 2;

    public bool IsCollectionOpen => AlgorithmChoiceReporter.IsCollectionOpen;
    public string UploadExplanation => "勾选即同意通过 HTTP 明文上传随机设备标识、算法、插件版本、满意度（含未回答状态）、上报原因和 UTC 时间。不含课程、音量或设备名称。首次同意、算法或满意度变化时上报，同日无变化不重复上传。跨日后首次启动再报，失败后可重试。收集至北京时间 2027 年 3 月 22 日结束，可随时取消。";

    public bool ShareAlgorithmChoice
    {
        get => _settings.ShareAlgorithmChoice;
        set
        {
            if (_settings.ShareAlgorithmChoice == value || (value && (IsRecordParamsLocked || !IsCollectionOpen))) return;
            _settings.ShareAlgorithmChoice = value;
            Plugin.SaveSettings();
            if (value) AlgorithmChoiceReporter.TrySend(_settings);
        }
    }

    private void RevokeUpload_Click(object? sender, RoutedEventArgs e) => ShareAlgorithmChoice = false;

    private void SatisfactionGood_Click(object? sender, RoutedEventArgs e) => AnswerSatisfaction(1);
    private void SatisfactionBad_Click(object? sender, RoutedEventArgs e) => AnswerSatisfaction(0);

    private void AnswerSatisfaction(int value)
    {
        if (!ShowSatisfactionPrompt) return;
        _settings.Satisfaction = value;
        Plugin.SaveSettings();
        AlgorithmChoiceReporter.TrySend(_settings);
        NotifyPromptPanel();
    }


    public double NoisyContinuousSeconds
    {
        get => _settings.NoisyContinuousSeconds;
        set => _settings.NoisyContinuousSeconds = value;
    }

    public double NoisyWindowRequiredSeconds
    {
        get => _settings.NoisyWindowRequiredSeconds;
        set => _settings.NoisyWindowRequiredSeconds = value;
    }

    public string NoisyContinuousSecondsText => $"{NoisyContinuousSeconds:0.##} 秒";
    public string NoisyWindowRequiredSecondsText => $"{NoisyWindowRequiredSeconds:0.##} 秒";
    public string NoisyPromotionRuleText => _settings.NoiseAlgorithmVersion == 2
        ? "• 一段噪音按一般/吵闹的时长占比归属：吵闹占一半及以上记「吵闹」，否则记「一般」"
        : $"• 处于「吵闹」档连续满 {NoisyContinuousSecondsText}，或最近 {NoiseEventDetector.NoisyWindowSeconds:0} 秒内累计满 {NoisyWindowRequiredSecondsText}，本段记为「吵闹」。两项均未达到时记为「一般」。";

    public double FallWindowSeconds
    {
        get => _settings.FallWindowSeconds;
        set
        {
            _settings.FallWindowSeconds = value;
            OnPropertyChanged(nameof(FallWindowSeconds));
            OnPropertyChanged(nameof(FallWindowSecondsText));
        }
    }
    public string FallWindowSecondsText => $"{_settings.FallWindowSeconds:0.#} 秒";

    /// <summary>音量采样间隔（秒）。</summary>
    public double SamplingIntervalSeconds
    {
        get => _settings.SamplingIntervalSeconds;
        set
        {
            _settings.SamplingIntervalSeconds = value;
            OnPropertyChanged(nameof(SamplingIntervalSeconds));
            OnPropertyChanged(nameof(SamplingIntervalSecondsText));
        }
    }
    public string SamplingIntervalSecondsText => $"{_settings.SamplingIntervalSeconds:0.##} 秒";

    public bool SkipFirst3Min
    {
        get => _settings.SkipFirst3Min;
        set
        {
            _settings.SkipFirst3Min = value;
            OnPropertyChanged(nameof(SkipFirst3Min));
            OnPropertyChanged(nameof(SkipFirstMinutes));
        }
    }

    public int SkipFirstMinutes
    {
        get => _settings.SkipFirstMinutes;
        set
        {
            _settings.SkipFirstMinutes = value;
            OnPropertyChanged(nameof(SkipFirstMinutes));
            OnPropertyChanged(nameof(SkipFirstMinutesText));
        }
    }
    public string SkipFirstMinutesText => $"{_settings.SkipFirstMinutes} 分钟";

    public bool EnableNoiseDebugLog
    {
        get => _settings.EnableNoiseDebugLog;
        set
        {
            _settings.EnableNoiseDebugLog = value;
            OnPropertyChanged(nameof(EnableNoiseDebugLog));
        }
    }

    public int LogRetentionDays
    {
        get => _settings.LogRetentionDays;
        set
        {
            _settings.LogRetentionDays = value;
            OnPropertyChanged(nameof(LogRetentionDays));
            OnPropertyChanged(nameof(LogRetentionDaysText));
        }
    }
    public string LogRetentionDaysText => $"{_settings.LogRetentionDays} 天";

    // 保留规则：两个单选按钮写同一个设置的两种取值（Avalonia 的 RadioButton 只能双向绑 bool，
    // 所以把「按大小」做成「非按时长」的取反视图，点未选中的那个才真正生效）
    public bool LogKeepByDuration
    {
        get => _settings.LogKeepByDuration;
        set
        {
            if (!value) return;
            _settings.LogKeepByDuration = true;
            NotifyLogKeepChanged();
        }
    }

    public bool LogKeepBySize
    {
        get => !_settings.LogKeepByDuration;
        set
        {
            if (!value) return;
            _settings.LogKeepByDuration = false;
            NotifyLogKeepChanged();
        }
    }

    private void NotifyLogKeepChanged()
    {
        OnPropertyChanged(nameof(LogKeepByDuration));
        OnPropertyChanged(nameof(LogKeepBySize));
        OnPropertyChanged(nameof(LogKeepLabel));
        OnPropertyChanged(nameof(LogKeepValue));
        OnPropertyChanged(nameof(LogKeepMinimum));
        OnPropertyChanged(nameof(LogKeepMaximum));
        OnPropertyChanged(nameof(LogKeepTick));
        OnPropertyChanged(nameof(LogKeepValueText));
    }

    /// <summary>两种规则共用一个滑块，滑的分别是「分钟」或「KB」。</summary>
    public double LogKeepValue
    {
        get => _settings.LogKeepByDuration ? _settings.LogKeepMinutes : _settings.LogKeepMinKb;
        set
        {
            if (_settings.LogKeepByDuration) _settings.LogKeepMinutes = (int)value;
            else _settings.LogKeepMinKb = (int)value;
            OnPropertyChanged(nameof(LogKeepValue));
            OnPropertyChanged(nameof(LogKeepValueText));
        }
    }

    public string LogKeepLabel => _settings.LogKeepByDuration ? "不足（分钟）" : "小于（KB）";
    public double LogKeepMinimum => _settings.LogKeepByDuration ? 1 : 10;
    public double LogKeepMaximum => _settings.LogKeepByDuration ? 120 : 3072;
    public double LogKeepTick => _settings.LogKeepByDuration ? 1 : 16;
    public string LogKeepValueText => _settings.LogKeepByDuration
        ? $"{_settings.LogKeepMinutes} 分钟" : $"{_settings.LogKeepMinKb} KB";

    /// <summary>打开存放调试日志的目录（就是插件配置目录）。</summary>
    public void OpenLogFolder_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var dir = Plugin.ConfigFolder;
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch { }
    }

    public bool FlipClockEnabled
    {
        get => _settings.FlipClockEnabled;
        set { _settings.FlipClockEnabled = value; OnPropertyChanged(nameof(FlipClockEnabled)); }
    }

    public bool ShowDecibelMeter
    {
        get => _settings.ShowDecibelMeter;
        set { _settings.ShowDecibelMeter = value; OnPropertyChanged(nameof(ShowDecibelMeter)); }
    }

    public bool ShowCourseInfo
    {
        get => _settings.ShowCourseInfo;
        set
        {
            if (_settings.ShowCourseInfo == value) return;
            _settings.ShowCourseInfo = value;
            OnPropertyChanged(nameof(ShowCourseInfo));
            OnPropertyChanged(nameof(CanAdjustCourseInfoPosition));
            if (value) IsCourseInfoSectionExpanded = true;   // 打开就把这一组展开
        }
    }

    /// <summary>「课程信息」子项那一组是否展开（状态存设置，重启后记住）。</summary>
    public bool IsCourseInfoSectionExpanded
    {
        get => _settings.CourseInfoSectionExpanded;
        set
        {
            if (_settings.CourseInfoSectionExpanded == value) return;
            _settings.CourseInfoSectionExpanded = value;
            OnPropertyChanged(nameof(IsCourseInfoSectionExpanded));
        }
    }

    /// <summary>显示开关栏里的折叠箭头：按 Tag 切换对应分组的展开状态。</summary>
    private void ToggleSection_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string section }) return;
        switch (section)
        {
            case "course":
                IsCourseInfoSectionExpanded = !IsCourseInfoSectionExpanded;
                break;
            case "reminder":
                IsReminderSectionExpanded = !IsReminderSectionExpanded;
                break;
            case "camera":
                IsCameraSectionExpanded = !IsCameraSectionExpanded;
                break;
            case "background":
                IsBackgroundSectionExpanded = !IsBackgroundSectionExpanded;
                break;
        }
    }

    public PluginSettings TimetableSettings => _settings;

    public bool ShowBellTime
    {
        get => _settings.ShowBellTime;
        set { _settings.ShowBellTime = value; OnPropertyChanged(nameof(ShowBellTime)); }
    }

    public bool ShowNoisyCounter
    {
        get => _settings.ShowNoisyCounter;
        set { _settings.ShowNoisyCounter = value; OnPropertyChanged(nameof(ShowNoisyCounter)); }
    }

    // ===== 提醒面板开关 =====
    public bool ShowReminderPanel
    {
        get => _settings.ShowReminderPanel;
        set
        {
            if (_settings.ShowReminderPanel == value) return;
            _settings.ShowReminderPanel = value;
            OnPropertyChanged(nameof(ShowReminderPanel));
            if (value) IsReminderSectionExpanded = true;   // 打开就把这一组展开
        }
    }

    /// <summary>「提醒显示」子项那一组是否展开（状态存设置，重启后记住）。</summary>
    public bool IsReminderSectionExpanded
    {
        get => _settings.ReminderSectionExpanded;
        set
        {
            if (_settings.ReminderSectionExpanded == value) return;
            _settings.ReminderSectionExpanded = value;
            OnPropertyChanged(nameof(IsReminderSectionExpanded));
        }
    }

    public bool ShowWeatherReminder
    {
        get => _settings.ShowWeatherReminder;
        set { _settings.ShowWeatherReminder = value; OnPropertyChanged(nameof(ShowWeatherReminder)); }
    }

    public bool ShowAlertsReminder
    {
        get => _settings.ShowAlertsReminder;
        set { _settings.ShowAlertsReminder = value; OnPropertyChanged(nameof(ShowAlertsReminder)); }
    }

    public bool ShowCountdownReminder
    {
        get => _settings.ShowCountdownReminder;
        set { _settings.ShowCountdownReminder = value; OnPropertyChanged(nameof(ShowCountdownReminder)); }
    }

    public bool ShowTextReminder
    {
        get => _settings.ShowTextReminder;
        set { _settings.ShowTextReminder = value; OnPropertyChanged(nameof(ShowTextReminder)); }
    }

    public bool ShowRainReminder
    {
        get => _settings.ShowRainReminder;
        set { _settings.ShowRainReminder = value; OnPropertyChanged(nameof(ShowRainReminder)); }
    }

    public bool ShowSolarTermReminder
    {
        get => _settings.ShowSolarTermReminder;
        set { _settings.ShowSolarTermReminder = value; OnPropertyChanged(nameof(ShowSolarTermReminder)); }
    }

    public bool ShowCoolingReminder
    {
        get => _settings.ShowCoolingReminder;
        set { _settings.ShowCoolingReminder = value; OnPropertyChanged(nameof(ShowCoolingReminder)); }
    }

    public double CoolingAlertThreshold
    {
        get => _settings.CoolingAlertThreshold;
        set
        {
            if (Math.Abs(_settings.CoolingAlertThreshold - value) < 0.01) return;
            _settings.CoolingAlertThreshold = value;
            OnPropertyChanged(nameof(CoolingAlertThreshold));
            OnPropertyChanged(nameof(CoolingAlertThresholdText));
        }
    }

    public string CoolingAlertThresholdText => $"{_settings.CoolingAlertThreshold:0}℃";

    public int DateDisplayModeIndex
    {
        get => _settings.DateDisplayMode;
        set
        {
            if (_settings.DateDisplayMode == value) return;
            _settings.DateDisplayMode = value;
            OnPropertyChanged(nameof(DateDisplayModeIndex));
        }
    }

    public bool ShowCameraReminder
    {
        get => _settings.ShowCameraReminder;
        set
        {
            if (_settings.ShowCameraReminder == value) return;
            _settings.ShowCameraReminder = value;
            OnPropertyChanged(nameof(ShowCameraReminder));
            if (value && IsLoaded && CameraDevices.Count == 0) _ = LoadCameraDevicesAsync();
            if (value) IsCameraSectionExpanded = true;   // 打开就把设备设置展开
        }
    }

    /// <summary>「摄像头占用」下面的设备设置是否展开（状态存设置）。</summary>
    public bool IsCameraSectionExpanded
    {
        get => _settings.CameraSectionExpanded;
        set
        {
            if (_settings.CameraSectionExpanded == value) return;
            _settings.CameraSectionExpanded = value;
            OnPropertyChanged(nameof(IsCameraSectionExpanded));
        }
    }

    // ===== 设置访问保护：插件自己的密码 + 可选的 CI 管理密码 =====

    private bool _settingsUnlocked;
    private string _newPassword = "";
    private string _confirmPassword = "";
    private string _passwordStatus = "";

    private static IManagementService? Management =>
        Plugin.ServiceProvider?.GetService<IManagementService>() ?? IAppHost.TryGetService<IManagementService>();

    /// <summary>CI 里配了管理密码（用户或管理员任一）。</summary>
    public bool NeedsManagementPassword => ComputeNeedsManagementPassword();

    public bool HasSettingsPassword => SettingsPassword.IsSet(_settings.SettingsPasswordHash);

    public string PasswordStatusText => HasSettingsPassword
        ? "已设置密码：勾选的板块在解锁前只读"
        : "未设置密码：任何板块都不会被锁";

    public string PasswordActionStatus
    {
        get => _passwordStatus;
        private set { _passwordStatus = value; OnPropertyChanged(nameof(PasswordActionStatus)); }
    }

    public string NewPassword
    {
        get => _newPassword;
        set { _newPassword = value; OnPropertyChanged(nameof(NewPassword)); }
    }

    public string ConfirmPassword
    {
        get => _confirmPassword;
        set { _confirmPassword = value; OnPropertyChanged(nameof(ConfirmPassword)); }
    }

    public bool ProtectShowSwitches
    {
        get => HasFlag(SettingsSection.ShowSwitches);
        set => SetFlag(SettingsSection.ShowSwitches, value);
    }

    public bool ProtectRecordParams
    {
        get => HasFlag(SettingsSection.RecordParams);
        set => SetFlag(SettingsSection.RecordParams, value);
    }

    public bool ProtectAppearance
    {
        get => HasFlag(SettingsSection.Appearance);
        set => SetFlag(SettingsSection.Appearance, value);
    }

    public bool ProtectNotify
    {
        get => HasFlag(SettingsSection.Notify);
        set => SetFlag(SettingsSection.Notify, value);
    }

    public bool ProtectMigration
    {
        get => HasFlag(SettingsSection.Migration);
        set => SetFlag(SettingsSection.Migration, value);
    }

    public bool IsShowSwitchesEditable => !IsSectionLocked(SettingsSection.ShowSwitches);
    public bool IsRecordParamsEditable => !IsSectionLocked(SettingsSection.RecordParams);
    public bool IsAppearanceEditable => !IsSectionLocked(SettingsSection.Appearance);
    public bool IsNotifyEditable => !IsSectionLocked(SettingsSection.Notify);
    public bool IsMigrationEditable => !IsAnySectionLocked;

    public bool IsShowSwitchesLocked => IsSectionLocked(SettingsSection.ShowSwitches);
    public bool IsRecordParamsLocked => IsSectionLocked(SettingsSection.RecordParams);
    public bool IsAppearanceLocked => IsSectionLocked(SettingsSection.Appearance);
    public bool IsNotifyLocked => IsSectionLocked(SettingsSection.Notify);
    public bool IsMigrationLocked => IsAnySectionLocked;

    /// <summary>用 CI 管理密码解锁时要求的等级：0=用户，1=管理员。</summary>
    public int ManagementPasswordLevelIndex
    {
        get => _settings.ManagementPasswordLevel;
        set
        {
            if (_settings.ManagementPasswordLevel == value) return;
            if (HasSettingsPassword && !_settingsUnlocked)
            {
                PasswordActionStatus = "请先点上面的「解锁」输入密码，再改这个设置";
                OnPropertyChanged(nameof(ManagementPasswordLevelIndex));   // 弹回原值
                return;
            }
            _settings.ManagementPasswordLevel = value;
            OnPropertyChanged(nameof(ManagementPasswordLevelIndex));
            Plugin.SaveSettings();
        }
    }

    /// <summary>有任何一个勾选的板块正被锁着（决定顶部锁条显不显示）。</summary>
    public bool IsAnySectionLocked =>
        IsSectionLocked(SettingsSection.ShowSwitches) || IsSectionLocked(SettingsSection.RecordParams)
        || IsSectionLocked(SettingsSection.Appearance) || IsSectionLocked(SettingsSection.Notify);

    public bool CanUnlockViaCi => !_settingsUnlocked && _settings.LockWithManagementPassword && NeedsManagementPassword;

    public bool CanEditProtection => _settingsUnlocked;

    /// <summary>已设密码但还没解锁：显示「先解锁再改勾选」的提示。</summary>
    public bool ProtectionLocked => HasSettingsPassword && !_settingsUnlocked;

    /// <summary>能不能改「也接受 CI 管理密码」那组选项。</summary>
    public bool CanEditManagementPasswordOption => _settingsUnlocked && NeedsManagementPassword;

    public string SettingsLockHint => "部分设置受密码保护，解锁后才能修改";

    /// <summary>是否也接受 ClassIsland 集控的管理密码。</summary>
    public bool LockWithManagementPassword
    {
        get => _settings.LockWithManagementPassword;
        set
        {
            if (_settings.LockWithManagementPassword == value) return;
            if (HasSettingsPassword && !_settingsUnlocked)
            {
                PasswordActionStatus = "请先点上面的「解锁」输入密码，再改这个设置";
                OnPropertyChanged(nameof(LockWithManagementPassword));   // 弹回原值
                return;
            }
            _settings.LockWithManagementPassword = value;
            OnPropertyChanged(nameof(LockWithManagementPassword));
            RaiseLockStateChanged();
        }
    }

    public string ManagementPasswordHint => NeedsManagementPassword
        ? "ClassIsland 已设置管理密码，勾选后可用它解锁"
        : "ClassIsland 还没设置管理密码：先在「集控 → 密码保护设置」里设置认证方式";

    private SettingsSection Mask => (SettingsSection)_settings.ProtectedSections;

    private bool HasFlag(SettingsSection section) => (Mask & section) == section;

    private void SetFlag(SettingsSection section, bool on)
    {
        // 设了密码又还没解锁：一律不许改。否则不用密码就能把上锁的板块取消掉，
        // 「要密码才能改设置」就形同虚设了。
        if (HasSettingsPassword && !_settingsUnlocked)
        {
            PasswordActionStatus = "请先点上面的「解锁」输入密码，再改这些勾选";
            RaiseProtectChanged();   // 把勾选框弹回原值
            return;
        }

        var mask = Mask;
        mask = on ? mask | section : mask & ~section;
        _settings.ProtectedSections = (int)mask;
        RaiseProtectChanged();
        RaiseLockStateChanged();
        Plugin.SaveSettings();
    }

    /// <summary>「要锁哪个板块」的几个勾选框一起通知（被拒绝时用来把勾选框弹回原值）。</summary>
    private void RaiseProtectChanged()
    {
        OnPropertyChanged(nameof(ProtectShowSwitches));
        OnPropertyChanged(nameof(ProtectRecordParams));
        OnPropertyChanged(nameof(ProtectAppearance));
        OnPropertyChanged(nameof(ProtectNotify));
        OnPropertyChanged(nameof(ProtectMigration));
    }

    /// <summary>
    /// 某个板块此刻是否被锁：勾了、还没解锁，并且存在至少一种可用的解锁方式
    /// （设了插件密码，或勾了 CI 密码且 CI 真的有密码）。三者缺一都不锁，避免锁死。
    /// </summary>
    private bool IsSectionLocked(SettingsSection section)
    {
        if (!HasFlag(section) || _settingsUnlocked) return false;
        return HasSettingsPassword || (_settings.LockWithManagementPassword && NeedsManagementPassword);
    }

    private void RaiseLockStateChanged()
    {
        OnPropertyChanged(nameof(HasSettingsPassword));
        OnPropertyChanged(nameof(PasswordStatusText));
        OnPropertyChanged(nameof(SceneControlsLocked));
        OnPropertyChanged(nameof(IsShowSwitchesEditable));
        OnPropertyChanged(nameof(IsRecordParamsEditable));
        OnPropertyChanged(nameof(IsAppearanceEditable));
        OnPropertyChanged(nameof(IsNotifyEditable));
        OnPropertyChanged(nameof(IsMigrationEditable));
        OnPropertyChanged(nameof(IsShowSwitchesLocked));
        OnPropertyChanged(nameof(IsRecordParamsLocked));
        OnPropertyChanged(nameof(IsAppearanceLocked));
        OnPropertyChanged(nameof(IsNotifyLocked));
        OnPropertyChanged(nameof(IsMigrationLocked));
        OnPropertyChanged(nameof(IsAnySectionLocked));
        OnPropertyChanged(nameof(CanEditProtection));
        OnPropertyChanged(nameof(ProtectionLocked));
        OnPropertyChanged(nameof(CanEditManagementPasswordOption));
        OnPropertyChanged(nameof(CanUnlockViaCi));
        OnPropertyChanged(nameof(ManagementPasswordHint));
        NotifyPromptPanel();
    }

    internal static bool ComputeNeedsManagementPassword()
    {
        try
        {
            // 不能用 IsManagementEnabled 判断：本地集控模式下它是 false，但密码保护仍然生效
            var cfg = Management?.CredentialConfig;
            if (cfg is null) return false;
            return !string.IsNullOrWhiteSpace(cfg.AdminCredential)
                || !string.IsNullOrWhiteSpace(cfg.UserCredential);
        }
        catch
        {
            return false;
        }
    }

    // 选择 CI 认证仅用于解锁面板；修改和清除插件密码必须验证原密码。
    private async void UnlockSettings_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (HasSettingsPassword && sender is not Button { Tag: "ci" })
            {
                if (!await PromptPluginPasswordAsync("请输入设置密码解锁") || !IsLoaded) return;
                _settingsUnlocked = true;
                RaiseLockStateChanged();
                PasswordActionStatus = "已解锁，离开本页后重新上锁";
                return;
            }

            if (!_settings.LockWithManagementPassword || !NeedsManagementPassword) return;
            var mgmt = Management;
            if (mgmt is null) return;
            // 用设置里选的等级：0=用户认证，1=管理员认证（管理员凭据为空时 CI 自己回退到用户凭据）
            var level = _settings.ManagementPasswordLevel == 1 ? AuthorizeLevel.Admin : AuthorizeLevel.User;
            if (!await mgmt.AuthorizeByLevel(level).ConfigureAwait(true) || !IsLoaded || !CanUnlockViaCi) return;

            _settingsUnlocked = true;
            RaiseLockStateChanged();
            PasswordActionStatus = "已解锁，离开本页后重新上锁";
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] 解锁失败: {ex}");
        }
    }

    /// <summary>弹插件密码窗校验，最多试 3 次。</summary>
    private async Task<bool> PromptPluginPasswordAsync(string prompt)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var window = new PasswordPromptWindow(attempt == 0 ? prompt : "密码不对，再试一次");
            var confirmed = await window.ShowDialog<bool>(owner);
            if (!confirmed) return false;
            if (SettingsPassword.Verify(window.Password, _settings.SettingsPasswordHash, _settings.SettingsPasswordSalt))
                return true;
        }
        return false;
    }

    /// <summary>还没有密码时：直接用界面上两个输入框设置。</summary>
    private void SavePassword_Click(object? sender, RoutedEventArgs e)
    {
        if (HasSettingsPassword)
        {
            PasswordActionStatus = "已设置密码，请用「修改密码」";
            return;
        }
        if (NewPassword.Length < SettingsPassword.MinLength)
        {
            PasswordActionStatus = $"密码至少 {SettingsPassword.MinLength} 位";
            return;
        }
        if (NewPassword != ConfirmPassword)
        {
            PasswordActionStatus = "两次输入的密码不一致";
            return;
        }

        var (hash, salt) = SettingsPassword.Create(NewPassword);
        _settings.SettingsPasswordHash = hash;
        _settings.SettingsPasswordSalt = salt;
        NewPassword = "";
        ConfirmPassword = "";
        Plugin.SaveSettings();
        _settingsUnlocked = true;
        RaiseLockStateChanged();
        PasswordActionStatus = "密码已保存";
    }

    /// <summary>已设密码时改密码：先验原密码，再弹新密码窗，界面上不留输入框。</summary>
    private async void ChangePassword_Click(object? sender, RoutedEventArgs e)
    {
        if (!HasSettingsPassword) return;
        if (!await PromptPluginPasswordAsync("修改密码前先输入当前密码"))
        {
            PasswordActionStatus = "原密码校验失败，密码未修改";
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        var window = new NewPasswordWindow();
        if (await window.ShowDialog<bool>(owner) != true) return;

        var (hash, salt) = SettingsPassword.Create(window.NewPassword);
        _settings.SettingsPasswordHash = hash;
        _settings.SettingsPasswordSalt = salt;
        Plugin.SaveSettings();
        _settingsUnlocked = true;
        RaiseLockStateChanged();
        PasswordActionStatus = "密码已修改";
    }

    private async void ClearPassword_Click(object? sender, RoutedEventArgs e)
    {
        if (!HasSettingsPassword) return;
        if (!await PromptPluginPasswordAsync("清除密码前先输入当前密码"))
        {
            PasswordActionStatus = "当前密码校验失败，密码未清除";
            return;
        }

        _settings.SettingsPasswordHash = "";
        _settings.SettingsPasswordSalt = "";
        _settings.ProtectedSections = 0;
        _settings.LockWithManagementPassword = false;
        _settingsUnlocked = false;
        Plugin.SaveSettings();
        RaiseLockStateChanged();
        OnPropertyChanged(nameof(ProtectShowSwitches));
        OnPropertyChanged(nameof(ProtectRecordParams));
        OnPropertyChanged(nameof(ProtectAppearance));
        OnPropertyChanged(nameof(ProtectNotify));
        OnPropertyChanged(nameof(ProtectMigration));
        PasswordActionStatus = "密码已清除，所有板块恢复可编辑";
    }

    /// <summary>「摄像头使用中」那一条的字号。范围就是「默认 ~ 天气提醒字号」。</summary>
    public double CameraAlertFontSize
    {
        get => _settings.CameraAlertFontSize;
        set
        {
            if (Math.Abs(_settings.CameraAlertFontSize - value) < 0.01) return;
            BeginLayoutAdjust();
            _settings.CameraAlertFontSize = value;
            OnPropertyChanged(nameof(CameraAlertFontSize));
            OnPropertyChanged(nameof(CameraAlertFontSizeText));
        }
    }

    public string CameraAlertFontSizeText => $"{_settings.CameraAlertFontSize:0}px";

    /// <summary>地震提醒（读「地震预警」插件的实时状态，在时钟正上方弹出）。</summary>
    public bool ShowEarthquakeReminder
    {
        get => IsEarthquakePluginAvailable && _settings.ShowEarthquakeReminder;
        set { if (!IsEarthquakePluginAvailable) return; _settings.ShowEarthquakeReminder = value; OnPropertyChanged(nameof(ShowEarthquakeReminder)); }
    }

    /// <summary>
    /// 「地震预警」插件装了没。没装时地震提醒那一项置灰、下方给出提示——
    /// 它只是个通知提供方，没装的话这个开关调了也没有用。
    /// 页面打开期间复查，允许插件延迟注册。
    /// </summary>
    public bool IsEarthquakePluginAvailable => _earthquakePluginAvailable;

    /// <summary>没装「地震预警」插件时，在那一项下方给出原因。</summary>
    public bool ShowEarthquakePluginHint => !_earthquakePluginAvailable;

    private bool _collectionWasOpen = AlgorithmChoiceReporter.IsCollectionOpen;
    private bool _earthquakePluginAvailable;
    private readonly DispatcherTimer _earthquakeCheck = new() { Interval = TimeSpan.FromSeconds(5) };

    private void RefreshEarthquakeAvailability(object? sender, EventArgs e)
    {
        var available = CheckEarthquakePlugin();
        if (_collectionWasOpen != IsCollectionOpen)
        {
            _collectionWasOpen = IsCollectionOpen;
            NotifyAlgorithmSettings();
        }
        if (_earthquakePluginAvailable == available) return;
        _earthquakePluginAvailable = available;
        OnPropertyChanged(nameof(IsEarthquakePluginAvailable));
        OnPropertyChanged(nameof(ShowEarthquakePluginHint));
        OnPropertyChanged(nameof(ShowEarthquakeReminder));
    }

    private static bool CheckEarthquakePlugin()
    {
        try
        {
            return Plugin.ServiceProvider is { } sp && new EarthquakeReader(sp).IsAvailable();
        }
        catch
        {
            return false;
        }
    }


    public bool InterfaceAnimations
    {
        get => _settings.InterfaceAnimations;
        set => _settings.InterfaceAnimations = value;
    }

    public bool ShowCiMainWindow
    {
        get => _settings.ShowCiMainWindow;
        set => _settings.ShowCiMainWindow = value;
    }

    /// <summary>是否在 CI 托盘右键菜单显示「进入大屏时钟」入口。</summary>
    public bool ShowTrayMenuEntry
    {
        get => _settings.ShowTrayMenuEntry;
        set { _settings.ShowTrayMenuEntry = value; OnPropertyChanged(nameof(ShowTrayMenuEntry)); }
    }

    /// <summary>最小化超过设定时间后暂停运行（不关窗口，任务栏入口保留）。</summary>
    public bool PauseWhenMinimized
    {
        get => _settings.PauseWhenMinimized;
        set { _settings.PauseWhenMinimized = value; OnPropertyChanged(nameof(PauseWhenMinimized)); }
    }

    public int MinimizePauseMinutes
    {
        get => _settings.MinimizePauseMinutes;
        set
        {
            _settings.MinimizePauseMinutes = value;
            OnPropertyChanged(nameof(MinimizePauseMinutes));
            OnPropertyChanged(nameof(MinimizePauseMinutesText));
        }
    }

    public string MinimizePauseMinutesText => $"{_settings.MinimizePauseMinutes} 分钟";

    // ===== 外观颜色（HSV 颜色选择器，Avalonia.Controls.ColorPicker 双向绑定） =====

    // ColorPicker 的 Color 属性是 Avalonia.Media.Color（默认 TwoWay），
    // 这里把它与 PluginSettings 的 hex string 互相转换；Color.ToString() 输出 #AARRGGBB，Color.Parse 可读回。

    /// <summary>色块上显示的值（就是设置里存的那个；解析不了就按黑色显示）。</summary>
    private static Color DisplayColor(string hex)
    {
        try { return Color.Parse(hex); }
        catch { return Colors.Black; }
    }

    public Color BackgroundColorValue
    {
        get => DisplayColor(_settings.BackgroundColor);
        set
        {
            _settings.BackgroundColor = value.ToString();
            OnPropertyChanged(nameof(BackgroundColorValue));
            OnPropertyChanged(nameof(BackgroundColorBrush));
            OnPropertyChanged(nameof(BackgroundColorHex));
        }
    }

    public Color FontColorValue
    {
        get => DisplayColor(_settings.FontColor);
        set
        {
            _settings.FontColor = value.ToString();
            OnPropertyChanged(nameof(FontColorValue));
            OnPropertyChanged(nameof(FontColorBrush));
            OnPropertyChanged(nameof(FontColorHex));
        }
    }

    public Color ProgressColorValue
    {
        get => DisplayColor(_settings.ProgressColor);
        set
        {
            _settings.ProgressColor = value.ToString();
            OnPropertyChanged(nameof(ProgressColorValue));
            OnPropertyChanged(nameof(ProgressColorBrush));
            OnPropertyChanged(nameof(ProgressColorHex));
        }
    }

    public Color CourseInfoColorValue
    {
        get => DisplayColor(_settings.CourseInfoColor);
        set
        {
            _settings.CourseInfoColor = value.ToString();
            OnPropertyChanged(nameof(CourseInfoColorValue));
            OnPropertyChanged(nameof(CourseInfoColorBrush));
            OnPropertyChanged(nameof(CourseInfoColorHex));
        }
    }

    public Color NoiseTitleColorValue
    {
        get => DisplayColor(_settings.NoiseTitleColor);
        set
        {
            _settings.NoiseTitleColor = value.ToString();
            OnPropertyChanged(nameof(NoiseTitleColorValue));
            OnPropertyChanged(nameof(NoiseTitleColorBrush));
            OnPropertyChanged(nameof(NoiseTitleColorHex));
        }
    }

    // 供 ColorPicker 自定义预览（大色块）绑定：色块填充色 + 显示用 #RRGGBB
    public IBrush BackgroundColorBrush => new SolidColorBrush(BackgroundColorValue);
    public string BackgroundColorHex => ToHexRgb(BackgroundColorValue);
    public IBrush FontColorBrush => new SolidColorBrush(FontColorValue);
    public string FontColorHex => ToHexRgb(FontColorValue);
    public IBrush ProgressColorBrush => new SolidColorBrush(ProgressColorValue);
    public string ProgressColorHex => ToHexRgb(ProgressColorValue);
    public IBrush CourseInfoColorBrush => new SolidColorBrush(CourseInfoColorValue);
    public string CourseInfoColorHex => ToHexRgb(CourseInfoColorValue);
    public IBrush NoiseTitleColorBrush => new SolidColorBrush(NoiseTitleColorValue);
    public string NoiseTitleColorHex => ToHexRgb(NoiseTitleColorValue);

    /// <summary>降水提醒色：预览里的降雨行与设置页色块都用它。</summary>

    /// <summary>Color → #RRGGBB（去掉 alpha，设置界面显示友好）。</summary>
    private static string ToHexRgb(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public string ClockFontSizeText => $"{_settings.ClockFontSize}px";

    public string CourseInfoFontSizeText => $"{_settings.CourseInfoFontSize}px";

    public string CountFontSizeText => $"{_settings.CountFontSize}px";

    public string ClockPositionPercentText => $"{_settings.ClockPositionPercent:0}%";

    public string VolumePositionPercentText => $"{_settings.VolumePositionPercent:0}%";

    // ===== 飞书推送 =====

    public bool CourseInfoBetweenClockAndMeter
    {
        get => _settings.CourseInfoBetweenClockAndMeter;
        set => _settings.CourseInfoBetweenClockAndMeter = value;
    }

    public bool CanAdjustCourseInfoPosition => ShowCourseInfo && CourseInfoBetweenClockAndMeter;

    public double CourseInfoPositionPercent
    {
        get => _settings.CourseInfoPositionPercent;
        set
        {
            if (_settings.CourseInfoPositionPercent == value) return;
            BeginLayoutAdjust();
            _settings.CourseInfoPositionPercent = value;
        }
    }

    public string CourseInfoPositionPercentText => $"{CourseInfoPositionPercent:0}%";

    public bool EnableFeishuNotify
    {
        get => _settings.EnableFeishuNotify;
        set
        {
            if (_settings.EnableFeishuNotify == value) return;
            _settings.EnableFeishuNotify = value;
            OnPropertyChanged(nameof(EnableFeishuNotify));
            OnPropertyChanged(nameof(FeishuContentVisible));
            OnPropertyChanged(nameof(FeishuExpanderGlyph));
        }
    }

    /// <summary>展开状态独立于推送开关，启用后也允许折叠。</summary>
    public bool FeishuContentVisible => _settings.FeishuSectionExpanded;

    public string FeishuExpanderGlyph => FeishuContentVisible ? "▾" : "▸";

    private void FeishuHeader_Click(object? sender, RoutedEventArgs e)
    {
        _settings.FeishuSectionExpanded = !_settings.FeishuSectionExpanded;
        OnPropertyChanged(nameof(FeishuContentVisible));
        OnPropertyChanged(nameof(FeishuExpanderGlyph));
    }

    public string FeishuWebhookUrl
    {
        get => _settings.FeishuWebhookUrl;
        set { _settings.FeishuWebhookUrl = value ?? ""; OnPropertyChanged(nameof(FeishuWebhookUrl)); }
    }

    public string FeishuSecret
    {
        get => _settings.FeishuSecret;
        set { _settings.FeishuSecret = value ?? ""; OnPropertyChanged(nameof(FeishuSecret)); }
    }

    public string DeviceName
    {
        get => _settings.DeviceName;
        set { _settings.DeviceName = value ?? ""; OnPropertyChanged(nameof(DeviceName)); }
    }

    public double FeishuCooldownSeconds
    {
        get => _settings.FeishuCooldownSeconds;
        set
        {
            _settings.FeishuCooldownSeconds = (int)value;
            OnPropertyChanged(nameof(FeishuCooldownSeconds));
            OnPropertyChanged(nameof(FeishuCooldownSecondsText));
        }
    }

    public string FeishuCooldownSecondsText
        => _settings.FeishuCooldownSeconds <= 0 ? "不限制" : $"{_settings.FeishuCooldownSeconds} 秒";

    public double FeishuTimeoutSeconds
    {
        get => _settings.FeishuTimeoutSeconds;
        set
        {
            _settings.FeishuTimeoutSeconds = (int)value;
            OnPropertyChanged(nameof(FeishuTimeoutSeconds));
            OnPropertyChanged(nameof(FeishuTimeoutSecondsText));
        }
    }

    public string FeishuTimeoutSecondsText => $"{_settings.FeishuTimeoutSeconds} 秒";

    public bool FeishuDirectConnection
    {
        get => _settings.FeishuDirectConnection;
        set
        {
            _settings.FeishuDirectConnection = value;
            OnPropertyChanged(nameof(FeishuDirectConnection));
        }
    }

    public bool FeishuNotifyNoise
    {
        get => _settings.FeishuNotifyNoise;
        set
        {
            _settings.FeishuNotifyNoise = value;
            OnPropertyChanged(nameof(FeishuNotifyNoise));
            OnPropertyChanged(nameof(FeishuNotifyNormal));
        }
    }

    public bool FeishuNotifyNormal
    {
        get => _settings.FeishuNotifyNormal;
        set
        {
            _settings.FeishuNotifyNormal = value;
            OnPropertyChanged(nameof(FeishuNotifyNormal));
        }
    }

    public bool FeishuLessonSummary
    {
        get => _settings.FeishuLessonSummary;
        set { _settings.FeishuLessonSummary = value; OnPropertyChanged(nameof(FeishuLessonSummary)); }
    }

    public bool FeishuNotifyEnterExit
    {
        get => _settings.FeishuNotifyEnterExit;
        set
        {
            _settings.FeishuNotifyEnterExit = value;
            OnPropertyChanged(nameof(FeishuNotifyEnterExit));
        }
    }

    private string _feishuTestStatus = "";
    public string FeishuTestStatus
    {
        get => _feishuTestStatus;
        set { _feishuTestStatus = value; OnPropertyChanged(nameof(FeishuTestStatus)); }
    }

    /// <summary>测试发送：忽略启用开关，直接校验 Webhook 是否可用。</summary>
    public async void TestFeishu_Click(object? sender, RoutedEventArgs e)
    {
        var notifier = Plugin.ServiceProvider?.GetService<FeishuNotifier>();
        if (notifier is null)
        {
            FeishuTestStatus = "❌ 推送服务不可用";
            return;
        }

        // 立即写盘，保证测试用的是界面上刚填的地址 / 密钥
        try { Plugin.SaveSettings(); } catch { }

        FeishuTestStatus = "发送中…";
        var (ok, msg) = await notifier.SendTestAsync();
        FeishuTestStatus = ok ? "✅ 发送成功，请查看飞书群" : $"❌ 发送失败：{msg}";
    }

    // ===== 打小报告 =====

    public bool EnableSnitch
    {
        get => _settings.EnableSnitch;
        set { _settings.EnableSnitch = value; OnPropertyChanged(nameof(EnableSnitch)); }
    }

    public string SnitchHotkey
    {
        get => _settings.SnitchHotkey;
        set { _settings.SnitchHotkey = value ?? ""; OnPropertyChanged(nameof(SnitchHotkey)); }
    }

    private string _snitchTestStatus = "";
    public string SnitchTestStatus
    {
        get => _snitchTestStatus;
        set { _snitchTestStatus = value; OnPropertyChanged(nameof(SnitchTestStatus)); }
    }

    public async void TestSnitch_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var service = Plugin.ServiceProvider?.GetService<SnitchHotkeyService>();
        if (service is null)
        {
            SnitchTestStatus = "❌ 热键服务不可用";
            return;
        }

        if (!SnitchHotkeyService.TryParseHotkey(_settings.SnitchHotkey, out _, out _))
        {
            SnitchTestStatus = $"❌ 快捷键格式不正确：{_settings.SnitchHotkey}（示例 Ctrl+Alt+R）";
            return;
        }

        try { Plugin.SaveSettings(); } catch { }
        SnitchTestStatus = "执行中：发送报告卡片…";
        SnitchTestStatus = await service.TriggerAsync(ignoreCooldown: true);
    }

    public new event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>设置页里一个摄像头的勾选项。勾选变化立刻写回设置（大屏时钟那边每秒会重算提醒）。</summary>
public class CameraDeviceItem : INotifyPropertyChanged
{
    private readonly SettingsPage _parent;
    private readonly CameraDevice _device;
    private bool _isSelected;

    /// <summary>列表上显示的名字。同名设备（一体机 + 展台）各带一小段设备路径，
    /// 免得两行同样文字分不出哪个是哪个。</summary>
    public string Name { get; }

    /// <summary>悬停提示：设备名 + 完整设备路径。</summary>
    public string PathTip { get; }

    /// <summary>写回设置的一行（名字 + 接口路径，见 <see cref="MonitoredCamera.ToSettingValue"/>）。</summary>
    internal string SettingValue => new MonitoredCamera(_device.Name, _device.SymbolicLink).ToSettingValue();

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            _parent.SaveCameraSelection();
        }
    }

    public CameraDeviceItem(CameraDevice device, string displayName, bool isSelected, SettingsPage parent)
    {
        _device = device;
        Name = displayName;
        PathTip = device.SymbolicLink.Length == 0 ? device.Name : device.SymbolicLink;
        _isSelected = isSelected;
        _parent = parent;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public class CourseSelectionItem : INotifyPropertyChanged
{
    private readonly SettingsPage _parent;
    private string? _selectedName;
    public List<string> AllCourses { get; }
    public ICommand RemoveCommand { get; }

    public string? SelectedName
    {
        get => _selectedName;
        set
        {
            if (_selectedName == value) return;
            _selectedName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedName)));
            if (!string.IsNullOrWhiteSpace(value)) _parent.OnCourseSelectionChanged();
        }
    }

    public CourseSelectionItem(List<string> allCourses, string? initial, SettingsPage parent)
    {
        _parent = parent; AllCourses = allCourses; _selectedName = initial;
        RemoveCommand = new RelayCommand(() => parent.RemoveCourse(this));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

