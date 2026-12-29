using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Core;
using EveningSelfStudyClock.Helpers;

namespace EveningSelfStudyClock.Views;

public partial class FullScreenClockWindow
{
    private Window? _ciWindow;
    private Control? _ciContent;
    private Action<object>? _releaseTopmost;

    internal void SyncCiMainWindow()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        if (AppBase.Current?.MainWindow is not { } main || ReferenceEquals(main, this)) return;
        try
        {
            SetCiMainWindow(main, Plugin.Settings?.ShowCiMainWindow == true);
        }
        catch (Exception ex)
        {
            BackgroundDiagnostics.Write("ci-window", "sync failed", ex);
            RestoreCiMainWindow();
        }
    }

    private void SetCiMainWindow(Window main, bool show)
    {
        if (_ciWindow == main && show && _ciContent != null)
        {
            Surface.ReserveCiSpace(_ciContent);
            return;
        }
        if (_ciWindow != null && _ciWindow != main) RestoreCiMainWindow();
        _ciWindow = main;
        DetachCiContent();
        if (!show)
        {
            if (main.IsVisible) main.Hide();
            Surface.ReserveCiSpace(null);
            return;
        }

        if (!main.IsVisible) main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;

        // CI 2.1 的主窗公开了成对的临时置顶接口，插件 SDK 的 Window 类型未声明它们。
        // 只持有自己的锁，不改 CI 的窗口层级、全屏隐藏规则或其他通知的锁。
        var type = main.GetType();
        var acquire = type.GetMethod("AcquireTopmostLock", [typeof(object)])?.CreateDelegate<Action<object>>(main);
        var release = type.GetMethod("ReleaseTopmostLock", [typeof(object)])?.CreateDelegate<Action<object>>(main);
        if (acquire != null && release != null)
        {
            _releaseTopmost = release;
            acquire(this);
        }

        // 新定位模式下主窗口几乎与屏幕等高，实际组件区在缩放容器内。
        _ciContent = main.FindControl<Control>("GridRoot") ?? main.FindControl<Control>("RootLayoutTransformControl");
        if (_ciContent != null) _ciContent.SizeChanged += CiSizeChanged;
        Surface.ReserveCiSpace(_ciContent);
    }

    private void CiSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // 等宿主排完本轮布局再取屏幕坐标。
        Dispatcher.UIThread.Post(() => Surface.ReserveCiSpace(_ciContent), DispatcherPriority.Loaded);
    }

    private void DetachCiContent()
    {
        if (_ciContent != null) _ciContent.SizeChanged -= CiSizeChanged;
        _ciContent = null;
        var release = _releaseTopmost;
        _releaseTopmost = null;
        try { release?.Invoke(this); }
        catch (Exception ex) { BackgroundDiagnostics.Write("ci-window", "release failed", ex); }
    }

    private void RestoreCiMainWindow()
    {
        if (_ciWindow is not { } main) return;
        _ciWindow = null;
        DetachCiContent();
        Surface.ReserveCiSpace(null);
        try { if (!main.IsVisible) main.Show(); }
        catch (InvalidOperationException) { /* 宿主已经退出 */ }
    }
}

public partial class ClockSurface
{
    internal void ReserveCiSpace(Control? content)
    {
        double inset = 0;
        if (content is { IsEffectivelyVisible: true, Bounds.Height: > 0, Bounds.Width: > 0 } &&
            TopLevel.GetTopLevel(content) is Window { IsVisible: true, WindowState: not WindowState.Minimized } host &&
            TopLevel.GetTopLevel(Shell) is Window clock && Shell.Bounds.Height > 0 &&
            content.TranslatePoint(default, host) is { } top &&
            content.TranslatePoint(new Point(content.Bounds.Width, content.Bounds.Height), host) is { } bottom &&
            Shell.TranslatePoint(default, clock) is { } origin)
        {
            // 两扇无边框窗口的 Position 是物理像素。组件已含 CI 缩放，只换算两个窗口各自的 DPI。
            var offset = host.Position - clock.Position;
            var scale = host.RenderScaling / clock.RenderScaling;
            var x = offset.X / clock.RenderScaling - origin.X;
            var y = offset.Y / clock.RenderScaling - origin.Y;
            var edge = y + bottom.Y * scale;
            if (x + bottom.X * scale > 0 && x + top.X * scale < Shell.Bounds.Width &&
                edge > 0 && y + top.Y * scale < Shell.Bounds.Height / 2)
            {
                var fixedHeight = HeaderGrid.Bounds.Height + FooterGrid.Bounds.Height + FooterGrid.Margin.Top
                    + (VolumePanel.IsVisible ? VolumePanel.Bounds.Height : 0) + ClockVolumeGap;
                inset = Math.Min(Math.Ceiling(edge), Math.Max(0, MainContent.Bounds.Height - fixedHeight));
            }
        }
        if (Math.Abs(HeaderGrid.Margin.Top - inset) < .5) return;
        // 只做一次目标布局，让液态玻璃在过渡期间准备好终点的底图。
        var animate = IsLoaded && !IsPreview && !_regionFade.Running &&
            Plugin.Settings is { InterfaceAnimations: true, AdjustingLayout: false } &&
            TopLevel.GetTopLevel(this) is Window { IsVisible: true, WindowState: not WindowState.Minimized };
        var previous = new Dictionary<GlassTarget, double>();
        if (animate)
        {
            foreach (var target in Backdrop.GlassTargets)
            {
                var v = target.Visual;
                if (v == ButtonBar || v == CounterStrip || v == CourseInfoBox && CourseInfoBox.Parent != BodyArea) continue;
                if (v.IsEffectivelyVisible && v.TranslatePoint(default, this) is { } p)
                    previous[target] = p.Y;
            }
        }
        // 快捷设置也靠顶栏定位。记住反向切换那一帧的实际位置，避免面板抢先落到终点。
        var startTop = HeaderGrid.Margin.Top + _ciHeaderOffset;
        StopCiMotion();
        if (previous.Count > 0)
        {
            StopCourseMotion();
            StopComponentMotion();
            _movingCi = true;
            _ciHeaderOffset = startTop - inset;
            Backdrop.PrepareTransitionGlass(true);
        }
        HeaderGrid.Margin = new Thickness(0, inset, 0, 0);
        Dispatcher.UIThread.Post(UpdateQuickSettingsBounds, DispatcherPriority.Loaded);
        if (!_movingCi) return;
        UpdateLayout();
        foreach (var (target, oldY) in previous)
        {
            var v = target.Visual;
            if (v.TranslatePoint(default, this) is not { } p || Math.Abs(oldY - p.Y) < .5) continue;
            var shift = new TranslateTransform();
            v.RenderTransform = shift;
            _ciShifts.Add((target, shift, oldY - p.Y));
        }
        _ciMove.Start(Shell, 360, t =>
        {
            _ciHeaderOffset = (startTop - inset) * (1 - t);
            UpdateQuickSettingsBounds();
            foreach (var (target, shift, dy) in _ciShifts)
            {
                shift.Y = dy * (1 - t);
                target.MoveDelta = new Vector(0, shift.Y);
                target.Visual.Opacity = 1 - t * (1 - t);
                Backdrop.RedrawGlass(target);
            }
        }, StopCiMotion);
    }

    private readonly VisualTween _ciMove = new();
    private readonly List<(GlassTarget Target, TranslateTransform Shift, double Dy)> _ciShifts = new();
    private bool _movingCi;
    private double _ciHeaderOffset;

    private void StopCiMotion()
    {
        if (!_movingCi) return;
        _movingCi = false;
        _ciHeaderOffset = 0;
        UpdateQuickSettingsBounds();
        _ciMove.Stop();
        foreach (var (target, _, _) in _ciShifts)
        {
            target.MoveDelta = default;
            target.Visual.RenderTransform = null;
            target.Visual.Opacity = 1;
            Backdrop.RedrawGlass(target);
        }
        _ciShifts.Clear();
        Backdrop.PrepareTransitionGlass(false);
    }
}
