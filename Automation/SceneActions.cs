using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Automation;
using ClassIsland.Core.Attributes;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.Settings;

namespace EveningSelfStudyClock.Automation;

public abstract class SceneAction(PluginSettings settings, ClockScene target) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!SettingsPage.SceneAutomationLocked(settings))
                ClockScenes.Switch(settings, target);
        });
    }
}

[ActionInfo("5331676B-8142-4792-AF44-979641F706F1", "切换到午休场景", "\ue4c4", defaultGroupToMenu: "大屏时钟")]
public sealed class NapSceneAction(PluginSettings settings) : SceneAction(settings, ClockScene.Nap);

[ActionInfo("15586413-9551-45D4-8247-C514D1F99354", "切换到晚自习场景", "\ue4c4", defaultGroupToMenu: "大屏时钟")]
public sealed class StudySceneAction(PluginSettings settings) : SceneAction(settings, ClockScene.Study);

[ActionInfo("75BB109E-8271-4D35-A135-073564F31FCB", "恢复场景切换前的设置", "\ue4c4", defaultGroupToMenu: "大屏时钟")]
public sealed class RestoreSceneAction(PluginSettings settings) : SceneAction(settings, ClockScene.Original);

public sealed class SceneSelection
{
    public string SceneId { get; set; } = "Original";
}

[ActionInfo("61D9462A-A9AB-4D38-941F-06F9C067D13B", "切换场景", "\ue4c4", defaultGroupToMenu: "大屏时钟")]
public sealed class SwitchSceneAction(PluginSettings settings) : ActionBase<SceneSelection>
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!SettingsPage.SceneAutomationLocked(settings) && Settings?.SceneId is { } id)
                ClockScenes.Switch(settings, id);
        });
    }
}

public sealed class SwitchSceneEditor : ClassIsland.Core.Abstractions.Controls.ActionSettingsControlBase<SceneSelection>
{
    private readonly Avalonia.Controls.ComboBox _picker = new() { MinWidth = 156, PlaceholderText = "请选择场景" };
    private string[] _ids = [];

    public SwitchSceneEditor()
    {
        Content = _picker;
        Loaded += (_, _) => Refresh();
        _picker.DropDownOpened += (_, _) => Refresh();
        _picker.SelectionChanged += (_, _) =>
        {
            var index = _picker.SelectedIndex;
            if (index >= 0 && index < _ids.Length && Settings != null) Settings.SceneId = _ids[index];
        };
    }

    private void Refresh()
    {
        if (Plugin.Settings == null) return;
        var id = Settings.SceneId;
        var choices = Plugin.Settings.Scenes.Choices().ToArray();
        _ids = [];
        _picker.ItemsSource = choices.Select(x => x.Name).ToArray();
        _picker.SelectedIndex = Array.FindIndex(choices, x => x.Key == id);
        _ids = choices.Select(x => x.Key).ToArray();
        _picker.PlaceholderText = "原场景已删除，请重新选择";
    }
}
