using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    private readonly Dictionary<string, Control[]> _groups = new();
    private readonly Dictionary<string, double> _positions = new();
    internal string? Category { get; private set; }
    private bool _previewOnly;

    private void SetupNavigation()
    {
        AddGroup("显示与提醒", "课程信息、课表、日期、天气和摄像头", SectionShowSwitches);
        AddGroup("外观与布局", "主题、背景、玻璃效果和组件位置", SectionAppearance);
        AddGroup("教室音量与吵闹计数", "环境校准、阈值、记录规则和课堂统计", SectionVolume, SectionRecordParams);
        AddGroup("场景与运行", "午休、晚自习、触发课程和运行设置", SectionScenes, SectionTriggerCourse, SectionRun);
        AddGroup("飞书推送", "提醒、课堂汇总和机器人设置", SectionFeishu);
        AddGroup("保护与迁移", "访问密码、设置导入与导出", SectionProtection, SectionMigration);
        AddGroup(DiagnosticsCategory, "运行状态、内存、背景和设备，导出诊断日志", SectionDiagnostics);
        if (!Embedded) RootGrid.SizeChanged += (_, _) => AdaptColumns();
    }

    private void AddGroup(string name, string note, params Control[] sections)
    {
        _groups.Add(name, sections);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        var text = new StackPanel { Spacing = 3 };
        text.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, FontSize = 15 });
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
        if (Category == name) return;
        EndCalibration();
        StatisticsText.IsVisible = false;
        _positions[Category ?? ""] = ScrollPosition;
        Category = name;
        Categories.IsVisible = name == null;
        BackToCategories.IsVisible = DetailSections.IsVisible = name != null;
        BackToCategories.Content = $"‹  全部设置    /    {name}";
        foreach (var (key, sections) in _groups)
            foreach (var section in sections) section.IsVisible = key == name;
        if (!IsLoaded) return;
        if (name == DiagnosticsCategory) RefreshDiagnostics();
        Dispatcher.UIThread.Post(() =>
        {
            if (Category == name && IsLoaded) ScrollPosition = _positions.GetValueOrDefault(name ?? "");
        }, DispatcherPriority.Loaded);
    }

    private void TogglePreview(object? sender, RoutedEventArgs e)
    {
        _previewOnly = !_previewOnly;
        if (_previewOnly) EndCalibration();
        AdaptColumns();
    }

    private void AdaptColumns()
    {
        var width = RootGrid.Bounds.Width;
        var narrow = width < 700;
        if (!narrow) _previewOnly = false;
        PreviewToggle.IsVisible = narrow;
        PreviewToggle.Content = _previewOnly ? "返回设置" : "预览与更新说明";
        OptionsPanel.IsVisible = !_previewOnly;
        PreviewPanel.IsVisible = !narrow || _previewOnly;
        RootGrid.ColumnDefinitions[0].Width = _previewOnly ? new GridLength(0) : GridLength.Star;
        RootGrid.ColumnDefinitions[1].Width = _previewOnly ? GridLength.Star
            : new GridLength(narrow ? 0 : Math.Clamp(width - 432, 260, 360));
    }
}
