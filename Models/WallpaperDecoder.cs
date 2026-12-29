using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Imaging;

namespace EveningSelfStudyClock.Models;

/// <summary>大幅 PNG、BMP 按显示尺寸分带读取，避免同时保留原图像素和整张缩放结果。</summary>
internal static class WallpaperDecoder
{
    internal static Bitmap Decode(string path, PixelSize native, PixelSize target, CancellationToken token,
        out string decoder)
    {
        token.ThrowIfCancellationRequested();
        decoder = "avalonia";
        var ext = System.IO.Path.GetExtension(path);
        // JPEG 原有解码器已能在解码时缩小。只为需要大幅缩小的无损背景走 WIC。
        if (OperatingSystem.IsWindowsVersionAtLeast(6, 1) && (long)native.Width * native.Height > 3840L * 2160 &&
            target.Width < native.Width && target.Height < native.Height &&
            (ext.Equals(".png", StringComparison.OrdinalIgnoreCase) || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var bitmap = ReadScaled(path, target, token);
                decoder = "wic";
                return bitmap;
            }
            catch (Exception ex) when (ex is COMException or NotSupportedException or TypeLoadException or InvalidCastException)
            {
                // 精简系统缺少编解码器时，回到 Avalonia 的兼容路径。
                decoder = "fallback";
            }
        }

        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        return Bitmap.DecodeToWidth(stream, target.Width, BitmapInterpolationMode.HighQuality);
    }

    [SupportedOSPlatform("windows6.1")]
    private static unsafe Bitmap ReadScaled(string path, PixelSize target, CancellationToken token)
    {
        IWICImagingFactory? factory = null;
        IWICBitmapDecoder? decoder = null;
        IWICBitmapFrameDecode? frame = null;
        IWICBitmapScaler? scaler = null;
        IWICFormatConverter? converter = null;
        WriteableBitmap? result = null;
        try
        {
            factory = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(PInvoke.CLSID_WICImagingFactory, true)!)!;
            fixed (char* name = path)
                decoder = factory.CreateDecoderFromFilename(new PCWSTR(name), null,
                    GENERIC_ACCESS_RIGHTS.GENERIC_READ, WICDecodeOptions.WICDecodeMetadataCacheOnDemand);
            decoder.GetFrame(0, out frame);
            factory.CreateBitmapScaler(out scaler);
            scaler.Initialize(frame, (uint)target.Width, (uint)target.Height, WICBitmapInterpolationMode.WICBitmapInterpolationModeFant);
            factory.CreateFormatConverter(out converter);
            var format = PInvoke.GUID_WICPixelFormat32bppPBGRA;
            converter.Initialize(scaler, &format, WICBitmapDitherType.WICBitmapDitherTypeNone, null, 0,
                WICBitmapPaletteType.WICBitmapPaletteTypeCustom);
            token.ThrowIfCancellationRequested();
            result = new WriteableBitmap(target, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var output = result.Lock();
            int stride = checked(target.Width * 4);
            int rows = Math.Clamp(512 * 1024 / stride, 1, target.Height);
            var band = new byte[checked(stride * rows)];
            for (var y = 0; y < target.Height; y += rows)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(rows, target.Height - y);
                var region = new WICRect { X = 0, Y = y, Width = target.Width, Height = count };
                converter.CopyPixels(&region, (uint)stride, (uint)(count * stride), band);
                for (var i = 0; i < count; i++)
                    Marshal.Copy(band, i * stride, output.Address + checked((y + i) * output.RowBytes), stride);
            }
            return result;
        }
        catch
        {
            result?.Dispose();
            throw;
        }
        finally
        {
            if (converter != null) Marshal.ReleaseComObject(converter);
            if (scaler != null) Marshal.ReleaseComObject(scaler);
            if (frame != null) Marshal.ReleaseComObject(frame);
            if (decoder != null) Marshal.ReleaseComObject(decoder);
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
    }
}
