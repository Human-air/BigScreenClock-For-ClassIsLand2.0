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
