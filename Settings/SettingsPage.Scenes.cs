using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.Views;
using Microsoft.Extensions.DependencyInjection;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    public bool SceneControlsLocked => IsAppearanceLocked || IsRecordParamsLocked || IsShowSwitchesLocked || IsNotifyLocked;
    public string CurrentSceneName => _settings.Scenes.Choices().FirstOrDefault(x => x.Key == _settings.Scenes.Key).Name ?? "默认场景";
    private bool _queuedSceneChange;
    private (string Key, string Name)[] _choices = [];
    private Action? _sceneConfirm, _discardChanges;
    private readonly VisualTween _sceneAnimation = new();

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

    private void RefreshSceneControls()
    {
        _choices = _settings.Scenes.Choices().ToArray();
        UpdateSceneStatus();
    }

    private void ScheduleSceneRefresh()
    {
        if (_queuedSceneChange || !IsLoaded) return;
        _queuedSceneChange = true;
        Dispatcher.UIThread.Post(() =>
        {
            _queuedSceneChange = false;
            if (IsLoaded) UpdateSceneStatus();
        }, DispatcherPriority.Background);
    }

    private void UpdateSceneStatus()
    {
        SceneChanges.IsVisible = !SceneControlsLocked && _settings.SceneEditStart != null;
        if (SceneChanges.IsVisible) EditingSceneTitle.Text = $"正在编辑「{CurrentSceneName}」";
        if (Category == "场景模式") RenderScenes();
    }

    private void RenderScenes()
    {
        SceneCards.Children.Clear();
        var state = _settings.Scenes;
        foreach (var (key, name) in _choices)
        {
            var active = key == state.Key;
            var pending = active ? state.Changed(_settings) : state.Drafts.ContainsKey(key);
            var p = active ? SceneProfile.Capture(_settings) : state.Drafts.GetValueOrDefault(key) ?? state.Profile(_settings, key);
            if (p == null) continue;
            var bg = !p.Wallpaper ? "纯色背景" : p.Dim == 0 ? "自定义背景" :
                (p.Dim < 0 ? "背景压暗 " : "背景提亮 ") + $"{Math.Abs(p.Dim):0}%";
            var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = name + (active && key != "Original" ? " · 当前" : "") + (pending ? " · 未保存" : ""), FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap });
            info.Children.Add(new TextBlock { Text = $"时钟亮度 {p.Brightness}% · {bg} · {(p.Course ? "显示课程" : "隐藏课程")} · {(p.Recording ? "开启计数" : "关闭计数")}",
                FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = .78 });
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
            row.Children.Add(info);
            var edit = active && key != "Original";
            var use = new Button { Content = edit ? "更改设置" : active ? "使用中" : "启用", IsEnabled = !active || edit, VerticalAlignment = VerticalAlignment.Center };
            use.Click += (_, _) =>
            {
                if (edit && key == _settings.Scenes.Key) BeginSceneEdit();
                else RequestSwitch(key);
            };
            Grid.SetColumn(use, 1);
            row.Children.Add(use);
            var menu = new MenuFlyout();
            void Option(string title, Action run)
            {
                var item = new MenuItem { Header = title };
                item.Click += (_, _) => { if (!SceneControlsLocked) run(); };
                menu.Items.Add(item);
            }
            Option("复制场景", () => EditName(key, false));
            if (key != "Original")
            {
                Option("重命名", () => EditName(key, true));
                if (key is "Study" or "Nap") Option("恢复预设", () => ResetScene(key, name));
                else Option("删除场景", () => DeleteScene(key, name));
            }
            var more = new Button { Content = "⋯", Flyout = menu, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(more, "管理" + name);
            Grid.SetColumn(more, 2);
            row.Children.Add(more);
            SceneCards.Children.Add(new Border { Child = row, Background = new SolidColorBrush(Color.FromArgb(17,128,128,128)),
                Padding = new Thickness(12), CornerRadius = new CornerRadius(6) });
        }
    }

    private void RequestSwitch(string key)
    {
        if (SceneControlsLocked || key == _settings.Scenes.Key) return;
        if (!_settings.Scenes.Changed(_settings)) { ClockScenes.Switch(_settings, key); return; }
        AskScene("保存当前场景的修改？", "放弃后将恢复该场景上次保存的配置。", "保存并切换",
            () => { StoreCurrent(); ClockScenes.Switch(_settings, key); },
            () => ClockScenes.Switch(_settings, key, discard: true));
    }

    private void StoreCurrent()
    {
        if (SceneControlsLocked || _settings.ActiveScene == ClockScene.Original) return;
        var state = _settings.Scenes;
        _settings.SceneEditStart = null;
        _settings.Scenes = state.Store(state.Key, SceneProfile.Capture(_settings));
    }
    private void BeginSceneEdit()
    {
        if (SceneControlsLocked || _settings.ActiveScene == ClockScene.Original) return;
        _settings.SceneEditStart ??= SceneProfile.Capture(_settings);
        _positions[""] = 0;
        Navigate(null);
        UpdateSceneStatus();
    }

    private void SaveScene(object? sender, RoutedEventArgs e)
    {
        if (_settings.SceneEditStart != null) StoreCurrent();
    }

    private void UndoScene(object? sender, RoutedEventArgs e)
    {
        if (SceneControlsLocked || _settings.SceneEditStart is not { } previous) return;
        _settings.ApplyingScene = true;
        try { previous.Apply(_settings); }
        finally { _settings.ApplyingScene = false; }
        _settings.SceneEditStart = null;
        _settings.RefreshScene();
    }

    private void NewScene(object? sender, RoutedEventArgs e) => EditName(_settings.Scenes.Key, false);
    private void EditName(string key, bool rename)
    {
        var name = _choices.First(x => x.Key == key).Name;
        AskScene(rename ? "重命名场景" : "新建场景",
            rename ? "改名不会改变自动化的目标场景。" : "复制所选场景的当前配置，之后可在各分类独立调整。原场景未保存的修改会保留为草稿。",
            rename ? "保存名称" : "创建并启用", () =>
            {
                var value = SceneNameBox.Text?.Trim();
                if (string.IsNullOrEmpty(value) || _choices.Any(x => (!rename || x.Key != key) &&
                    string.Equals(x.Name, value, StringComparison.OrdinalIgnoreCase)))
                {
                    SceneError.Text = "请输入不重复的场景名称。";
                    return;
                }
                var state = _settings.Scenes;
                if (rename)
                {
                    if (key is "Nap" or "Study")
                        _settings.Scenes = state with { Names = new(state.Names) { [key] = value } };
                    else _settings.Scenes = state with { Custom = state.Custom.Select(x => x.Id == key ? x with { Name = value } : x).ToList() };
                    return;
                }
                if (SceneBase.SelectedIndex < 0) { SceneError.Text = "请选择基础场景。"; return; }
                var source = _choices[SceneBase.SelectedIndex].Key;
                var profile = source == state.Key ? SceneProfile.Capture(_settings) :
                    state.Drafts.GetValueOrDefault(source) ?? state.Profile(_settings, source)!;
                var item = new NamedScene(Guid.NewGuid().ToString("N"), value, profile);
                _settings.Scenes = state with { Custom = [..state.Custom, item] };
                ClockScenes.Switch(_settings, item.Id);
                BeginSceneEdit();
            });
        SceneNameBox.IsVisible = true;
        SceneNameBox.Text = rename ? name : "";
        SceneBase.IsVisible = SceneBaseLabel.IsVisible = !rename;
        SceneBase.ItemsSource = _choices.Select(x => x.Name).ToArray();
        SceneBase.SelectedIndex = Array.FindIndex(_choices, x => x.Key == key);
        SceneNameBox.Focus();
        SceneNameBox.SelectAll();
    }

    private void ResetScene(string key, string name)
    {
        AskScene("恢复预设", $"「{name}」的已保存配置和草稿将被默认预设替换。", "恢复", () =>
        {
            var state = _settings.Scenes;
            _settings.Scenes = state.Store(key, state.Profile(_settings, key, true)!);
            if (state.Key == key)
            {
                _settings.SceneEditStart = null;
                ClockScenes.Switch(_settings, key, discard: true);
            }
        });
    }

    private void DeleteScene(string key, string name)
    {
        var service = Plugin.ServiceProvider?.GetService<IAutomationService>();
        var used = service?.Workflows.Any(w => w.ActionSet.ActionItems.Any(a =>
            a.Settings is Automation.SceneSelection selected ? selected.SceneId == key :
            a.Settings?.ToString()?.Contains(key, StringComparison.OrdinalIgnoreCase) == true)) == true;
        AskScene("删除场景", $"确定删除「{name}」及其草稿？" + (used ? "当前自动化正在使用该场景。" : "") +
            "删除后指向它的自动化将跳过切换。", "删除", () =>
        {
            if (_settings.Scenes.Key == key) ClockScenes.Switch(_settings, "Original", discard: true);
            var state = _settings.Scenes;
            var drafts = new Dictionary<string, SceneProfile>(state.Drafts);
            drafts.Remove(key);
            _settings.Scenes = state with { Custom = state.Custom.Where(x => x.Id != key).ToList(), Drafts = drafts };
        });
    }

    private void AskScene(string title, string message, string confirm, Action accept, Action? discard = null)
    {
        if (SceneControlsLocked) return;
        SceneDialogTitle.Text = title;
        SceneQuestion.Text = message;
        SceneConfirm.Content = confirm;
        SceneError.Text = "";
        _sceneConfirm = accept;
        _discardChanges = discard;
        DiscardChanges.IsVisible = discard != null;
        SceneNameBox.IsVisible = SceneBase.IsVisible = SceneBaseLabel.IsVisible = false;
        SceneDialog.IsVisible = true;
        var shift = new TranslateTransform();
        SceneSheet.RenderTransform = shift;
        _sceneAnimation.Start(this, InterfaceAnimations ? 360 : 0, t =>
        {
            SceneDialog.Opacity = t;
            shift.Y = (1 - t) * 16;
        });
    }

    private void ConfirmSceneDialog(object? sender, RoutedEventArgs e)
    {
        SceneError.Text = "";
        if (!SceneControlsLocked) _sceneConfirm?.Invoke();
        if (string.IsNullOrEmpty(SceneError.Text)) CloseSceneDialog();
    }
    private void DiscardSceneDialog(object? sender, RoutedEventArgs e)
    {
        if (!SceneControlsLocked) _discardChanges?.Invoke();
        CloseSceneDialog();
    }
    private void CancelSceneDialog(object? sender, RoutedEventArgs e) => CloseSceneDialog();
    private void CloseSceneDialog()
    {
        _sceneAnimation.Stop();
        SceneDialog.IsVisible = false;
        _sceneConfirm = _discardChanges = null;
    }

    private void RefreshAfterSceneChange()
    {
        CloseSceneDialog();
        RefreshCalibration();
        _undo = _dragOrigin = null;
        NotifyThresholdsChanged();
        NotifyGlassAppearance();
        NotifyAllColorsChanged();
        // 同一设置在 CI 页面和快速设置中都有绑定，还包括文字、下拉索引及依赖开关。
        OnPropertyChanged(string.Empty);
    }

    internal static bool SceneAutomationLocked(PluginSettings settings)
    {
        const SettingsSection sections = SettingsSection.Appearance | SettingsSection.ShowSwitches |
            SettingsSection.RecordParams | SettingsSection.Notify;
        return ((SettingsSection)settings.ProtectedSections & sections) != 0 &&
               (SettingsPassword.IsSet(settings.SettingsPasswordHash) ||
                settings.LockWithManagementPassword && ComputeNeedsManagementPassword());
    }
}
