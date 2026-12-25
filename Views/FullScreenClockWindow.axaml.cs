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

    internal Models.GlassMode EffectiveGlassMode => Surface.EffectiveGlassMode;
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
        KeyDown += OnKeyDown;
        PointerMoved += OnPointerMoved;

        // 窗口收起时没有限位在起作用了，把滑块范围放回整段（不然上次地震留下的下限会一直卡着设置页）
        PropertyChanged += (_, e) =>
        {
            if (e.Property != Visual.IsVisibleProperty && e.Property != WindowStateProperty) return;
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                Surface.ResumeVisualWork();
                SyncCiMainWindow();
                return;
            }

            RestoreCiMainWindow();
            _hideCursorTimer.Stop();
            Surface.SuspendVisualWork();
            (DataContext as FullScreenClockViewModel)?.ResetPositionLimits();
        };
        Closed += (_, _) =>
        {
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
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Surface.DismissAboutPopup())
        {
            e.Handled = true;
            return;
        }

        // 快速设置开着时，Esc 先关面板，不退大屏
        if (e.Key == Key.Escape && (Surface.CloseQuickSettings() || Surface.CloseTimetable()))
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
