using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using EveningSelfStudyClock.NoiseDetection;
using EveningSelfStudyClock.ViewModels;

namespace EveningSelfStudyClock.Views;

// 两个入口共用分档图。每行的宽度固定，更新时不重新创建控件。
public sealed class LessonBreakdown : StackPanel
{
    private readonly List<(Border Fill, TextBlock Share, TextBlock Duration)> _rows = new();

    public LessonBreakdown()
    {
        Spacing = 6;
        ActualThemeVariantChanged += (_, _) => RefreshColors();
        DataContextChanged += (_, _) => RefreshColors();
        for (var i = 0; i < NoiseLevelDisplay.SlotNames.Length; i++)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("40,108,56,92") };
            var brush = new SolidColorBrush();
            var bar = new Border { Background = brush, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
            var track = new Grid
            {
                Height = 6, VerticalAlignment = VerticalAlignment.Center,
                Children = { new Border { Background = brush, Opacity = .16, CornerRadius = new CornerRadius(3) }, bar }
            };
            var share = new TextBlock { FontSize = 13, TextAlignment = TextAlignment.Right };
            var duration = new TextBlock { FontSize = 13, TextAlignment = TextAlignment.Right, Opacity = .8 };
            Grid.SetColumn(track, 1);
            Grid.SetColumn(share, 2);
            Grid.SetColumn(duration, 3);
            grid.Children.Add(new TextBlock { Text = NoiseLevelDisplay.SlotNames[i], FontSize = 13 });
            grid.Children.Add(track);
            grid.Children.Add(share);
            grid.Children.Add(duration);
            _rows.Add((bar, share, duration));
            Children.Add(grid);
        }
        RefreshColors();
    }

    // 大屏统计跟随时钟，设置页统计跟随 CI。每行的轨道和填充共用一支画刷。
    internal void RefreshColors()
    {
        var light = DataContext is FullScreenClockViewModel vm ? vm.Chrome.IsLight : ActualThemeVariant == ThemeVariant.Light;
        for (var i = 0; i < _rows.Count; i++)
            if (_rows[i].Fill.Background is SolidColorBrush brush)
                brush.Color = Color.FromUInt32(LevelSlotCalculator.ReachedColorOf(i, light));
    }

    internal void Update(LessonVolume lesson)
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            var seconds = lesson.SecondsAt(i);
            var ratio = lesson.Seconds > 0 ? seconds / lesson.Seconds : 0;
            var (fill, share, duration) = _rows[i];
            fill.Width = 108 * ratio;
            share.Text = ratio.ToString("P0");
            duration.Text = LessonVolume.Duration(seconds);
        }
    }
}
