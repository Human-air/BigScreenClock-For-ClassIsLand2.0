using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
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
    private static readonly Avalonia.Input.Cursor HandCursor = new(Avalonia.Input.StandardCursorType.Hand);
    private static readonly ClockBrushes Dark = ClockBrushes.From(ClockTheme.Dark);
    private static readonly ClockBrushes Light = ClockBrushes.From(ClockTheme.Light);
    private static readonly IBrush LightTint = Brush.Parse("#C8FFFFFF");
    private static readonly IBrush DarkTint = Brush.Parse("#C8000000");
    private readonly ThemeVariantScope _theme = new();
    private readonly Grid _surface = new();
    private readonly Border _tint = new();
    private readonly Border _pickerBody = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(10) };
    private ClockBrushes _chrome = Dark;
    private readonly VisualTween _reveal = new();
    internal bool RevealRunning => _reveal.Running;
    private readonly TranslateTransform _slide = new();
    internal bool IsOpen { get; private set; }
    private readonly Border _detailBody = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 9) };
    private readonly Viewbox _detail = new()
    {
        StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false
    };
    private LessonCell? _detailCell;
    private readonly Grid _strip = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Grid _frost = new() { IsHitTestVisible = false };
    private readonly FrostedCardBackdrop _backdrop = new() { Radius = 0, LocalBlurFallback = true };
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
    private bool _settingCalendar;
    private int _focusIndex = -1;

    internal event Action? Dismiss;
    internal event Action<DateTime?>? SelectDate;

    public TimetableOverlay()
    {
        ClipToBounds = true;
        var dismiss = new Border { Background = Brushes.Transparent };
        dismiss.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (!ClosePicker() && !CloseDetail()) Dismiss?.Invoke();
        };
        _theme.Child = _surface;
        Children.Add(_theme);
        _surface.Children.Add(dismiss);
        _surface.Children.Add(_strip);
        _detail.Child = _detailBody;
        _surface.Children.Add(_detail);
        _detail.Tapped += (_, e) => { CloseDetail(); e.Handled = true; };
        _scroll.ScrollChanged += (_, e) => { if (e.OffsetDelta.X != 0) CloseDetail(); };
        _strip.VerticalAlignment = VerticalAlignment.Bottom;
        // 渐变只占文字上方的留白。按整条高度渐变时，左下计数会透到日期和课名里。
        const double topPadding = 14;
        _frost.OpacityMask = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(0, topPadding, RelativeUnit.Absolute),
            GradientStops = new GradientStops
            {
                new(Colors.Transparent, 0),
                new(Color.FromArgb(46, 0, 0, 0), .25),
                new(Color.FromArgb(209, 0, 0, 0), .75),
                new(Colors.Black, 1)
            }
        };
        DockPanel.SetDock(_date, Dock.Left);
        _lessons.Orientation = Orientation.Horizontal;
        _lessons.HorizontalAlignment = HorizontalAlignment.Center;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _content.Margin = new Thickness(12, topPadding, 6, 2);
        _date.Margin = new Thickness(0, 0, 8, 24);
        _strip.Children.Add(_frost);
        _frost.Children.Add(_backdrop);
        _frost.Children.Add(_tint);
        _content.RenderTransform = _slide;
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
            if (e.Delta.Y == 0 || _scroll.Extent.Width <= _scroll.Viewport.Width) return;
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
        var layer = _backdrop.Layer;
        var wallpaper = layer?.HasWallpaper == true;
        var light = ClockThemeApplier.OverlayIsLight(Plugin.Settings, wallpaper,
            vm?.Chrome.IsLight ?? ActualThemeVariant == ThemeVariant.Light);
        _chrome = light ? Light : Dark;
        _theme.RequestedThemeVariant = _chrome.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;
        _backdrop.IsVisible = wallpaper;
        _tint.Background = wallpaper
            ? (light ? LightTint : DarkTint)
            : layer?.ThemeBackground ?? Brushes.Transparent;
        _pickerBody.Background = _detailBody.Background = _chrome.PopupBackground;
        _detailBody.BorderBrush = _chrome.PopupBorder;
        _detailBody.BorderThickness = new Thickness(1);
        TextElement.SetForeground(_detailBody, _chrome.PopupText);
        _date.Foreground = _chrome.TextBody;
        if (vm != null) TextElement.SetFontFamily(_surface, vm.ClockFontFamily);
        foreach (LessonCell cell in _lessons.Children) cell.ApplyPalette(_chrome);
        Fit();
    }

    internal bool CloseDetail()
    {
        if (_detailCell == null) return false;
        _detail.IsVisible = false;
        _detailCell = null;
        _detailBody.Child = null;
        return true;
    }

    private void ToggleDetail(LessonCell cell, TimeSlot slot, string name)
    {
        ClosePicker();
        bool same = _detailCell == cell;
        CloseDetail();
        if (same) return;
        var title = slot.IsChangedClass ? $"{name}　临时调课" : name;
        var teacher = string.IsNullOrWhiteSpace(slot.TeacherName) ? "" : $"　{slot.TeacherName}";
        _detailBody.Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 17 },
                new TextBlock { Text = $"{slot.Start:hh\\:mm} – {slot.End:hh\\:mm}{teacher}", FontSize = 15 }
            }
        };
        _detailCell = cell;
        _detail.IsVisible = true;
        PositionDetail();
    }

    private void PositionDetail()
    {
        if (_detailCell is not { } cell || Bounds.Width < 24) return;
        var middle = cell.TranslatePoint(new Point(cell.Bounds.Width / 2, 0), _surface)?.X ?? Bounds.Width / 2;
        _detailBody.Measure(Size.Infinity);
        var w = Math.Min(_detailBody.DesiredSize.Width, Bounds.Width - 16);
        var x = Math.Clamp(middle - w / 2, 8, Math.Max(8, Bounds.Width - 8 - w));
        _detail.Margin = new Thickness(x, 8, 8, _strip.Height + 2);
    }

    private void TogglePicker()
    {
        CloseDetail();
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
            Add("今天", () => Choose(_today));
            Add("明天", () => Choose(_today.AddDays(1)));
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
        _picker.HorizontalAlignment = HorizontalAlignment.Left;
        _picker.VerticalAlignment = VerticalAlignment.Bottom;
        _picker.Margin = new Thickness(8, 8, 8, _strip.Height + 4);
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

    internal void Show(BackdropLayer layer)
    {
        ClosePicker();
        var opening = !IsOpen;
        var wasVisible = IsVisible;
        IsOpen = true;
        _backdrop.Layer = layer;
        _strip.IsHitTestVisible = true;
        RefreshAppearance();
        _displayDate = default;
        IsVisible = true;
        if (opening)
        {
            if (!wasVisible) _strip.Opacity = 0;
            Reveal(true);
        }
    }

    private void Reveal(bool show)
    {
        var start = _strip.Opacity;
        var end = show ? 1d : 0d;
        _reveal.Fade(this, 360, start, end, opacity =>
        {
            _strip.Opacity = opacity;
            // 只移动文字与标尺，磨砂取样点始终和背景图对齐。
            _slide.Y = 10 * (1 - opacity);
        }, show ? null : ClearStrip);
    }

    internal void Hide(bool animate = false)
    {
        ClosePicker();
        CloseDetail();
        IsOpen = false;
        // 固定课表淡出期间仍由空白层接住连点，避免按到背后的退出键。
        // 悬停预览本来就不接收输入，不改变它的命中状态。
        _strip.IsHitTestVisible = false;
        if (animate && _strip.Opacity > 0) Reveal(false);
        else
        {
            _reveal.Stop();
            ClearStrip();
        }
    }

    private void ClearStrip()
    {
        IsVisible = false;
        IsHitTestVisible = false;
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
            // 全天表列出每节已启用的课，包括 CI 主界面只在上课时显示的课。
            if (!slot.IsClass) continue;
            if (ReferenceEquals(slot, current)) active = _pending.Count;
            else if (day.Date == now.Date && slot.End < now.TimeOfDay) completed++;
            _pending.Add(slot);
        }
        if (_today == now.Date && _displayDate == day.Date && _current == active &&
            _completed == completed && _message == day.Message && _shown.SequenceEqual(_pending)) return;

        CloseDetail();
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
            _lessons.Children.Add(new LessonCell(day.Message ?? "当天无课程", _chrome, null, false, false));
        for (var i = 0; i < _shown.Count; i++)
        {
            var slot = _shown[i];
            var name = string.IsNullOrWhiteSpace(slot.SubjectName) ? "未排课" : slot.SubjectName;
            var cell = new LessonCell(name, _chrome, active < 0 ? null : i - active, i < completed, true);
            ToolTip.SetTip(cell, $"{name}   {slot.Start:hh\\:mm} – {slot.End:hh\\:mm}");
            if (slot.IsChangedClass) cell.MarkChanged();
            cell.Cursor = HandCursor;
            cell.Tapped += (_, e) =>
            {
                if (!IsOpen) return;
                ToggleDetail(cell, slot, name);
                e.Handled = true;
            };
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
        var length = Bounds.Width - _date.DesiredSize.Width - 18;
        double tallest = 0;
        foreach (LessonCell cell in _lessons.Children)
        {
            cell.Label.FontSize = cell.Current ? Math.Round(font * 1.18) : font;
            cell.ScaleBadge(font);
            cell.Label.Measure(Size.Infinity);
            tallest = Math.Max(tallest, cell.Label.DesiredSize.Height);
        }
        _strip.Height = Math.Min(Bounds.Height, Math.Max(_date.DesiredSize.Height, tallest + 29) + 16);
        PositionDetail();
        int count = _lessons.Children.Count;
        _focusIndex = _current >= 0 ? _current : Math.Min(_completed, count - 1);
        _scroll.MaxWidth = double.PositiveInfinity;
        if (length > 0)
        {
            // 24 号字时，双字课名相距约 104 DIP。长课名只占自己的宽度，空白留在整排两边。
            var gap = Math.Round(font * 7 / 3);
            foreach (LessonCell cell in _lessons.Children)
                cell.Width = Math.Min(length, Math.Ceiling(cell.Label.DesiredSize.Width) + gap);
            FitHorizontalViewport(length);
        }
        // 两天课程数相同时 ScrollChanged 不一定触发，等新课位排好后再定位一次。
        _lessons.LayoutUpdated -= FocusCurrent;
        _lessons.LayoutUpdated += FocusCurrent;
    }

    // 窄屏从当前课程向两侧选取完整的课格，只缩小滚动区，不拉伸课格。
    private void FitHorizontalViewport(double available)
    {
        var cells = _lessons.Children;
        int first = _focusIndex, last = first;
        double width = cells[first].Width;
        while (true)
        {
            var left = first > 0 ? cells[first - 1].Width : double.PositiveInfinity;
            var right = last + 1 < cells.Count ? cells[last + 1].Width : double.PositiveInfinity;
            if (width + Math.Min(left, right) > available) break;
            if (width + right > available || (width + left <= available && _focusIndex - first <= last - _focusIndex))
            {
                width += left;
                first--;
            }
            else
            {
                width += right;
                last++;
            }
        }
        if (first > 0 || last < cells.Count - 1) _scroll.MaxWidth = width;
        _focusIndex = first;
    }

    private void FocusCurrent(object? sender, EventArgs e)
    {
        _lessons.LayoutUpdated -= FocusCurrent;
        if (_focusIndex < 0 || _focusIndex >= _lessons.Children.Count || _scroll.Viewport.Width < 1) return;
        var item = _lessons.Children[_focusIndex];
        if (item.Bounds.Width < 1 || item.Bounds.Height < 1) return;
        _focusIndex = -1;
        _scroll.Offset = new Vector(item.Bounds.X, 0);
    }

    private sealed class LessonCell : Decorator
    {
        private readonly bool _ticks, _done;
        private readonly int? _distance;
        private readonly Pen _major = new(), _minor = new();
        internal bool Current => _distance == 0;
        internal TextBlock Label { get; }

        public LessonCell(string name, ClockBrushes chrome, int? distance, bool done, bool ticks)
        {
            _ticks = ticks;
            _done = done;
            _distance = distance;
            Padding = new Thickness(0, 0, 0, 25);
            Child = Label = new TextBlock
            {
                Text = name, FontWeight = distance == 0 ? FontWeight.ExtraBold : FontWeight.Normal,
                TextDecorations = null,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyPalette(chrome);
        }

        private Border? _badge;

        internal void MarkChanged()
        {
            var glyph = new TextBlock
            {
                Text = "调", FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            _badge = new Border
            {
                CornerRadius = new CornerRadius(100), Child = glyph,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false
            };
            // 外观色可能整支替换，也可能由 CI 就地更新同一支画刷。
            SolidColorBrush? watched = null;
            void UpdateText()
            {
                if (_badge.Background is ISolidColorBrush fill)
                    glyph.Foreground = ClockBrushes.BadgeText(fill, _badge.ActualThemeVariant == ThemeVariant.Light);
            }
            void OnAccentChanged(object? sender, AvaloniaPropertyChangedEventArgs e) => UpdateText();
            void StopWatching()
            {
                if (watched != null) watched.PropertyChanged -= OnAccentChanged;
                watched = null;
            }
            void SyncAccent()
            {
                if (!_badge.IsAttachedToVisualTree()) return;
                StopWatching();
                _badge.Background = _badge.TryFindResource("AccentFillColorDefaultBrush", out var value)
                    && value is ISolidColorBrush accent ? accent
                    : _badge.TryFindResource("AccentButtonBackground", out value) && value is ISolidColorBrush fallback
                        ? fallback : Brushes.RoyalBlue;
                watched = _badge.Background as SolidColorBrush;
                if (watched != null) watched.PropertyChanged += OnAccentChanged;
                UpdateText();
            }
            _badge.AttachedToVisualTree += (_, _) => SyncAccent();
            _badge.DetachedFromVisualTree += (_, _) => StopWatching();
            _badge.ActualThemeVariantChanged += (_, _) => SyncAccent();
            ((IResourceHost)_badge).ResourcesChanged += (_, _) => SyncAccent();
            Child = null;
            Child = new Grid { HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Children = { Label, _badge } };
        }

        internal void ScaleBadge(double font)
        {
            if (_badge == null) return;
            var diameter = Math.Max(15, Math.Round(font * .78));
            _badge.Width = _badge.Height = diameter;
            ((TextBlock)_badge.Child!).FontSize = Math.Round(diameter * .68);
            var inset = Math.Ceiling(diameter * .87);
            Label.Margin = new Thickness(inset, Math.Ceiling(diameter * .48), inset, 0);
        }

        public void ApplyPalette(ClockBrushes chrome)
        {
            Label.Foreground = _done ? chrome.TextSecondary : chrome.TextPrimary;
            _major.Brush = _distance == 0 ? chrome.TextPrimary : chrome.TextSecondary;
            _major.Thickness = Current ? 3 : 1.4;
            _minor.Brush = Current ? chrome.TextSecondary : chrome.Divider;
            InvalidateVisual();
        }

        // 常态是一长多短。当前课附近三节内平滑抬高，越靠近课名，短刻度也越长。
        internal static double TickLength(int? distance, int index, double pitch)
        {
            double proximity = Math.Max(0, 1 - Math.Abs(distance ?? 3) / 3d);
            double lift = proximity * proximity * (3 - 2 * proximity);
            double peak = 8 + 15 * lift;
            if (index == 0) return peak;
            double baseLength = 3;
            double falloff = Math.Max(0, 1 - Math.Abs(index) * pitch / (14 + 30 * lift));
            return baseLength + (peak - baseLength) * .75 * falloff * falloff;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (!_ticks) return;
            // 整个课格都可点，触屏不用准确点中笔画或刻度线。
            context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
            var w = Bounds.Width;
            var h = Bounds.Height;
            var span = w;
            // 每个课名对齐一根主刻度；短刻度的间距约为 6px，与课程数量无关。
            int n = Math.Max(1, (int)Math.Round((span / 6 - 1) / 2));
            var pitch = span / (2 * n + 1);
            for (int i = -n; i <= n; i++)
            {
                var along = span / 2 + i * pitch;
                var length = TickLength(_distance, i, pitch);
                var p = new Point(along, h - 2);
                var end = p - new Vector(0, length);
                context.DrawLine(i == 0 ? _major : _minor, p, end);
            }
        }
    }
}
