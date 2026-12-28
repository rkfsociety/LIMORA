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
    public static readonly Color WeeklyColor = Color.FromRgb(74, 240, 176);
    public static readonly Color FiveHourColor = Color.FromRgb(53, 200, 255);
    private static readonly Brush GridBrush = BrushFrom("#284B5D");
    private static readonly Brush TextBrush = BrushFrom("#D0E2EB");
    private static readonly Brush PanelBrush = BrushFrom("#082330");
    private Observation[] _weekly = [], _five = [];
    private DateTimeOffset _start, _end, _viewStart, _viewEnd;
    private bool _showWeekly = true, _showFive = true, _russian;
    private Point? _drag;
    private DateTimeOffset _dragStart, _dragEnd;
    private string? _hover;
    private readonly ToolTip _tip;

    public HistoryChart()
    {
        _tip = new ToolTip { Placement = PlacementMode.Mouse, PlacementTarget = this, IsHitTestVisible = false,
            Background = PanelBrush, BorderBrush = GridBrush, Foreground = TextBrush };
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

    private Rect Plot => new(48, 25, Math.Max(0, ActualWidth - 111), Math.Max(0, ActualHeight - 65));
    private double X(DateTimeOffset t, Rect r) => r.Left + (t - _viewStart).TotalSeconds / (_viewEnd - _viewStart).TotalSeconds * r.Width;
    private static double Y(int value, Rect r) => r.Bottom - value / 100d * r.Height;
    private static SolidColorBrush BrushFrom(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
    private static SolidColorBrush Ink(Color c) => new(c);
    private void Label(DrawingContext dc, string value, double x, double y, Brush brush, double size = 12)
    {
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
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
        var grid = new Pen(GridBrush, 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = r.Top + r.Height * i / 4;
            dc.DrawLine(grid, new Point(r.Left, y), new Point(r.Right, y));
            Label(dc, $"{100 - 25 * i}%", 1, y - 8, TextBrush);
        }
        bool calendar = _end - _start >= TimeSpan.FromDays(7) && _viewEnd - _viewStart >= TimeSpan.FromDays(1);
        if (calendar)
        {
            var local = _viewStart.ToLocalTime().Date.AddDays(1);
            while (new DateTimeOffset(local) < _viewEnd)
            {
                var time = new DateTimeOffset(local);
                double x = X(time, r);
                dc.DrawLine(grid, new Point(x, r.Top), new Point(x, r.Bottom));
                string label = local.ToString("dd.MM", CultureInfo.InvariantCulture);
                Label(dc, label, Math.Clamp(x - 16, 0, Math.Max(0, ActualWidth - 40)), r.Bottom + 8, TextBrush);
                local = local.AddDays(1);
            }
        }
        else
        {
            int ticks = r.Width < 430 ? 3 : 5;
            for (int i = 0; i <= ticks; i++)
            {
                double x = r.Left + r.Width * i / ticks;
                dc.DrawLine(grid, new Point(x, r.Top), new Point(x, r.Bottom));
                var time = _viewStart + TimeSpan.FromTicks((long)((_viewEnd - _viewStart).Ticks * (double)i / ticks));
                string label = time.ToLocalTime().ToString((_viewEnd - _viewStart).TotalHours > 24 ? "dd.MM HH:mm" : "HH:mm");
                double half = label.Length * 3.2;
                Label(dc, label, Math.Clamp(x - half, 0, Math.Max(0, ActualWidth - half * 2)), r.Bottom + 8, TextBrush);
            }
        }
        if (_showWeekly) DrawSeries(dc, _weekly, WeeklyColor, r);
        if (_showFive) DrawSeries(dc, _five, FiveHourColor, r);
        var labels = new List<(Observation Point, Color Color)>();
        if (_showWeekly && LastVisible(_weekly) is { } week) labels.Add((week, WeeklyColor));
        if (_showFive && LastVisible(_five) is { } five) labels.Add((five, FiveHourColor));
        labels.Sort((a, b) => b.Point.Remaining.CompareTo(a.Point.Remaining));
        Rect? previousLabel = null;
        foreach (var (point, color) in labels)
        {
            double y = Y(point.Remaining, r);
            double labelX = Math.Min(X(point.At, r) + 6, ActualWidth - 54);
            double labelY = Math.Clamp(y - 10, r.Top - 10, r.Bottom - 10);
            var label = new Rect(labelX, labelY, 52, 20);
            if (previousLabel is { } previous)
            {
                previous.Inflate(2, 2);
                if (previous.IntersectsWith(label))
                {
                    double above = previous.Top - label.Height;
                    double below = previous.Bottom;
                    label.Y = above >= r.Top - 10 ? above : below;
                }
            }
            previousLabel = label;
            var ink = Ink(color);
            dc.DrawEllipse(ink, null, new Point(X(point.At, r), y), 3.5, 3.5);
            dc.DrawRoundedRectangle(PanelBrush, new Pen(ink, 1), label, 5, 5);
            Label(dc, $"{point.Remaining}%", label.X + 5, label.Y + 1, ink, 13);
        }
    }

    private Observation? LastVisible(Observation[] points) =>
        points.LastOrDefault(p => p.At >= _viewStart && p.At <= _viewEnd);

    private void DrawSeries(DrawingContext dc, Observation[] points, Color color, Rect r)
    {
        if (points.Length == 0) return;
        var ink = Ink(color);
        var muted = Ink(Color.FromRgb((byte)(color.R * .58 + 12), (byte)(color.G * .58 + 19), (byte)(color.B * .58 + 24)));
        const double thickness = 3;
        var pen = new Pen(ink, thickness) { LineJoin = PenLineJoin.Round };
        var mutedPen = new Pen(muted, thickness) { LineJoin = PenLineJoin.Round };
        var fill = new LinearGradientBrush(Color.FromArgb(24, color.R, color.G, color.B),
            Color.FromArgb(0, color.R, color.G, color.B), new Point(0, 0), new Point(0, 1));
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
        dc.PushClip(new RectangleGeometry(r));
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, mutedPen, gaps);
        dc.DrawGeometry(null, pen, normal);
        if (points.Length == 1) dc.DrawEllipse(ink, null, new Point(X(points[0].At, r), Y(points[0].Remaining, r)), 2, 2);
        foreach (var (left, right) in points.Zip(points.Skip(1)))
        {
            if (HistoryAnalysis.ObservedReset(left, right) is not { } reset || reset < _viewStart || reset > _viewEnd) continue;
            var dashed = new Pen(ink, 1.5) { DashStyle = DashStyles.Dash };
            double x = X(reset, r);
            dc.DrawLine(dashed, new Point(x, r.Top), new Point(x, r.Bottom));
        }
        dc.Pop();
    }

    private void HideTip() { _tip.IsOpen = false; _hover = null; }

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
                    lines.Add($"{name} · {(_russian ? "между замерами нет наблюдений" : "no observations between samples")}");
                    lines.Add($"{left.At.ToLocalTime():dd.MM HH:mm} — {right.At.ToLocalTime():dd.MM HH:mm}");
                    continue;
                }
            }
            Observation? nearest = index == 0 ? points[0] : index == points.Length ? points[^1] :
                target - points[index - 1].At <= points[index].At - target ? points[index - 1] : points[index];
            if (Math.Abs(X(nearest.At, r) - p.X) <= 10)
                lines.Add($"{name} · {nearest.Remaining}% · {nearest.At.ToLocalTime():dd.MM HH:mm}" +
                    (nearest.Reset is { } resetAt ? $"\n{(_russian ? "Сброс" : "Reset")}: {resetAt.ToLocalTime():dd.MM HH:mm}" : ""));
        }
        string content = string.Join("\n", lines);
        if (content.Length == 0) { HideTip(); return; }
        if (_hover == content) return;
        _hover = content;
        _tip.Content = new TextBlock { Text = content, Foreground = TextBrush };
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
}
