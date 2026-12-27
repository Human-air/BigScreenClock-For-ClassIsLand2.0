using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Platform;
using Avalonia.Platform;
using EveningSelfStudyClock.Helpers;
using Avalonia.Threading;
using EveningSelfStudyClock.ViewModels;

namespace EveningSelfStudyClock.Views;

/// <summary>
/// 全屏窗口。窗口本身只管窗口的事（全屏、躲鼠标、Esc/F11 退出），
/// 画面全在 <see cref="ClockSurface"/> 里 —— 设置页的预览放的也是它。
/// </summary>
public partial class FullScreenClockWindow : Window
{
    private readonly DispatcherTimer _hideCursorTimer;
    private const int FadeMilliseconds = 510;
    private readonly VisualTween _sceneFade = new();
    private bool _sceneVisible;
    private Action? _finishExit;
    private bool _pendingMinimize;
    private IDisposable? _exitTimeout;

    // 只改变不透明窗口内的场景，保留录屏兼容的 HWND 和正在工作的背景层。
    private void FadeScene(bool entering)
    {
        var start = ClockScene.Opacity;
        var end = entering ? 1d : 0d;
        Surface.PrepareWindowGlass(Plugin.Settings?.InterfaceAnimations == true);
        _sceneFade.Start(this, FadeMilliseconds, t =>
        {
            ClockScene.Opacity = start + (end - start) * t;
        }, () =>
        {
            Surface.PrepareWindowGlass(false);
            if (!entering) CompleteExit();
        });
    }

    internal void FadeOut(Action finish) => StartFadeOut(finish, minimize: false);

    internal void FadeToTaskbar(Action finish) => StartFadeOut(finish, minimize: true);

    private void StartFadeOut(Action finish, bool minimize)
    {
        if (_finishExit != null)
        {
            // 淡出时若恰好放学或按下退出，沿用当前进度，结束时退出而非留在任务栏。
            if (_pendingMinimize && !minimize)
            {
                _pendingMinimize = false;
                _finishExit = finish;
            }
            return;
        }
        if (!_sceneVisible || WindowState == WindowState.Minimized ||
            Plugin.Settings?.InterfaceAnimations != true || ClockScene.Opacity <= 0)
        {
            finish();
            return;
        }
        _pendingMinimize = minimize;
        _finishExit = finish;
        ClockScene.IsHitTestVisible = false;
        // 被其他窗口完全遮住时，系统可能停发渲染帧。退出清理不能一直等下一帧。
        _exitTimeout = DispatcherTimer.RunOnce(CompleteExit, TimeSpan.FromMilliseconds(FadeMilliseconds + 240));
        FadeScene(entering: false);
    }

    private void CompleteExit()
    {
        var finish = _finishExit;
        if (finish == null) return;
        ResetSceneMotion();
        finish();
    }

    internal void ResumeIfExiting()
    {
        if (_finishExit == null) return;
        ResetSceneMotion();
        FadeScene(entering: true);
    }

    private void ResetSceneMotion()
    {
        _exitTimeout?.Dispose();
        _exitTimeout = null;
        _finishExit = null;
        _pendingMinimize = false;
        _sceneFade.Stop();
        ClockScene.IsHitTestVisible = true;
        Surface.PrepareWindowGlass(false);
    }

    // 系统菜单和任务栏的最小化命令也走同一条路径。窗口状态已经改变时再拦截会闪回桌面。
    private nint OnClockWindowMessage(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        const uint wmSysCommand = 0x0112;
        const int scMinimize = 0xF020;
        if (!handled && message == wmSysCommand && (wParam.ToInt64() & 0xFFF0) == scMinimize &&
            _sceneVisible && ClockScene.Opacity > 0 && Plugin.Settings?.InterfaceAnimations == true &&
            DataContext is FullScreenClockViewModel { IsWindowVisible: true } vm)
        {
            handled = true;
            vm.Minimize();
        }
        return 0;
    }

    internal void SetTimetable(bool show) => Surface.SetTimetable(show);
    internal Models.GlassMode EffectiveGlassMode => Surface.EffectiveGlassMode;
    internal BackdropSnapshot ReadDiagnostics() => Surface.ReadDiagnostics();
    internal (int Batches, int Panels) GlassBakeTotals => Surface.GlassBakeTotals;

    internal void ObserveUiStall(TimeSpan now, double milliseconds) => Surface.ObserveUiStall(now, milliseconds);

    // Avalonia 11.3 的 WinUIComposition 窗口没有重定向位图，None 会回退成 Transparent。
    // 只在创建这一个 Win32 HWND 的同步调用期间选择 ANGLE 的普通 EGL 窗口表面。
    private static IWindowImpl CreateClockWindow()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var factory = Type.GetType("Avalonia.Win32.IWindowsSurfaceFactory, Avalonia.Win32");
                var locator = typeof(Application).Assembly.GetType("Avalonia.AvaloniaLocator")
                    ?? typeof(Visual).Assembly.GetType("Avalonia.AvaloniaLocator");
                if (factory != null && locator != null &&
                    locator.GetProperty("Current")?.GetValue(null) is { } current &&
                    current.GetType().GetMethod("GetService", [typeof(Type)]) is { } get &&
                    get.Invoke(current, [factory]) is { } surface &&
                    factory.GetProperty("RequiresNoRedirectionBitmap")?.GetValue(surface) is true &&
                    get.Invoke(current, [typeof(IPlatformGraphics)])?.GetType().Name == "D3D11AngleWin32PlatformGraphics")
                {
                    var bind = locator.GetMethod("BindToSelf")!.MakeGenericMethod(factory);
                    using var scope = (IDisposable)locator.GetMethod("EnterScope")!.Invoke(null, null)!;
                    bind.Invoke(locator.GetProperty("CurrentMutable")!.GetValue(null), [null]);
                    return PlatformManager.CreateWindow();
                }
            }
            catch (Exception ex)
            {
                BackgroundDiagnostics.Write("clock-surface", "using host default", ex);
            }
        }
        return PlatformManager.CreateWindow();
    }

    public FullScreenClockWindow() : base(CreateClockWindow())
    {
        InitializeComponent();
        Opened += (_, _) => BackgroundDiagnostics.Write("clock-surface", $"transparency={ActualTransparencyLevel}");
        // 鼠标每移动一次只重置同一支定时器，避免每秒创建数十个延迟任务和 CTS。
        _hideCursorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _hideCursorTimer.Tick += OnHideCursor;
        // Alt+F4 与任务栏关闭也走淡出。宿主退出、系统关机以及程序清理直接放行。
        Closing += (_, e) =>
        {
            if (e.IsProgrammatic || e.CloseReason != WindowCloseReason.WindowClosing ||
                !_sceneVisible || Plugin.Settings?.InterfaceAnimations != true || ClockScene.Opacity <= 0) return;
            e.Cancel = true;
            FadeOut(Close);
        };
        Win32Properties.AddWndProcHookCallback(this, OnClockWindowMessage);
        KeyDown += OnKeyDown;
        PointerMoved += OnPointerMoved;

        // 窗口收起时没有限位在起作用了，把滑块范围放回整段（不然上次地震留下的下限会一直卡着设置页）
        PropertyChanged += (_, e) =>
        {
            if (e.Property != Visual.IsVisibleProperty && e.Property != WindowStateProperty) return;
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                // 所有入口共用同一个可见性边沿。恢复全屏会依次经过 Normal 和 FullScreen。
                if (!_sceneVisible)
                {
                    _sceneVisible = true;
                    ClockScene.Opacity = 0;
                    FadeScene(entering: true);
                }
                Surface.ResumeVisualWork();
                SyncCiMainWindow();
                return;
            }

            _sceneVisible = false;
            if (_finishExit != null) CompleteExit();
            else ResetSceneMotion();
            RestoreCiMainWindow();
            _hideCursorTimer.Stop();
            Surface.SuspendVisualWork();
            (DataContext as FullScreenClockViewModel)?.ResetPositionLimits();
        };
        Closed += (_, _) =>
        {
            Win32Properties.RemoveWndProcHookCallback(this, OnClockWindowMessage);
            _sceneVisible = false;
            ResetSceneMotion();
            RestoreCiMainWindow();
            Plugin.Settings?.SetRuntimeGlassAppearance(null);
            _hideCursorTimer.Stop();
            _hideCursorTimer.Tick -= OnHideCursor;
            Surface.SuspendVisualWork();
            (DataContext as FullScreenClockViewModel)?.ResetPositionLimits();
        };
    }

    internal void RefreshOverlays(DateTime now)
    {
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        // 复用走秒刷新，覆盖跨屏、DPI 和宿主只改偏移而不触发尺寸变化的情况。
        if (_ciContent != null) Surface.ReserveCiSpace(_ciContent);
        Surface.RefreshTimetable(now);
        Surface.UpdateStatistics();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Surface.DismissAboutPopup())
        {
            e.Handled = true;
            return;
        }

        // 快速设置开着时，Esc 先关面板，不退大屏
        if (e.Key == Key.Escape && (Surface.CloseQuickSettings() || Surface.CloseStatistics() || Surface.CloseTimetable()))
        {
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Escape or Key.F11)
        {
            (DataContext as FullScreenClockViewModel)?.ExitFullScreen();
            e.Handled = true;
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        Cursor = Cursor.Default;
        _hideCursorTimer.Stop();
        // 快速设置开着、窗口隐藏或最小化时不安排隐藏鼠标的工作。
        if (Surface.IsQuickSettingsOpen || !IsVisible || WindowState == WindowState.Minimized) return;
        _hideCursorTimer.Start();
    }

    private void OnHideCursor(object? sender, EventArgs e)
    {
        _hideCursorTimer.Stop();
        if (IsVisible && WindowState != WindowState.Minimized && !Surface.IsQuickSettingsOpen)
            Cursor = null;
    }
}
