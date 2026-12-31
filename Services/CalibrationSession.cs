using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.NoiseDetection;
using NAudio.CoreAudioApi;

namespace EveningSelfStudyClock.Services;

// UI 线程管理已标记的数值。沿用 .14 的文件名和格式，按输入设备和场景分开。
internal sealed class CalibrationSession(PluginSettings settings, DecibelMeterService meter)
{
    private string? _file;
    private bool _loaded;
    private readonly List<RoomSample> _samples = [];
    public IReadOnlyList<RoomSample> Samples => _samples;
    public bool Enabled => meter.CalibrationEnabled;
    public string? Error { get; private set; }
    public event Action? Changed;
    public string Input => meter.FallbackInput.Length > 0 ? "备用麦克风 · " + meter.FallbackInput : "系统默认麦克风";

    public void SetEnabled(bool value)
    {
        if (value == Enabled) return;
        meter.SetCalibration(value);
        if (value) Load();
        else Error = null;
        Changed?.Invoke();
    }

    public void SourceChanged()
    {
        if (Enabled) meter.SetCalibration(true);
        _loaded = false;
        Error = null;
        _file = null;
        _samples.Clear();
        if (Enabled) Load();
        Changed?.Invoke();
    }

    public void Load()
    {
        if (_loaded) return;
        _file = DraftFile(meter, settings.Scenes.Key);
        Error = null;
        try
        {
            if (_file == null)
            {
                Error = "无法识别输入设备，请检查麦克风后重试。";
                return;
            }
            if (File.Exists(_file))
                _samples.AddRange((JsonSerializer.Deserialize<RoomSample[]>(File.ReadAllText(_file)) ?? [])
                    .Where(x => x is { Valid: true }));
            _loaded = true;
        }
        catch (Exception ex)
        {
            Error = "读取本机样本失败，已保留原文件。";
            BackgroundDiagnostics.Write("calibration-load", "action=read", ex);
        }
    }

    public string? Mark(int band)
    {
        if (!Enabled) return "标记未开启";
        var sample = meter.ReadRecent(band);
        if (sample == null) return meter.IsMonitoring ? "请等满 10 秒再标记" : "麦克风无输入";
        Load();
        if (!_loaded) return Error;
        return Save([.._samples, sample]) ? null : Error;
    }

    public void Edit(int index, int? band)
    {
        if (index < 0 || index >= _samples.Count || band is < 0 or > 3) return;
        var next = new List<RoomSample>(_samples);
        if (band == null) next.RemoveAt(index);
        else next[index] = next[index] with { Band = band.Value };
        Save(next);
    }

    public void Clear() => Save([]);

    private bool Save(List<RoomSample> next)
    {
        if (!_loaded || _file == null) return false;
        try
        {
            if (next.Count == 0) File.Delete(_file);
            else
            {
                File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(next));
                File.Move(_file + ".tmp", _file, true);
            }
            _samples.Clear();
            _samples.AddRange(next);
            Error = null;
        }
        catch (Exception ex)
        {
            BackgroundDiagnostics.Write("calibration-save", "action=write", ex);
            Error = "样本未保存，请检查存储空间。";
        }
        Changed?.Invoke();
        return Error == null;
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
}
