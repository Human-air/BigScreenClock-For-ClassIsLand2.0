using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace EveningSelfStudyClock.Views;

public sealed partial class BackdropLayer
{
    private bool _isPreview;
    private IDisposable? _sizeWait;
    private PixelSize _waitingSize, _settledSize;

    private void CancelSizeWait()
    {
        _sizeWait?.Dispose();
        _sizeWait = null;
        _waitingSize = default;
    }

    // Windows 在最小化和还原时会经过 Normal，随后才把实际的全屏尺寸交给 Avalonia。
    // 半屏只改内容区宽度，正常情况下高度与所在屏幕一致，可直接使用预烘结果。
    private bool WaitForViewport(PixelSize pixels)
    {
        if (_ownerWindow is FullScreenClockWindow window && !_isPreview)
        {
            if (window.WindowState != WindowState.FullScreen)
            {
                CancelSizeWait();
                _settledSize = default;
                return true;
            }

            if (window.Screens.ScreenFromWindow(window) is { } screen &&
                Math.Abs(pixels.Height - screen.Bounds.Height) <= 8)
            {
                CancelSizeWait();
                _settledSize = pixels;
                return false;
            }
        }
        else if (!_isPreview) return false;

        // 预览 Viewbox 首次布局或非标准显示器尺寸：只等待一次稳定尺寸，
        // 避免连续重排反复解码。即使系统上报的屏幕高度不准也能正常显示。
        if (SamePixelBudget(_settledSize, pixels))
        {
            CancelSizeWait();
            return false;
        }
        if (_sizeWait != null && SamePixelBudget(_waitingSize, pixels)) return true;
        CancelSizeWait();
        _waitingSize = pixels;
        _sizeWait = DispatcherTimer.RunOnce(() =>
        {
            _sizeWait = null;
            if (!CanWork) return;
            _settledSize = pixels;
            SyncPixelBudget(Bounds.Size);
            TryStartRebuild(Bounds.Size);
            TryStartBake();
        }, TimeSpan.FromMilliseconds(_isPreview ? 100 : 240));
        return true;
    }
}
