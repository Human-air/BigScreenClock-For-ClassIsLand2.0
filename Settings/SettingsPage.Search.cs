using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    private sealed record SettingLabel(string Group, string Title, string Keywords, Control Target);
    private readonly List<SettingLabel> _labels = new();

    // 在绑定用户配置之前只收集静态标签，绝不索引输入框、设备列表、密钥或 Webhook 值。
    private void IndexSettingLabels()
    {
        foreach (var (group, sections) in _groups)
        foreach (var section in sections)
        {
            foreach (var item in section.GetLogicalDescendants().OfType<Control>())
            {
                string? title = item switch
                {
                    TextBlock text when !text.Classes.Contains("icon") => text.Text,
                    Button action => action.Content as string,
                    ComboBoxItem option => option.Content as string,
                    _ => null
                };
                if (string.IsNullOrWhiteSpace(title) || title.Length < 2 || title.StartsWith("PR#")
                    || title.StartsWith("·") || title is "此板块受密码保护" or "关闭" or "解锁") continue;
                if (title.StartsWith("Webhook")) title = "Webhook 地址";
                if (title.StartsWith("优先使用系统默认麦克风")) title = "系统默认麦克风";
                if (title.Length > 32 || title.Contains('。')) continue;
                var target = item is ComboBoxItem ? item.GetLogicalAncestors().OfType<ComboBox>().FirstOrDefault() : item;
                if (target == null) continue;
                var aliases = title switch
                {
                    "诊断中心" => "检测中心 内存 卡顿 性能 降级 日志 诊断报告 导出显示诊断 运行状态",
                    "显示开关" => "显示与提醒",
                    "音量检测" => "教室音量 麦克风 阈值",
                    "记录参数" => "吵闹计数 课堂统计 教室音量与吵闹计数",
                    "场景模式" => "场景与运行 午休 晚自习 自定义 早读",
                    "访问保护" => "保护与迁移 迁移与保护 密码 隐私",
                    "调试日志" => "日志保留",
                    AppearanceCategory => "外观与布局",
                    "玻璃效果" => "液态玻璃 磨砂 半透明",
                    "界面动画" => "过渡 动效 快速设置 弹窗 关于",
                    "系统默认麦克风" => "话筒 音频 输入设备",
                    "Webhook 地址" => "自定义机器人 链接",
                    "课表浮层" => "课程表 时间表 课表位置 查看课程",
                    "同侧空白处连点七下切换" => "半屏 快速切换 手势 黑板 七次",
                    "在大屏显示性能监控浮层" => "FPS 帧率 性能浮窗 卡顿",
                    "大屏时钟开启时显示 ClassIsland 主界面" => "CI 主界面 组件 让位",
                    _ => ""
                };
                _labels.Add(new SettingLabel(group, title, $"{title} {aliases} {group}", target));
            }
        }
        _labels.Add(new SettingLabel("教室音量", "校准样本与建议阈值", "环境校准 采集 标记 小旗 麦克风 校准样本 管理样本 建议阈值", MarkReview));
        _labels.Add(new SettingLabel("教室音量", "记录规则", "记录规则 计数说明", RecordExplanation));
        SettingQuery.TextChanged += (_, _) => RefreshSearch();
    }

    private void RefreshSearch()
    {
        var query = SettingQuery.Text?.Trim() ?? "";
        SearchHits.Children.Clear();
        SearchList.IsVisible = query.Length > 0;
        if (!SearchList.IsVisible) return;
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // 旧分类名也可以直接定位，例如“教室音量”优先跳到音量检测，同时保留显示开关的结果。
        var wholeWord = $" {query} ";
        var results = _labels.Where(label => words.All(word => label.Keywords.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(label => label.Title == label.Group &&
                    (label.Title == query || label.Keywords.Contains(wholeWord, StringComparison.OrdinalIgnoreCase)) ? 0 :
                label.Title.Equals(query, StringComparison.OrdinalIgnoreCase) ? 1 :
                label.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ? 2 : 3);
        foreach (var result in results)
        {
            var hit = new Button
            {
                Content = new TextBlock
                {
                    Text = result.Title == result.Group ? result.Title : $"{result.Group}  ›  {result.Title}",
                    FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis
                },
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Padding = new Thickness(10, 5)
            };
            hit.Click += (_, _) => JumpToSetting(result.Group, result.Target);
            SearchHits.Children.Add(hit);
        }
        if (SearchHits.Children.Count == 0)
            SearchHits.Children.Add(new TextBlock { Text = "没有找到相关设置，试试更短的关键词", FontSize = 12, Margin = new Thickness(8) });
        SearchList.Offset = default;
    }

    internal bool ClearSearch()
    {
        if (SceneDialog.IsVisible) { CloseSceneDialog(); return true; }
        if (string.IsNullOrEmpty(SettingQuery.Text)) return false;
        SettingQuery.Clear();
        return true;
    }

    private void SettingQuery_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) e.Handled = ClearSearch();
        else if (e.Key == Key.Enter && SearchHits.Children.FirstOrDefault() is Button first)
        {
            first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            e.Handled = true;
        }
    }

    private void JumpToSetting(string group, Control target)
    {
        Navigate(group);
        if (target is Expander header) header.IsExpanded = true;
        foreach (var parent in target.GetLogicalAncestors())
        {
            if (parent == CourseInfoOptions) IsCourseInfoSectionExpanded = true;
            if (parent == ReminderOptions) IsReminderSectionExpanded = true;
            if (parent == CameraOptions) IsCameraSectionExpanded = true;
            if (parent == BackgroundOptions) IsBackgroundSectionExpanded = true;
            if (parent is Expander expander) expander.IsExpanded = true;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsLoaded || Category != group || SettingsScroll.Content is not Visual content) return;
            // 依赖开关尚未开启时定位到可见的父组，不替用户更改功能或解除保护。
            var anchor = target.IsEffectivelyVisible ? target :
                target.GetLogicalAncestors().OfType<Control>().FirstOrDefault(c => c.IsEffectivelyVisible);
            if (anchor?.TranslatePoint(default, content) is not { } origin) return;
            var height = SettingsScroll.Viewport.Height;
            var inset = anchor.Bounds.Height < height ? (height - anchor.Bounds.Height) / 2 : 8;
            SettingsScroll.Offset = new Vector(0, Math.Max(0, origin.Y - inset));
            if (anchor is TextBlock label && label.Background == null)
            {
                label.Background = Brush.Parse("#55F5AD31");
                DispatcherTimer.RunOnce(() => label.ClearValue(TextBlock.BackgroundProperty), TimeSpan.FromSeconds(2));
            }
        }, DispatcherPriority.Loaded);
    }
}
