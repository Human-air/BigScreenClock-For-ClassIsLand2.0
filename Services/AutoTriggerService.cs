using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Enums;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EveningSelfStudyClock.Services;

/// <summary>
/// 自动触发服务：监听课程事件，在目标课程（如晚自习）时自动显示全屏时钟窗口。
///
/// 触发逻辑：
/// - OnClass 事件 + 当前课程匹配目标 → 显示时钟（幂等）
/// - OnClass 事件 + 当前不匹配 → 只隐藏由触发课程打开的时钟
/// - AfterSchool → 隐藏时钟
/// - Breaking 课间不做操作（连堂自然保持显示）
/// - 窗口被手动关闭后，下一节目标课程 OnClass 会自动重新打开（天然幂等）
/// </summary>
public class AutoTriggerService : BackgroundService
{
    private readonly PluginSettings _settings;
    private readonly FullScreenClockViewModel _viewModel;
    private readonly IServiceProvider _serviceProvider;
    private ILessonsService? _lessonsService;

    public AutoTriggerService(
        PluginSettings settings,
        FullScreenClockViewModel viewModel,
        IServiceProvider serviceProvider)
    {
        _settings = settings;
        _viewModel = viewModel;
        _serviceProvider = serviceProvider;

        // 捕获 ServiceProvider 供 SettingsPage 使用
        Plugin.ServiceProvider = serviceProvider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 等待应用启动完成
        await Task.Delay(1000, stoppingToken);

        try
        {
            _lessonsService = _serviceProvider.GetService<ILessonsService>();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AutoTrigger] 无法获取 ILessonsService: {ex}");
            return;
        }

        if (_lessonsService == null)
        {
            System.Diagnostics.Debug.WriteLine("[AutoTrigger] ILessonsService 不可用，自动触发禁用");
            return;
        }

        // 监听关键事件
        _lessonsService.OnClass += OnClassOrStateChanged;
        _lessonsService.OnAfterSchool += OnAfterSchool;
        _lessonsService.CurrentTimeStateChanged += OnClassOrStateChanged;

        // 再挂一层心跳：临时课表 / 手动换课表这类「上课中途把当前课程换掉」的操作不会发 OnClass，
        // CurrentTimeStateChanged 也不一定跟着响，光靠上面两个事件会漏。
        // DoCheck 只在「状态或课程真的变了」时才动手，所以每秒跑一次也不会重复开关窗口。
        _lessonsService.PostMainTimerTicked += OnClassOrStateChanged;

        try
        {
            // 初始检查也在 finally 保护范围内，失败时仍会摘掉课程服务订阅。
            await Dispatcher.UIThread.InvokeAsync(DoCheck, DispatcherPriority.Normal, stoppingToken);
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // 正常取消
        }
        finally
        {
            _lessonsService.OnClass -= OnClassOrStateChanged;
            _lessonsService.OnAfterSchool -= OnAfterSchool;
            _lessonsService.CurrentTimeStateChanged -= OnClassOrStateChanged;
            _lessonsService.PostMainTimerTicked -= OnClassOrStateChanged;
        }
    }

    private void OnClassOrStateChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) DoCheck();
        else Dispatcher.UIThread.Post(DoCheck);
    }

    private void OnAfterSchool(object? sender, EventArgs e)
    {
        _viewModel.Hide();
    }

    // 上一次看到的「时间状态 + 课程名」。心跳每秒都会进来，靠它只处理真正变化的那一次。
    private TimeState _lastState;
    private string? _lastSubject;
    private bool _hasSnapshot;

    private void DoCheck()
    {
        if (_lessonsService == null) return;

        var currentState = _lessonsService.CurrentState;
        string? subjectName = _lessonsService.CurrentSubject?.Name;

        // 同一课程内的心跳不重复执行开关窗口操作。
        if (_hasSnapshot && currentState == _lastState && subjectName == _lastSubject) return;
        _hasSnapshot = true;
        _lastState = currentState;
        _lastSubject = subjectName;

        if (currentState != TimeState.OnClass) return;

        // 启动检查和运行中的切课事件共用此入口。失败时保留快照，避免心跳每秒重试。
        try
        {
            if (_settings.IsTargetCourse(subjectName))
                _viewModel.ShowForTargetCourse();
            else
                _viewModel.HideForNonTargetCourse();
        }
        catch (Exception ex)
        {
            BackgroundDiagnostics.Write("auto-trigger-failed", "action=update-window", ex);
            _serviceProvider.GetService<ILogger<AutoTriggerService>>()?
                .LogError(ex, "根据课程状态切换大屏时钟失败，已跳过本次触发。");
        }
    }

    /// <summary>
    /// 手动显示全屏时钟（供自动化/手动调用）
    /// </summary>
    public void ManualShow() => _viewModel.Show();

    /// <summary>
    /// 手动隐藏全屏时钟
    /// </summary>
    public void ManualHide() => _viewModel.Hide();

    /// <summary>
    /// 当前是否正在显示
    /// </summary>
    public bool IsShowing => _viewModel.IsWindowVisible;
}
