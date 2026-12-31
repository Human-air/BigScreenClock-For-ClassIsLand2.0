using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    private const string RunCategory = "运行";
    private const string AppearanceCategory = "外观";
    private readonly Dictionary<string, Control[]> _groups = new();
    private Dictionary<string, double> _positions = new();
    internal event Action? CollapseRequested;

    private void CollapseQuickSettings_Click(object? sender, RoutedEventArgs e) => CollapseRequested?.Invoke();

    internal void RestoreQuickNavigation(string? category, Dictionary<string, double> positions)
    {
        // 只共享分类和滚动数值，不缓存含密码输入或外部事件订阅的页面。
        _positions = positions;
        Navigate(category);
    }
    internal string? Category { get; private set; }
    private bool _previewOnly;

    private void SetupNavigation()
    {
        AddGroup("显示开关", "课程信息、课表、日期、天气和摄像头", SectionShowSwitches);
        AddGroup(RunCategory, "触发课程、界面动画、最小化和诊断中心", SectionTriggerCourse, SectionRun, SectionDiagnostics);
        AddGroup("教室音量", "音量检测、环境校准、记录参数和课堂统计", SectionVolume, SectionRecordParams);
        AddGroup("场景模式", "午休、晚自习和自定义场景", SectionScenes);
        AddGroup(AppearanceCategory, "主题、背景、玻璃效果和组件位置", SectionAppearance);
        AddGroup("飞书推送", "提醒、课堂汇总和机器人设置", SectionFeishu);
        AddGroup("迁移与保护", "设置迁移、访问保护和数据收集", SectionMigration, SectionProtection);
        if (!Embedded) RootGrid.SizeChanged += (_, _) => AdaptColumns();
    }

    private void AddGroup(string name, string note, params Control[] sections)
    {
        _groups.Add(name, sections);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        var text = new StackPanel { Spacing = 3 };
        var heading = sections.Contains(SectionFeishu)
            ? ((Avalonia.Controls.Templates.IDataTemplate)Resources["FeishuHeading"]!).Build(null)
            : null;
        text.Children.Add(heading ?? new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, FontSize = 15 });
        text.Children.Add(new TextBlock { Text = note, FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap });
        row.Children.Add(text);
        var arrow = new TextBlock { Text = "›", VerticalAlignment = VerticalAlignment.Center, FontSize = 20, Opacity = .65 };
        Grid.SetColumn(arrow, 1);
        row.Children.Add(arrow);
        var button = new Button
        {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14, 10),
            CornerRadius = new CornerRadius(7)
        };
        button.Click += (_, _) => Navigate(name);
        Categories.Children.Add(button);
    }

    private void ToggleCategories(object? sender, RoutedEventArgs e) => Navigate(null);

    internal void Navigate(string? name)
    {
        SettingQuery.Clear();
        RevealHook.IsChecked = false;
        if (Category == name) return;
        ClearMarks.IsChecked = false;
        StatisticsText.IsVisible = SettingsBands.IsVisible = false;
        if (IsLoaded) _positions[Category ?? ""] = ScrollPosition;
        Category = name;
        Categories.IsVisible = name == null;
        BackToCategories.IsVisible = DetailSections.IsVisible = name != null;
        BackToCategories.Content = $"‹  全部设置    /    {name}";
        foreach (var (key, sections) in _groups)
            foreach (var section in sections) section.IsVisible = key == name;
        if (!IsLoaded) return;
        if (name == "教室音量") RefreshCalibration();
        if (name == RunCategory) RefreshDiagnostics();
        if (name == "场景模式") RenderScenes();
        Dispatcher.UIThread.Post(() =>
        {
            if (Category == name && IsLoaded) ScrollPosition = _positions.GetValueOrDefault(name ?? "");
        }, DispatcherPriority.Loaded);
    }

    private void TogglePreview(object? sender, RoutedEventArgs e)
    {
        _previewOnly = !_previewOnly;
        AdaptColumns();
    }

    private void AdaptColumns()
    {
        var width = RootGrid.Bounds.Width;
        var narrow = width < 700;
        if (!narrow && _previewOnly) _previewOnly = false;
        PreviewToggle.IsVisible = narrow;
        PreviewToggle.Content = _previewOnly ? "返回设置" : "预览与更新说明";
        OptionsPanel.IsVisible = !_previewOnly;
        PreviewPanel.IsVisible = !narrow || _previewOnly;
        RootGrid.ColumnDefinitions[0].Width = _previewOnly ? new GridLength(0) : GridLength.Star;
        RootGrid.ColumnDefinitions[1].Width = _previewOnly ? GridLength.Star
            : new GridLength(narrow ? 0 : Math.Clamp(width - 432, 260, 360));
    }
}
