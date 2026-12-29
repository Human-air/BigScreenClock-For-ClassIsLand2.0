using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace EveningSelfStudyClock.Models;

// 只共享与玻璃参数无关的清晰底图。弱引用用于查找，最后一个使用者离开就释放位图。
// 构建由 BackdropImageSet 串行调度，界面线程可以同时关闭窗口；锁内不解码、不缩放。
internal sealed class WallpaperSource
{
    private static readonly object Gate = new();
    private static WeakReference<WallpaperSource>? _screen, _preview;
    private readonly record struct FileKey(string Path, long Length, long Modified);
    private readonly FileKey _key;
    private readonly PixelSize _target;
    private int _users = 1;

    internal Bitmap Image { get; }

    private WallpaperSource(FileKey key, PixelSize target, Bitmap image)
    {
        _key = key;
        _target = target;
        Image = image;
    }

    private static WallpaperSource? Find(WeakReference<WallpaperSource>? slot, FileKey key)
        => slot != null && slot.TryGetTarget(out var source) && source._users > 0 && source._key == key
            ? source : null;

    internal static WallpaperSource Acquire(string path, PixelSize native, PixelSize target,
        bool preview, CancellationToken token, out string decoder)
    {
        var file = new FileInfo(path);
        var key = new FileKey(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks);
        WallpaperSource? larger = null;
        lock (Gate)
        {
            var screen = Find(_screen, key);
            var existing = preview ? Find(_preview, key) : screen;
            if (existing?._target == target)
            {
                existing._users++;
                decoder = "reuse";
                return existing;
            }
            // 只短暂借用大图，预览缩小后不再持有大屏位图。
            if (preview && screen != null && screen.Image.PixelSize.Width >= target.Width &&
                screen.Image.PixelSize.Height >= target.Height)
            {
                larger = screen;
                larger._users++;
            }
        }

        Bitmap bitmap;
        if (larger != null)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                bitmap = larger.Scale(target);
                decoder = "preview";
            }
            finally { larger.Release(); }
        }
        else bitmap = WallpaperDecoder.Decode(path, native, target, token, out decoder);

        var result = new WallpaperSource(key, target, bitmap);
        lock (Gate)
        {
            if (preview) _preview = new(result);
            else _screen = new(result);
        }
        return result;
    }

    // WIC 输出的是预乘 BGRA 的 WriteableBitmap。Avalonia 11 的 Skia 后端
    // 不支持对这种位图调用 CreateScaledBitmap。直接借用已锁定的像素，避免复制整张 4K 图。
    internal Bitmap Scale(PixelSize target)
    {
        if (Image is not WriteableBitmap writable)
            return Image.CreateScaledBitmap(target, BitmapInterpolationMode.HighQuality);

        var scaled = new WriteableBitmap(target, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using var input = writable.Lock();
            using var output = scaled.Lock();
            using var source = BorrowPixels(input);
            using var destination = BorrowPixels(output);
            if (!source.ScalePixels(destination, SKFilterQuality.High))
                throw new InvalidOperationException("壁纸像素缩放失败");
            return scaled;
        }
        catch
        {
            scaled.Dispose();
            throw;
        }

        static SKPixmap BorrowPixels(ILockedFramebuffer frame)
            => new(new SKImageInfo(frame.Size.Width, frame.Size.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                frame.Address, frame.RowBytes);
    }

    internal void Release()
    {
        lock (Gate)
            if (--_users != 0) return;
        Image.Dispose();
    }
}
