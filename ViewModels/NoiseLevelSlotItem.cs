using System.ComponentModel;
using Avalonia.Media;

namespace EveningSelfStudyClock.ViewModels;

/// <summary>
/// 音量条档位文字的数据项（安静/良好/一般/吵闹/嘈杂）。
/// 通过字号和色彩区分当前档，所有档位的文字都保持不透明。
/// </summary>
public class NoiseLevelSlotItem : INotifyPropertyChanged
{
    private bool _isCurrent;
    private IBrush _brush;
    private IBrush _currentBrush;

    public NoiseLevelSlotItem(string text, IBrush brush, IBrush currentBrush)
    {
        Text = text;
        _brush = brush;
        _currentBrush = currentBrush;
    }

    /// <summary>档位名（安静/良好/一般/吵闹/嘈杂）。</summary>
    public string Text { get; }

    /// <summary>当前档位使用强调色，其他档位使用同色系的柔和色。</summary>
    public IBrush TextBrush => IsCurrent ? _currentBrush : _brush;

    public void SetStyle(IBrush brush, IBrush currentBrush)
    {
        if (_brush == brush && _currentBrush == currentBrush) return;
        _brush = brush;
        _currentBrush = currentBrush;
        OnPropertyChanged(nameof(TextBrush));
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value) return;
            _isCurrent = value;
            OnPropertyChanged(nameof(IsCurrent));
            OnPropertyChanged(nameof(TextBrush));
            OnPropertyChanged(nameof(TextFontSize));
            OnPropertyChanged(nameof(TextWeight));
        }
    }

    /// <summary>当前档位放大、其余缩小。</summary>
    public FontWeight TextWeight => IsCurrent ? FontWeight.Bold : FontWeight.Medium;
    public double TextFontSize => IsCurrent ? 20 : 16;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
