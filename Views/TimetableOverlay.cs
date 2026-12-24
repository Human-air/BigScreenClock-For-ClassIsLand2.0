using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EveningSelfStudyClock.Services;
using EveningSelfStudyClock.ViewModels;

namespace EveningSelfStudyClock.Views;

/// <summary>只占用 Shell 的覆盖层。测量不会撑大 Shell 或改变时钟、玻璃目标的坐标。</summary>
public sealed class TimetableOverlay : Panel
{
    private readonly Grid _strip = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Grid _frost = new() { IsHitTestVisible = false };
    private readonly FrostedCardBackdrop _backdrop = new() { Radius = 0 };
    private readonly StackPanel _lessons = new();
    private readonly ScrollViewer _scroll = new();
    private readonly Button _date = MakeButton("今天");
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
        Children.Add(dismiss);
        Children.Add(_strip);
        _strip.Children.Add(_frost);
        _frost.Children.Add(_backdrop);
        _frost.Children.Add(new Border { Background = Brush.Parse("#CB091929") });
        _strip.Children.Add(_content);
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

    private static Button MakeButton(string title) => new()
    {
        Content = title, Foreground = Brushes.White, Background = Brush.Parse("#35546B83"),
        BorderBrush = Brush.Parse("#52FFFFFF"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 4),
        MinHeight = 36, HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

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
                var button = MakeButton(title);
                button.Click += (_, _) => action();
                choices.Children.Add(button);
            }
            Add("今天", () => Choose(null));
            Add("明天", () => Choose(_today.AddDays(1)));
            Add("切换方向", () => { ClosePicker(); SwitchSide?.Invoke(); });
            Add("收起", () => { ClosePicker(); Dismiss?.Invoke(); });
            var panel = new StackPanel { Spacing = 6, Children = { _calendar, choices } };
            _picker = new Viewbox
            {
                StretchDirection = StretchDirection.DownOnly,
                Child = new Border
                {
                    Background = Brush.Parse("#FA132535"), CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(10), Child = panel
                }
            };
            Children.Add(_picker);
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
        _right = right;
        _backdrop.Layer = layer;
        _strip.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        _strip.VerticalAlignment = right ? VerticalAlignment.Stretch : VerticalAlignment.Bottom;
        _strip.Width = _strip.Height = double.NaN;
        var fade = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(right ? 1 : 0, right ? 0 : 1, RelativeUnit.Relative),
            GradientStops = new GradientStops { new(Colors.Transparent, 0), new(Colors.Black, right ? .22 : .26) }
        };
        _frost.OpacityMask = fade;
        DockPanel.SetDock(_date, right ? Dock.Top : Dock.Left);
        _lessons.Orientation = right ? Orientation.Vertical : Orientation.Horizontal;
        _scroll.HorizontalScrollBarVisibility = right ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        _scroll.VerticalScrollBarVisibility = right ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        _content.Margin = right ? new Thickness(0, 6, 0, 6) : new Thickness(10, 9, 4, 0);
        _date.Margin = right ? new Thickness(18, 0, 4, 4) : new Thickness(0, 0, 6, 0);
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
        _date.Content = (day.Date - _today).Days switch
        {
            0 => "今天 ⌄", 1 => "明天 ⌄", _ => day.Date.ToString("M/d") + " ⌄"
        };
        ToolTip.SetTip(_date, day.Date.ToString("yyyy年M月d日 dddd"));
        _lessons.Children.Clear();
        if (_shown.Count == 0)
            _lessons.Children.Add(new LessonCell(day.Message ?? "当天无课程", _right, -1, false, false));
        for (var i = 0; i < _shown.Count; i++)
        {
            var slot = _shown[i];
            var name = string.IsNullOrWhiteSpace(slot.SubjectName) ? "未排课" : slot.SubjectName;
            var cell = new LessonCell(name, _right, active < 0 ? int.MinValue : i - active, i < completed, true);
            ToolTip.SetTip(cell, $"{name}   {slot.Start:hh\\:mm} – {slot.End:hh\\:mm}");
            _lessons.Children.Add(cell);
        }
        Fit();
    }

    // 字号和渐隐区域只跟可见区、课程文字有关，独立于背景图的像素尺寸。
    private void Fit()
    {
        if (Bounds.Width < 1 || Bounds.Height < 1 || _lessons.Children.Count == 0) return;
        var font = Math.Clamp(Math.Min(Bounds.Width / 50, Bounds.Height / 27), 16, 36);
        _date.FontSize = Math.Max(14, font * .8);
        _date.Measure(Size.Infinity);
        var length = _right ? Bounds.Height - _date.DesiredSize.Height - 12 : Bounds.Width - _date.DesiredSize.Width - 14;
        double total = 0, widest = 0;
        foreach (LessonCell cell in _lessons.Children)
        {
            cell.Label.FontSize = font;
            cell.Label.Measure(Size.Infinity);
            var width = cell.Label.DesiredSize.Width;
            widest = Math.Max(widest, width);
            total += _right ? font * 1.9 : width + font;
        }
        if (_right)
            _strip.Width = Math.Min(Bounds.Width, Math.Max(_date.DesiredSize.Width + 8, Math.Min(widest, 7 * font) + 42 + font));
        else
            _strip.Height = Math.Min(Bounds.Height, Math.Max(_date.DesiredSize.Height + 15, font * 1.65 + 22));
        var extra = Math.Floor(Math.Max(0, length - total) / _lessons.Children.Count);
        foreach (LessonCell cell in _lessons.Children)
        {
            if (_right) cell.Height = font * 1.9 + extra;
            else cell.Width = cell.Label.DesiredSize.Width + font + extra;
        }
        _focusIndex = _current >= 0 ? _current : Math.Min(_completed, _lessons.Children.Count - 1);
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
        var center = item.Bounds.Center;
        _focusIndex = -1;
        _scroll.Offset = _right ? new Vector(0, center.Y - _scroll.Viewport.Height / 2)
                               : new Vector(center.X - _scroll.Viewport.Width / 2, 0);
    }

    private sealed class LessonCell : Decorator
    {
        private static readonly IBrush Accent = Brush.Parse("#93FFE1");
        private static readonly IBrush Past = Brush.Parse("#B8E0EDFA");
        private readonly bool _vertical, _ticks;
        private readonly int _distance;
        private readonly Pen _major, _minor;
        internal TextBlock Label { get; }

        public LessonCell(string name, bool vertical, int distance, bool done, bool ticks)
        {
            _vertical = vertical;
            _ticks = ticks;
            _distance = distance;
            var ink = distance == 0 ? Accent : done ? Past : Brushes.White;
            _major = new Pen(ink, distance == 0 ? 3 : 1.6);
            _minor = new Pen(Past, 1);
            Padding = vertical ? new Thickness(19, 0, 36, 0) : new Thickness(0, 0, 0, 13);
            Child = Label = new TextBlock
            {
                Text = name, Foreground = ink, FontWeight = distance == 0 ? FontWeight.Bold : FontWeight.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = vertical ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (!_ticks) return;
            var w = Bounds.Width;
            var h = Bounds.Height;
            var center = (_vertical ? h : w) / 2;
            var major = _vertical ? 26d : 12d;
            for (int i = -2; i <= 2; i++)
            {
                var along = center * (1 + i * .4);
                var length = major * (_distance == int.MinValue ? .55 : .24 + .76 / (1 + Math.Abs(_distance + i / 5d) * .55));
                if (i != 0) length *= .5;
                var p = _vertical ? new Point(w - 3, along) : new Point(along, h - 2);
                var end = _vertical ? p - new Vector(length, 0) : p - new Vector(0, length);
                context.DrawLine(i == 0 ? _major : _minor, p, end);
            }
        }
    }
}
