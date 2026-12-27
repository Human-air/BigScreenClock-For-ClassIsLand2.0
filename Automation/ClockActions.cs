using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Automation;
using ClassIsland.Core.Attributes;
using EveningSelfStudyClock.ViewModels;

namespace EveningSelfStudyClock.Automation;

[ActionInfo("F0BEF813-CC4C-48B7-B073-513C7BD350B1", "显示大屏时钟", "\ue4c4", defaultGroupToMenu: "大屏时钟")]
public sealed class ShowClockAction(FullScreenClockViewModel viewModel) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await Dispatcher.UIThread.InvokeAsync(viewModel.Show);
    }
}

[ActionInfo("EA32DD33-DA7D-4076-9AD0-259BFF886914", "隐藏大屏时钟", "\ue4cc", defaultGroupToMenu: "大屏时钟")]
public sealed class HideClockAction(FullScreenClockViewModel viewModel) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await Dispatcher.UIThread.InvokeAsync(viewModel.Hide);
    }
}

[ActionInfo("96E915CF-566C-465A-BFF3-F68079A849E1", "最小化大屏时钟", "\ue4cc", defaultGroupToMenu: "大屏时钟")]
public sealed class MinimizeClockAction(FullScreenClockViewModel vm) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await Dispatcher.UIThread.InvokeAsync(vm.Minimize);
    }
}

[ActionInfo("FCEDBC25-FAD7-4871-8300-427845AE1096", "展开大屏课表", "\ue4c4", defaultGroupToMenu: "大屏时钟")]
public sealed class OpenTimetableAction(FullScreenClockViewModel vm) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await Dispatcher.UIThread.InvokeAsync(() => vm.SetTimetable(true));
    }
}

[ActionInfo("BACE1BD7-6B1A-4A9B-BB06-45D91553FE35", "收起大屏课表", "\ue4cc", defaultGroupToMenu: "大屏时钟")]
public sealed class CloseTimetableAction(FullScreenClockViewModel vm) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await Dispatcher.UIThread.InvokeAsync(() => vm.SetTimetable(false));
    }
}

public abstract class ClockTrigger(FullScreenClockViewModel vm, ClockSignal signal) : TriggerBase
{
    public override void Loaded()
    {
        vm.Signal -= OnSignal;
        vm.Signal += OnSignal;
    }

    public override void UnLoaded() => vm.Signal -= OnSignal;
    private void OnSignal(ClockSignal value)
    {
        if (value == signal) Trigger();
    }
}

[TriggerInfo("com.bigscreen.clock.opened", "大屏时钟开启时", "\ue4c4")]
public sealed class ClockOpenedTrigger(FullScreenClockViewModel vm) : ClockTrigger(vm, ClockSignal.Opened);

[TriggerInfo("com.bigscreen.clock.closed", "大屏时钟退出时", "\ue4cc")]
public sealed class ClockClosedTrigger(FullScreenClockViewModel vm) : ClockTrigger(vm, ClockSignal.Closed);

[TriggerInfo("com.bigscreen.clock.normal", "大屏时钟记录一次一般时", "\ue4c4")]
public sealed class NormalRecordedTrigger(FullScreenClockViewModel vm) : ClockTrigger(vm, ClockSignal.Normal);

[TriggerInfo("com.bigscreen.clock.noisy", "大屏时钟记录一次吵闹时", "\ue4c4")]
public sealed class NoisyRecordedTrigger(FullScreenClockViewModel vm) : ClockTrigger(vm, ClockSignal.Noisy);
