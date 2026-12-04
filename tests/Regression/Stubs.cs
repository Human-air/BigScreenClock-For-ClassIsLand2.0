using System.Collections.Concurrent;
namespace Avalonia { public readonly record struct PixelSize(int Width, int Height); }
namespace Avalonia.Media {
 // 只实现翻牌覆盖色用到的那几个成员：足够跑纯颜色合成，不引入真的 Avalonia 依赖。
 public readonly struct Color {
  public byte A { get; }
  public byte R { get; }
  public byte G { get; }
  public byte B { get; }
  private Color(byte a, byte r, byte g, byte b) { A = a; R = r; G = g; B = b; }
  public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
 }
 public static class Colors {
  public static Color Black => Color.FromArgb(255, 0, 0, 0);
  public static Color White => Color.FromArgb(255, 255, 255, 255);
 }
}
namespace Avalonia.Threading {
 public class Dispatcher {
 public static Dispatcher UIThread { get; } = new();
 public ConcurrentQueue<Action> Queue { get; } = new();
 public void Post(Action action) => Queue.Enqueue(action);
 public void Drain() { while (Queue.TryDequeue(out var action)) action(); }
 }
}
namespace EveningSelfStudyClock { public static class Plugin { public static string ConfigFolder => ""; } }
namespace EveningSelfStudyClock.Models {
 public class BackdropImageSet : IDisposable {
 public int Disposed; public string Path = "image";
 public bool Matches(string path, Avalonia.PixelSize size, int stretch, double radius, bool blur) => Path == path;
 public void Dispose() => Disposed++;
 }

}
namespace NAudio.Wave {
 public class WaveFormat(int sampleRate, int bits, int channels) { public int SampleRate => sampleRate; public int BitsPerSample => bits; public int Channels => channels; }
 public class WaveInEventArgs : EventArgs { public int BytesRecorded; public byte[] Buffer = []; }
 public class StoppedEventArgs : EventArgs { public Exception? Exception; }
 public class WaveInEvent : IDisposable {
 public static int Created, Disposed; public static bool ThrowOnStop;
 public static int DeviceCount => 1;
 public int DeviceNumber, BufferMilliseconds; public WaveFormat WaveFormat = new(44100,16,1);
 public event EventHandler<WaveInEventArgs>? DataAvailable;
 public event EventHandler<StoppedEventArgs>? RecordingStopped;
 public WaveInEvent() => Created++;
 public void StartRecording() {}
 public void StopRecording() { if(ThrowOnStop) throw new Exception("device disconnected"); }
 public void Dispose() => Disposed++;
 public void RaiseData() => DataAvailable?.Invoke(this, new() { Buffer = new byte[2], BytesRecorded = 2 });
 public void RaiseStopped() => RecordingStopped?.Invoke(this,new());
 }
}
