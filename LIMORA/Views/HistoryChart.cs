using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LIMORA.Services;

namespace LIMORA.Views;

public sealed class HistoryChart : FrameworkElement
{
    public static readonly Color WeeklyColor = Color.FromRgb(52, 211, 153);   // #34D399 Emerald Mint
    public static readonly Color FiveHourColor = Color.FromRgb(56, 189, 248); // #38BDF8 Sky Cyan

    private static readonly Brush GridBrush = FreezeBrush("#1E2433");
    private static readonly Brush TextBrush = FreezeBrush("#8B96AB");
    private static readonly Brush PanelBrush = FreezeBrush("#121520");
    private static readonly Brush TooltipBorderBrush = FreezeBrush("#2D344A");
    private static readonly Pen GridPen = FreezePen(GridBrush, 1, new DashStyle([3, 5], 0));
    private static readonly Pen BaselinePen = FreezePen(FreezeBrush("#2A3144"), 1);
    private static readonly Pen CrosshairPen = FreezePen(FreezeBrush("#47516B"), 1, new DashStyle([3, 3], 0));
    private static readonly Typeface UiTypeface = new("Segoe UI Variable Text, Segoe UI");

    private static readonly SeriesStyle WeeklyStyle = SeriesStyle.Create(WeeklyColor);
    private static readonly SeriesStyle FiveHourStyle = SeriesStyle.Create(FiveHourColor);

    private Observation[] _weekly = [], _five = [];
    private DateTimeOffset _start, _end, _viewStart, _viewEnd;
    private bool _showWeekly = true, _showFive = true, _russian;
    private Point? _drag;
    private double? _hoverX;
    private DateTimeOffset _dragStart, _dragEnd;
    private string? _hover;
    private readonly ToolTip _tip;

    public HistoryChart()
    {
        _tip = new ToolTip
        {
            Placement = PlacementMode.Mouse,
            PlacementTarget = this,
            IsHitTestVisible = false,
            Background = PanelBrush,
            BorderBrush = TooltipBorderBrush,
            BorderThickness = new Thickness(1),
            Foreground = FreezeBrush("#F3F5F9"),
            Padding = new Thickness(10, 7, 10, 7)
        };
    }

    public void SetData(Observation[] weekly, Observation[] five, DateTimeOffset start, DateTimeOffset end,
        bool showWeekly, bool showFive, bool russian)
    {
        bool resetView = _end <= _start || end - start != _end - _start;
        _weekly = weekly;
        _five = five;
        _start = start;
        _end = end;
        if (resetView || _viewEnd - _viewStart >= end - start) ResetView();
        else SetView(_viewStart, _viewEnd - _viewStart);
        _showWeekly = showWeekly;
        _showFive = showFive;
        _russian = russian;
        HideTip();
        InvalidateVisual();
    }

    private Rect Plot => new(44, 18, Math.Max(0, ActualWidth - 108), Math.Max(0, ActualHeight - 48));
    private double X(DateTimeOffset t, Rect r) => r.Left + (t - _viewStart).TotalSeconds / (_viewEnd - _viewStart).TotalSeconds * r.Width;
    private static double Y(int value, Rect r) => r.Bottom - value / 100d * r.Height;

    private static SolidColorBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static Pen FreezePen(Brush brush, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (dash is not null) pen.DashStyle = dash;
        pen.Freeze();
        return pen;
    }

    private void Label(DrawingContext dc, string value, double x, double y, Brush brush, double size = 11.5, FontWeight? weight = null)
    {
        var typeface = weight is { } w
            ? new Typeface(UiTypeface.FontFamily, FontStyles.Normal, w, FontStretches.Normal)
            : UiTypeface;
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            typeface, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(x, y));
    }

    private void ResetView() { _viewStart = _start; _viewEnd = _end; }
    private void SetView(DateTimeOffset start, TimeSpan span)
    {
        if (span >= _end - _start) { ResetView(); return; }
        if (start < _start) start = _start;
        if (start > _end - span) start = _end - span;
        _viewStart = start;
        _viewEnd = start + span;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var r = Plot;
        if (r.Width < 30 || r.Height < 20 || _viewEnd <= _viewStart) return;

        // Subtle horizontal dashed gridlines only (no noisy box grid)
        for (int i = 0; i <= 4; i++)
        {
            double y = r.Top + r.Height * i / 4;
            dc.DrawLine(i == 4 ? BaselinePen : GridPen, new Point(r.Left, y), new Point(r.Right, y));
            Label(dc, $"{100 - 25 * i}%", 2, y - 7.5, TextBrush, 11);
        }

        // Clean X-axis timestamps
        bool calendar = _end - _start >= TimeSpan.FromDays(7) && _viewEnd - _viewStart >= TimeSpan.FromDays(1);
        if (calendar)
        {
            var local = _viewStart.ToLocalTime().Date.AddDays(1);
            while (new DateTimeOffset(local) < _viewEnd)
            {
                var time = new DateTimeOffset(local);
                double x = X(time, r);
                string label = local.ToString("dd.MM", CultureInfo.InvariantCulture);
                Label(dc, label, Math.Clamp(x - 16, 0, Math.Max(0, ActualWidth - 40)), r.Bottom + 9, TextBrush, 11);
                local = local.AddDays(1);
            }
        }
        else
        {
            int ticks = r.Width < 430 ? 3 : 5;
            for (int i = 0; i <= ticks; i++)
            {
                double x = r.Left + r.Width * i / ticks;
                var time = _viewStart + TimeSpan.FromTicks((long)((_viewEnd - _viewStart).Ticks * (double)i / ticks));
                string label = time.ToLocalTime().ToString((_viewEnd - _viewStart).TotalHours > 24 ? "dd.MM HH:mm" : "HH:mm");
                double half = label.Length * 3.1;
                Label(dc, label, Math.Clamp(x - half, 0, Math.Max(0, ActualWidth - half * 2)), r.Bottom + 9, TextBrush, 11);
            }
        }

        if (_showWeekly) DrawSeries(dc, _weekly, WeeklyStyle, r);
        if (_showFive) DrawSeries(dc, _five, FiveHourStyle, r);

        if (_hoverX is { } hx && hx >= r.Left && hx <= r.Right)
            dc.DrawLine(CrosshairPen, new Point(hx, r.Top), new Point(hx, r.Bottom));

        // Modern endpoint dot with soft halo + pill badge
        var labels = new List<(Observation Point, SeriesStyle Style)>();
        if (_showWeekly && LastVisible(_weekly) is { } week) labels.Add((week, WeeklyStyle));
        if (_showFive && LastVisible(_five) is { } five) labels.Add((five, FiveHourStyle));
        labels.Sort((a, b) => b.Point.Remaining.CompareTo(a.Point.Remaining));
        Rect? previousLabel = null;
        foreach (var (point, style) in labels)
        {
            double px = X(point.At, r);
            double py = Y(point.Remaining, r);
            double labelX = Math.Min(px + 9, ActualWidth - 54);
            double labelY = Math.Clamp(py - 11, r.Top - 11, r.Bottom - 11);
            var label = new Rect(labelX, labelY, 50, 22);
            if (previousLabel is { } previous)
            {
                previous.Inflate(2, 3);
                if (previous.IntersectsWith(label))
                {
                    double above = previous.Top - label.Height;
                    double below = previous.Bottom;
                    label.Y = above >= r.Top - 11 ? above : below;
                }
            }
            previousLabel = label;

            dc.DrawEllipse(style.HaloBrush, null, new Point(px, py), 8, 8);
            dc.DrawEllipse(style.Ink, null, new Point(px, py), 4, 4);
            dc.DrawRoundedRectangle(PanelBrush, style.BadgePen, label, 7, 7);
            Label(dc, $"{point.Remaining}%", label.X + 8, label.Y + 3, style.Ink, 12, FontWeights.SemiBold);
        }
    }

    private Observation? LastVisible(Observation[] points) =>
        points.LastOrDefault(p => p.At >= _viewStart && p.At <= _viewEnd);

    private void DrawSeries(DrawingContext dc, Observation[] points, SeriesStyle style, Rect r)
    {
        if (points.Length == 0) return;

        var area = new StreamGeometry();
        var normal = new StreamGeometry();
        var gaps = new StreamGeometry();
        using (var a = area.Open())
        using (var n = normal.Open())
        using (var g = gaps.Open())
        {
            Point P(Observation o) => new(X(o.At, r), Y(o.Remaining, r));
            a.BeginFigure(new Point(X(points[0].At, r), r.Bottom), true, true);
            a.LineTo(P(points[0]), true, false);
            StreamGeometryContext? active = null;
            void Segment(Point from, Point to, bool quiet)
            {
                var ctx = quiet ? g : n;
                if (active != ctx) { ctx.BeginFigure(from, false, false); active = ctx; }
                ctx.LineTo(to, true, false);
                if (quiet)
                {
                    a.LineTo(new Point(from.X, r.Bottom), true, false);
                    a.BeginFigure(new Point(to.X, r.Bottom), true, true);
                    a.LineTo(to, true, false);
                }
                else a.LineTo(to, true, false);
            }
            for (int i = 1; i < points.Length; i++)
            {
                var left = points[i - 1];
                var right = points[i];
                if (right.At <= left.At) continue;
                bool quiet = right.At - left.At > TimeSpan.FromMinutes(10) || left.Reset != right.Reset || right.Remaining > left.Remaining;
                if (HistoryAnalysis.ObservedReset(left, right) is { } reset)
                {
                    var before = new Point(X(reset, r), Y(left.Remaining, r));
                    var after = new Point(X(reset, r), Y(right.Remaining, r));
                    Segment(P(left), before, quiet);
                    Segment(before, after, false);
                    Segment(after, P(right), quiet);
                }
                else Segment(P(left), P(right), quiet);
            }
            a.LineTo(new Point(X(points[^1].At, r), r.Bottom), true, false);
        }
        area.Freeze();
        normal.Freeze();
        gaps.Freeze();

        dc.PushClip(new RectangleGeometry(r));
        dc.DrawGeometry(style.AreaFill, null, area);
        dc.DrawGeometry(null, style.MutedPen, gaps);
        dc.DrawGeometry(null, style.GlowPen, normal);
        dc.DrawGeometry(null, style.StrokePen, normal);
        if (points.Length == 1)
            dc.DrawEllipse(style.Ink, null, new Point(X(points[0].At, r), Y(points[0].Remaining, r)), 2.5, 2.5);
        foreach (var (left, right) in points.Zip(points.Skip(1)))
        {
            if (HistoryAnalysis.ObservedReset(left, right) is not { } reset || reset < _viewStart || reset > _viewEnd) continue;
            double x = X(reset, r);
            dc.DrawLine(style.ResetPen, new Point(x, r.Top), new Point(x, r.Bottom));
        }
        dc.Pop();
    }

    private void HideTip()
    {
        _tip.IsOpen = false;
        _hover = null;
        if (_hoverX is not null)
        {
            _hoverX = null;
            InvalidateVisual();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var r = Plot;
        var p = e.GetPosition(this);
        if (!r.Contains(p) || _end <= _start) return;
        double fraction = (p.X - r.Left) / r.Width;
        var span = _viewEnd - _viewStart;
        var ticks = Math.Clamp((long)(span.Ticks * Math.Pow(0.75, e.Delta / 120d)),
            Math.Min(TimeSpan.FromMinutes(5).Ticks, (_end - _start).Ticks), (_end - _start).Ticks);
        var anchor = _viewStart + TimeSpan.FromTicks((long)(span.Ticks * fraction));
        SetView(anchor - TimeSpan.FromTicks((long)(ticks * fraction)), TimeSpan.FromTicks(ticks));
        HideTip();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!Plot.Contains(e.GetPosition(this)) || _end <= _start) return;
        if (e.ClickCount == 2) { ResetView(); HideTip(); InvalidateVisual(); e.Handled = true; return; }
        _drag = e.GetPosition(this);
        _dragStart = _viewStart;
        _dragEnd = _viewEnd;
        CaptureMouse();
        HideTip();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _drag = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _drag = null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var r = Plot;
        var p = e.GetPosition(this);
        if (_drag is { } origin && IsMouseCaptured && r.Width > 0)
        {
            var span = _dragEnd - _dragStart;
            long shift = (long)((origin.X - p.X) / r.Width * span.Ticks);
            long min = (_start - _dragStart).Ticks, max = (_end - _dragEnd).Ticks;
            SetView(_dragStart.AddTicks(Math.Clamp(shift, min, max)), span);
            InvalidateVisual();
            return;
        }
        if (!r.Contains(p) || r.Width <= 0 || _viewEnd <= _viewStart) { HideTip(); return; }
        _hoverX = p.X;
        InvalidateVisual();

        var target = _viewStart + TimeSpan.FromTicks((long)((p.X - r.Left) / r.Width * (_viewEnd - _viewStart).Ticks));
        var lines = new List<string>();
        foreach (var (points, name, visible) in new[] {
            (_weekly, _russian ? "Неделя" : "Weekly", _showWeekly),
            (_five, _russian ? "5 часов" : "5 hours", _showFive) })
        {
            if (!visible || points.Length == 0) continue;
            int index = LowerBound(points, target);
            if (index > 0 && index < points.Length)
            {
                var left = points[index - 1];
                var right = points[index];
                if (HistoryAnalysis.ObservedReset(left, right) is { } reset && Math.Abs(X(reset, r) - p.X) <= 6)
                {
                    lines.Add($"{name} · {(_russian ? "сброс" : "reset")} {reset.ToLocalTime():dd.MM HH:mm}");
                    continue;
                }
                if (target > left.At && target < right.At && right.At - left.At > TimeSpan.FromMinutes(10))
                {
                    lines.Add($"{name} · {(_russian ? "пропуск наблюдений" : "observation gap")}");
                    lines.Add($"{left.At.ToLocalTime():dd.MM HH:mm} — {right.At.ToLocalTime():dd.MM HH:mm}");
                    continue;
                }
            }
            Observation? nearest = index == 0 ? points[0] : index == points.Length ? points[^1] :
                target - points[index - 1].At <= points[index].At - target ? points[index - 1] : points[index];
            if (Math.Abs(X(nearest.At, r) - p.X) <= 12)
                lines.Add($"{name} · {nearest.Remaining}% · {nearest.At.ToLocalTime():dd.MM HH:mm}" +
                    (nearest.Reset is { } resetAt ? $"\n{(_russian ? "Сброс" : "Reset")}: {resetAt.ToLocalTime():dd.MM HH:mm}" : ""));
        }
        string content = string.Join("\n", lines);
        if (content.Length == 0) { _tip.IsOpen = false; _hover = null; return; }
        if (_hover == content) return;
        _hover = content;
        _tip.Content = new TextBlock { Text = content, Foreground = FreezeBrush("#F3F5F9") };
        _tip.IsOpen = true;
    }

    private static int LowerBound(Observation[] points, DateTimeOffset target)
    {
        int lo = 0, hi = points.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (points[mid].At < target) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        HideTip();
    }

    private sealed record SeriesStyle(
        SolidColorBrush Ink,
        SolidColorBrush HaloBrush,
        LinearGradientBrush AreaFill,
        Pen StrokePen,
        Pen GlowPen,
        Pen MutedPen,
        Pen ResetPen,
        Pen BadgePen)
    {
        public static SeriesStyle Create(Color color)
        {
            var ink = new SolidColorBrush(color);
            ink.Freeze();
            var halo = new SolidColorBrush(Color.FromArgb(46, color.R, color.G, color.B));
            halo.Freeze();
            var glowBrush = new SolidColorBrush(Color.FromArgb(36, color.R, color.G, color.B));
            glowBrush.Freeze();
            var muted = new SolidColorBrush(Color.FromArgb(145, color.R, color.G, color.B));
            muted.Freeze();
            var resetBrush = new SolidColorBrush(Color.FromArgb(170, color.R, color.G, color.B));
            resetBrush.Freeze();
            var area = new LinearGradientBrush(
                Color.FromArgb(42, color.R, color.G, color.B),
                Color.FromArgb(0, color.R, color.G, color.B),
                new Point(0, 0), new Point(0, 1));
            area.Freeze();

            return new SeriesStyle(
                ink,
                halo,
                area,
                FreezePen(ink, 2.5),
                FreezePen(glowBrush, 7),
                FreezePen(muted, 2),
                FreezePen(resetBrush, 1.25, new DashStyle([4, 4], 0)),
                FreezePen(ink, 1));
        }
    }
}
