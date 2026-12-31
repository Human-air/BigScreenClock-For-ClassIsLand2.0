using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.NoiseDetection;
using EveningSelfStudyClock.Services;
using EveningSelfStudyClock.ViewModels;
using NAudio.CoreAudioApi;

namespace EveningSelfStudyClock.Views;

// 复用时钟画面和已有麦克风，不启动第二次上课、推送和统计。
internal sealed class CalibrationPanel : Border
{
    private readonly StackPanel _body = new() { Spacing = 12 };
    private readonly TextBlock _live = Label("");
    private readonly ProgressBar _bar = new() { Height = 7, Maximum = 100 };
    private readonly TextBlock _time = Label("", 22);
    private readonly StackPanel _actions = new() { Spacing = 10 };
    private readonly List<RoomSample> _samples = [];
    private readonly RoomCalibration _before;
    private readonly string? _file;
    private readonly VisualTween _fade = new();
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromSeconds(1) };
    private Window? _window;
    private SampleWindow? _capture;
    private bool _skipFirst, _finished, _leaving, _confirming;
    private RoomCalibration? _accepted;
    private string _status = "已结束校准，原阈值已保留。";
    public event Action<RoomCalibration?, string>? Finished;

    internal CalibrationPanel(PluginSettings settings, DecibelMeterService meter, string scene)
    {
        _before = RoomCalibration.Read(settings);
        _file = DraftFile(meter, settings.Scenes.Key);
        Background = Brush.Parse("#33000000");
        var card = new Border
        {
            CornerRadius = new CornerRadius(22), HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 680, Margin = new Thickness(20),
            Background = Brush.Parse("#F51C2129"), Padding = new Thickness(28, 22),
            Child = new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }
        };
        Child = card;
        var title = Label("环境校准  ·  " + scene, 22);
        title.FontWeight = FontWeight.SemiBold;
        _body.Children.Add(title);
        _body.Children.Add(_live);
        _body.Children.Add(_bar);
        _body.Children.Add(_actions);
        _body.Children.Add(Label("校准期间暂停课堂计数和统计。仅在本机保存样本数值，不保存录音。", 13));
        try
        {
            if (_file != null && File.Exists(_file))
                _samples.AddRange((JsonSerializer.Deserialize<RoomSample[]>(File.ReadAllText(_file)) ?? [])
                    .Where(x => x is { Valid: true }));
            Home(_samples.Count > 0 ? "已恢复此场景和麦克风的上次样本。" : "");
        }
        catch (Exception ex)
        {
            BackgroundDiagnostics.Write("calibration-load", "action=read", ex);
            Home("上次的样本无法读取，请重新采集。");
        }
    }

    private static string? DraftFile(DecibelMeterService meter, string sceneKey)
    {
        if (Plugin.ConfigFolder == null) return null;
        try
        {
            var input = meter.InputIndex + "|" + meter.FallbackInput;
            if (meter.InputIndex < 0)
            {
                using var devices = new MMDeviceEnumerator();
                using var device = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                input = device.ID;
            }
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input + "|" + sceneKey)));
            return Path.Combine(Plugin.ConfigFolder, $"calibration-{key}.json");
        }
        catch (Exception ex)
        {
            BackgroundDiagnostics.Write("calibration-device", "action=identify", ex);
            return null;
        }
    }

    private bool SaveSamples()
    {
        if (_file == null) return _samples.Count == 0;
        try
        {
            if (_samples.Count == 0) File.Delete(_file);
            else
            {
                File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_samples));
                File.Move(_file + ".tmp", _file, true);
            }
            return true;
        }
        catch (Exception ex)
        {
            BackgroundDiagnostics.Write("calibration-save", "action=write", ex);
            return false;
        }
    }

    internal void Open(Window owner, FullScreenClockViewModel vm)
    {
        if (!vm.IsWindowVisible) vm.RefreshForPreview();
        var clock = new ClockSurface { IsCalibration = true, IsPreview = true, IsHitTestVisible = false, DataContext = vm };
        var window = _window = new Window
        {
            Title = "大屏时钟 · 环境校准", CanResize = false, ShowInTaskbar = false,
            WindowState = WindowState.FullScreen, SystemDecorations = SystemDecorations.None,
            TransparencyLevelHint = [WindowTransparencyLevel.None], Background = Brushes.Black,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Grid { Children = { clock, this } }
        };
        _ticker.Tick += (_, _) => vm.TickCalibration();
        window.Opened += (_, _) =>
        {
            _ticker.Start();
            _fade.Start(this, 360, x => Opacity = x);
        };
        window.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            e.Handled = true;
            Exit();
        };
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty && window.WindowState == WindowState.Minimized)
                Interrupt();
        };
        window.Closed += (_, _) => Complete();
        _ = window.ShowDialog(owner);
    }

    internal void ShowReading(double rms, int slot, double progress, IBrush color)
    {
        _live.Text = $"教室音量　{rms:F4}　{NoiseLevelDisplay.SlotNames[slot]}";
        _bar.Value = progress;
        _bar.Foreground = color;
    }

    private static TextBlock Label(string text, double size = 16) => new()
    {
        Text = text, Foreground = Brushes.WhiteSmoke, FontSize = size, TextWrapping = TextWrapping.Wrap
    };

    private static Button Choice(string text, Action action, bool primary = false)
    {
        var button = new Button
        {
            Content = text, Padding = new Thickness(16, 10), FontSize = 16, MinHeight = 44,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        if (primary)
        {
            button.Background = Brush.Parse("#71E1DC");
            button.Foreground = Brushes.Black;
            button.FontWeight = FontWeight.SemiBold;
        }
        button.Click += (_, e) => { e.Handled = true; action(); };
        return button;
    }

    private void Row(params Control[] items)
    {
        var row = new WrapPanel();
        foreach (var item in items)
        {
            item.Margin = new Thickness(0, 0, 8, 6);
            row.Children.Add(item);
        }
        _actions.Children.Add(row);
    }

    private void Home(string message = "")
    {
        _confirming = false;
        _capture = null;
        _actions.Children.Clear();
        if (message.Length > 0) _actions.Children.Add(Label(message));
        _actions.Children.Add(Label("点击开始，再次点击结束。每次采集 2 至 30 秒，结束后选择你认为合适的档位。"));
        _actions.Children.Add(Label(string.Join("　  ", Enumerable.Range(0, 4).Select(i =>
            $"{NoiseLevelDisplay.SlotNames[i]}  {_samples.Count(x => x.Band == i)} 次"))));
        Row(Choice("开始采集", Start, true), Choice("查看结果", Results), Choice("管理样本", Manage), Choice("退出校准", Exit));
    }

    private void Start()
    {
        _actions.Children.Clear();
        _time.Text = "正在采集　0.0 秒";
        _actions.Children.Add(_time);
        Row(Choice("结束采集", Stop, true), Choice("取消本次", () => Home()));
        _capture = new();
        _skipFirst = true;
    }

    internal void Sample(double rms, double seconds)
    {
        if (_capture == null || _leaving) return;
        if (_skipFirst) { _skipFirst = false; return; }
        _capture.Add(rms, seconds);
        _time.Text = $"正在采集　{_capture.Seconds:F1} / 30 秒";
        if (_capture.Complete) Stop();
    }

    private void Stop()
    {
        var sample = _capture?.Finish();
        _capture = null;
        if (sample == null) Home("采集不足 2 秒，未保存本次样本。");
        else Mark(sample, -1);
    }

    private void Mark(RoomSample sample, int index)
    {
        _actions.Children.Clear();
        _actions.Children.Add(Label($"这 {sample.Seconds:F1} 秒的教室音量属于哪一档？　平均 {sample.Mean:F4}", 18));
        Row(Enumerable.Range(0, 4).Select(i => Choice(NoiseLevelDisplay.SlotNames[i], () =>
        {
            var marked = sample with { Band = i };
            if (index < 0) _samples.Add(marked);
            else _samples[index] = marked;
            var saved = SaveSamples();
            Home(saved ? $"已标记为「{NoiseLevelDisplay.SlotNames[i]}」。" : "样本仅在本次校准中有效，无法写入本机。");
        })).ToArray());
        Row(Choice(index < 0 ? "放弃本次样本" : "取消修改", () => Home()));
    }

    private void Manage()
    {
        _actions.Children.Clear();
        Row(Choice("返回", () => Home()), Choice("清空样本", () =>
        {
            _actions.Children.Clear();
            _actions.Children.Add(Label("清空此场景和麦克风的全部样本？"));
            Row(Choice("清空", () => { _samples.Clear(); Home(SaveSamples() ? "已清空。" : "本机样本删除失败。"); }),
                Choice("取消", Manage));
        }));
        if (_samples.Count == 0) _actions.Children.Add(Label("暂无样本。"));
        for (var i = _samples.Count - 1; i >= 0; i--)
        {
            int index = i;
            var sample = _samples[i];
            Row(Label($"{i+1}　{NoiseLevelDisplay.SlotNames[sample.Band]}　{sample.Mean:F4}　{sample.Seconds:F1} 秒"),
                Choice("重新标记", () => Mark(sample, index)), Choice("删除", () =>
                {
                    _samples.RemoveAt(index);
                    if (SaveSamples()) Manage();
                    else Home("本机样本更新失败。");
                }));
        }
    }

    private void Results()
    {
        var proposal = RoomCalibration.Estimate(_samples, out string reason);
        _actions.Children.Clear();
        _actions.Children.Add(Label("档位　　 样本均值　　 当前阈值 → 建议阈值"));
        for (int i = 0; i < 4; i++)
        {
            var avg = _samples.Where(x => x.Band == i).Select(x => (double?)x.Mean).Average();
            _actions.Children.Add(Label($"{NoiseLevelDisplay.SlotNames[i]}　　 {avg?.ToString("F4") ?? "—"}　　　 {_before.Values[i]:F4}　→　{proposal?.Values[i].ToString("F4") ?? "—"}"));
        }
        _actions.Children.Add(Label("安静为参考值，其他三档取相邻两档平均值的中点。「嘈杂」由吵闹阈值自动推算。", 14));
        if (proposal != null)
            _actions.Children.Add(Choice("应用建议阈值", () =>
                Leave(proposal, "已应用校准结果。可撤销本次调整，使用场景时请记得保存。"), true));
        else _actions.Children.Add(Label(reason));
        Row(Choice("继续采集", () => Home()), Choice("管理样本", Manage), Choice("退出校准", Exit));
    }

    private void Exit()
    {
        if (_leaving) return;
        if (_confirming) { Home(); return; }
        if (_samples.Count == 0 && _capture == null) { Leave(null, _status); return; }
        _capture = null;
        _confirming = true;
        _actions.Children.Clear();
        _actions.Children.Add(Label("退出校准？仅保留已标记的样本，未应用的阈值不会生效。"));
        Row(Choice("保留并退出", () =>
            {
                if (SaveSamples()) Leave(null, _status);
                else Home("保存失败。请检查存储空间或放弃样本。");
            }, true),
            Choice("放弃样本并退出", () => { _samples.Clear(); Leave(null, _status); }),
            Choice("继续校准", () => Home()));
    }

    private void Leave(RoomCalibration? proposal, string status)
    {
        if (_leaving) return;
        _leaving = true;
        IsHitTestVisible = false;
        _accepted = proposal;
        _status = status;
        _fade.Fade(this, 360, Opacity, 0, x => Opacity = x, () => _window?.Close());
    }

    internal void Interrupt()
    {
        if (_finished) return;
        _accepted = null;
        _status = "校准已中断，原阈值已保留。";
        try { _window?.Close(); }
        finally { Complete(); }
    }

    private void Complete()
    {
        if (_finished) return;
        _finished = true;
        _fade.Stop();
        _ticker.Stop();
        _window = null;
        _capture = null;
        if (!SaveSamples()) _status += " 本机样本未能更新。";
        Finished?.Invoke(_accepted, _status);
    }
}
