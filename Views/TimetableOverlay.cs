using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ClassIsland.Core;
using ClassIsland.Core.Icons;
using EveningSelfStudyClock.Helpers;
using EveningSelfStudyClock.Models;
using EveningSelfStudyClock.Services;
using EveningSelfStudyClock.ViewModels;

namespace EveningSelfStudyClock.Views;

/// <summary>只占用 Shell 的覆盖层。测量不会撑大 Shell 或改变时钟、玻璃目标的坐标。</summary>
public sealed class TimetableOverlay : Panel
{
    private static readonly ClockBrushes Fallback = ClockBrushes.From(ClockTheme.Dark);
    private static readonly IBrush LightTint = Brush.Parse("#E6FFFFFF");
    private static readonly IBrush DarkTint = Brush.Parse("#CE191B20");
    private readonly ThemeVariantScope _theme = new();
    private readonly Grid _surface = new();
    private readonly Border _tint = new();
    private readonly Border _pickerBody = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(10) };
    private ClockBrushes _chrome = Fallback;
    private readonly Grid _strip = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Grid _frost = new() { IsHitTestVisible = false };
    private readonly FrostedCardBackdrop _backdrop = new() { Radius = 0 };
    private readonly StackPanel _lessons = new();
    private readonly ScrollViewer _scroll = new();
    private readonly Button _date = new()
    {
        Background = Brushes.Transparent, BorderThickness = default, Padding = new Thickness(6, 2),
        MinHeight = 36, HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(6)
    };
    private readonly TextBlock _dateText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _dateIcon = Icon(LucideIconKind.CalendarDays);
    private readonly TextBlock _dateChevron = Icon(LucideIconKind.ChevronDown);
    private readonly DockPanel _content = new();
    private readonly List<TimeSlot> _shown = new();
    private readonly List<TimeSlot> _pending = new();
    private Calendar? _calendar;
    private Viewbox? _picker;
    private DateTime _today, _displayDate;
    private string? _message;
    private int _current = -1, _completed = -1;
    private bool _right;
    private bool _settingCalendar;
    private int _focusIndex = -1;

    internal event Action? Dismiss;
    internal event Action<DateTime?>? SelectDate;
    internal event Action? SwitchSide;

    public TimetableOverlay()
    {
        ClipToBounds = true;
        var dismiss = new Border { Background = Brushes.Transparent };
        dismiss.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (!ClosePicker()) Dismiss?.Invoke();
        };
        _theme.Child = _surface;
        Children.Add(_theme);
        _surface.Children.Add(dismiss);
        _surface.Children.Add(_strip);
        _strip.Children.Add(_frost);
        _frost.Children.Add(_backdrop);
        _frost.Children.Add(_tint);
        _strip.Children.Add(_content);
        _date.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5,
            Children = { _dateIcon, _dateText, _dateChevron }
        };
        _content.Children.Add(_date);
        _date.Click += (_, _) => TogglePicker();
        _content.Children.Add(_scroll);
        _scroll.Content = _lessons;
        _scroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _scroll.VerticalContentAlignment = VerticalAlignment.Stretch;
        _scroll.PointerWheelChanged += (_, e) =>
        {
            if (_right || e.Delta.Y == 0 || _scroll.Extent.Width <= _scroll.Viewport.Width) return;
            _scroll.Offset = new Vector(_scroll.Offset.X - 60 * e.Delta.Y, 0);
            e.Handled = true;
        };
        SizeChanged += (_, _) => { if (IsVisible) Fit(); };
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        base.MeasureOverride(availableSize);
        return default;
    }

    private static TextBlock Icon(LucideIconKind kind) => new()
    {
        Text = IconGlyph.Of(kind), FontFamily = AppBase.LucideIconsFontFamily,
        VerticalAlignment = VerticalAlignment.Center
    };

    internal void RefreshAppearance()
    {
        var vm = DataContext as FullScreenClockViewModel;
        _chrome = vm?.Chrome ?? Fallback;
        _theme.RequestedThemeVariant = _chrome.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;
        _tint.Background = _chrome.IsLight ? LightTint : DarkTint;
        _pickerBody.Background = _chrome.PopupBackground;
        _date.Foreground = _chrome.TextBody;
        if (vm != null) TextElement.SetFontFamily(_surface, vm.ClockFontFamily);
        foreach (LessonCell cell in _lessons.Children) cell.ApplyPalette(_chrome);
        Fit();
    }

    private void TogglePicker()
    {
        if (ClosePicker()) return;
        if (_picker == null)
        {
            _calendar = new Calendar { SelectionMode = CalendarSelectionMode.SingleDate };
            _calendar.SelectedDatesChanged += (_, _) =>
            {
                if (!_settingCalendar && _calendar.SelectedDate is { } date) Choose(date);
            };
            var choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            void Add(string title, Action action)
            {
                var button = new Button { Content = title, Padding = new Thickness(10, 6), MinHeight = 36 };
                button.Click += (_, _) => action();
                choices.Children.Add(button);
            }
            Add("今天", () => Choose(null));
            Add("明天", () => Choose(_today.AddDays(1)));
            Add("切换方向", () => { ClosePicker(); SwitchSide?.Invoke(); });
            Add("收起", () => { ClosePicker(); Dismiss?.Invoke(); });
            _pickerBody.Child = new StackPanel { Spacing = 6, Children = { _calendar, choices } };
            _picker = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = _pickerBody };
            _surface.Children.Add(_picker);
        }
        _settingCalendar = true;
        try
        {
            _calendar!.DisplayDate = _displayDate;
            _calendar.SelectedDate = _displayDate;
        }
        finally { _settingCalendar = false; }
        _picker.HorizontalAlignment = _right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _picker.VerticalAlignment = _right ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        _picker.Margin = _right ? new Thickness(8, 54, 8, 8) : new Thickness(8, 8, 8, _strip.Height + 4);
        _picker.IsVisible = true;
    }

    internal bool ClosePicker()
    {
        if (_picker?.IsVisible != true) return false;
        _picker.IsVisible = false;
        return true;
    }

    private void Choose(DateTime? date)
    {
        ClosePicker();
        SelectDate?.Invoke(date?.Date);
    }

    internal void Show(BackdropLayer layer, bool right)
    {
        ClosePicker();
        _right = right;
        _backdrop.Layer = layer;
        _strip.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        _strip.VerticalAlignment = right ? VerticalAlignment.Stretch : VerticalAlignment.Bottom;
        _strip.Width = _strip.Height = double.NaN;
        var fade = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(right ? 1 : 0, right ? 0 : 1, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new(Colors.Transparent, 0),
                new(Color.FromArgb(55, 0, 0, 0), .09),
                new(Color.FromArgb(205, 0, 0, 0), .26),
                new(Colors.Black, .44)
            }
        };
        _frost.OpacityMask = fade;
        DockPanel.SetDock(_date, right ? Dock.Top : Dock.Left);
        _lessons.Orientation = right ? Orientation.Vertical : Orientation.Horizontal;
        _scroll.HorizontalScrollBarVisibility = right ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        _scroll.VerticalScrollBarVisibility = right ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        _content.Margin = right ? new Thickness(0, 10, 0, 6) : new Thickness(12, 14, 6, 2);
        _date.Margin = right ? new Thickness(26, 0, 6, 4) : new Thickness(0, 0, 8, 10);
        RefreshAppearance();
        _displayDate = default;
        IsVisible = true;
    }

    internal void Hide()
    {
        ClosePicker();
        IsVisible = false;
        _backdrop.Layer = null;
        _shown.Clear();
        _pending.Clear();
        _lessons.Children.Clear();
        _lessons.LayoutUpdated -= FocusCurrent;
        _focusIndex = -1;
    }

    internal void Update(DaySchedule day, DateTime now)
    {
        var current = day.Current(now);
        _pending.Clear();
        int active = -1, completed = 0;
        foreach (var slot in day.Slots)
        {
            if (!slot.IsClass || slot.HideByDefault && !ReferenceEquals(slot, current)) continue;
            if (ReferenceEquals(slot, current)) active = _pending.Count;
            else if (day.Date == now.Date && slot.End < now.TimeOfDay) completed++;
            _pending.Add(slot);
        }
        if (_today == now.Date && _displayDate == day.Date && _current == active &&
            _completed == completed && _message == day.Message && _shown.SequenceEqual(_pending)) return;

        _today = now.Date;
        _displayDate = day.Date;
        _message = day.Message;
        _current = active;
        _completed = completed;
        _shown.Clear();
        _shown.AddRange(_pending);
        _dateText.Text = (day.Date - _today).Days switch
        {
            0 => "今天", 1 => "明天", _ => day.Date.ToString("M/d")
        };
        ToolTip.SetTip(_date, day.Date.ToString("yyyy年M月d日 dddd"));
        _lessons.Children.Clear();
        if (_shown.Count == 0)
            _lessons.Children.Add(new LessonCell(day.Message ?? "当天无课程", _chrome, _right, null, false, false));
        for (var i = 0; i < _shown.Count; i++)
        {
            var slot = _shown[i];
            var name = string.IsNullOrWhiteSpace(slot.SubjectName) ? "未排课" : slot.SubjectName;
            var cell = new LessonCell(name, _chrome, _right, active < 0 ? null : i - active, i < completed, true);
            ToolTip.SetTip(cell, $"{name}   {slot.Start:hh\\:mm} – {slot.End:hh\\:mm}");
            _lessons.Children.Add(cell);
        }
        Fit();
    }

    // 字号和渐隐区域只跟可见区、课程文字有关，独立于背景图的像素尺寸。
    private void Fit()
    {
        if (Bounds.Width < 1 || Bounds.Height < 1 || _lessons.Children.Count == 0) return;
        var requested = (DataContext as FullScreenClockViewModel)?.CourseInfoFontSize ?? 28;
        var limit = Math.Clamp(Math.Min(Bounds.Width / 50, Bounds.Height / 27), 16, 48);
        var font = Math.Round(Math.Clamp(requested, 14, limit));
        _date.FontSize = _dateIcon.FontSize = Math.Max(14, Math.Round(font * .76));
        _dateChevron.FontSize = Math.Round(_date.FontSize * .8);
        _date.Measure(Size.Infinity);
        var length = _right ? Bounds.Height - _date.DesiredSize.Height - 16 : Bounds.Width - _date.DesiredSize.Width - 18;
        double total = 0, widest = 0, tallest = 0;
        foreach (LessonCell cell in _lessons.Children)
        {
            cell.Label.FontSize = font;
            cell.Label.Measure(Size.Infinity);
            var width = cell.Label.DesiredSize.Width;
            widest = Math.Max(widest, width);
            tallest = Math.Max(tallest, cell.Label.DesiredSize.Height);
            total += _right ? font * 1.9 : width + font;
        }
        if (_right)
            _strip.Width = Math.Min(Bounds.Width, Math.Max(_date.DesiredSize.Width + 8, Math.Min(widest, 7 * font) + 52 + font));
        else
            _strip.Height = Math.Min(Bounds.Height, Math.Max(_date.DesiredSize.Height, tallest + 14) + 16);
        int count = _lessons.Children.Count;
        _focusIndex = _current >= 0 ? _current : Math.Min(_completed, count - 1);
        if (!_right && length > 0 && total > length)
        {
            // 窄屏按整节课排满可见宽度，初次展开时两端不会各露出半个课名。
            int columns = Math.Clamp((int)(length / (widest + font * .5)), 1, count);
            _focusIndex = Math.Clamp(_focusIndex - columns / 2, 0, count - columns);
            foreach (LessonCell cell in _lessons.Children) cell.Width = Math.Floor(length / columns);
        }
        else
        {
            var extra = Math.Floor(Math.Max(0, length - total) / count);
            foreach (LessonCell cell in _lessons.Children)
            {
                if (_right) cell.Height = font * 1.9 + extra;
                else cell.Width = cell.Label.DesiredSize.Width + font + extra;
            }
        }
        // 两天课程数相同时 ScrollChanged 不一定触发，等新课位排好后再定位一次。
        _lessons.LayoutUpdated -= FocusCurrent;
        _lessons.LayoutUpdated += FocusCurrent;
    }

    private void FocusCurrent(object? sender, EventArgs e)
    {
        _lessons.LayoutUpdated -= FocusCurrent;
        if (_focusIndex < 0 || _focusIndex >= _lessons.Children.Count || _scroll.Viewport.Width < 1) return;
        var item = _lessons.Children[_focusIndex];
        if (item.Bounds.Width < 1 || item.Bounds.Height < 1) return;
        _focusIndex = -1;
        _scroll.Offset = _right ? new Vector(0, item.Bounds.Center.Y - _scroll.Viewport.Height / 2)
                               : new Vector(item.Bounds.X, 0);
    }

    private sealed class LessonCell : Decorator
    {
        private static readonly IBrush LightAccent = Brush.Parse(ClockTheme.Light.CourseInfoColor);
        private static readonly IBrush DarkAccent = Brush.Parse(ClockTheme.Dark.CourseInfoColor);
        private readonly bool _vertical, _ticks, _done;
        private readonly int? _distance;
        private readonly Pen _major = new(), _minor = new();
        internal TextBlock Label { get; }

        public LessonCell(string name, ClockBrushes chrome, bool vertical, int? distance, bool done, bool ticks)
        {
            _vertical = vertical;
            _ticks = ticks;
            _done = done;
            _distance = distance;
            Padding = vertical ? new Thickness(24, 0, 36, 0) : new Thickness(0, 0, 0, 10);
            Child = Label = new TextBlock
            {
                Text = name, FontWeight = distance == 0 ? FontWeight.SemiBold : FontWeight.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = vertical ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyPalette(chrome);
        }

        public void ApplyPalette(ClockBrushes chrome)
        {
            var accent = chrome.IsLight ? LightAccent : DarkAccent;
            Label.Foreground = _distance == 0 ? accent : _done ? chrome.TextSecondary : chrome.TextPrimary;
            _major.Brush = _distance == 0 ? accent : chrome.Divider;
            _major.Thickness = _distance == 0 ? 3 : 1.5;
            _minor.Brush = chrome.TextFaint;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (!_ticks) return;
            var w = Bounds.Width;
            var h = Bounds.Height;
            var center = (_vertical ? h : w) / 2;
            var major = _vertical ? 26d : 10d;
            for (int i = -2; i <= 2; i++)
            {
                var along = center * (1 + i * .4);
                var length = major * (_distance is { } delta
                    ? .22 + .78 / (1 + Math.Abs(delta + i / 5d) * .55) : .55);
                if (i != 0) length *= .5;
                var p = _vertical ? new Point(w - 3, along) : new Point(along, h - 2);
                var end = _vertical ? p - new Vector(length, 0) : p - new Vector(0, length);
                context.DrawLine(i == 0 ? _major : _minor, p, end);
            }
        }
    }
}
