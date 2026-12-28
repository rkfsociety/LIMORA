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
    private static readonly Brush TextBrush = BrushFrom("#C0D4DF");
    private static readonly Brush PanelBrush = BrushFrom("#082330");
    private Observation[] _weekly = [], _five = [];
    private DateTimeOffset _start, _end;
    private bool _showWeekly = true, _showFive = true, _russian;
    private DateTimeOffset? _hover;
    private readonly ToolTip _tip;

    public HistoryChart()
    {
        _tip = new ToolTip { Placement = PlacementMode.Mouse, PlacementTarget = this, IsHitTestVisible = false,
            Background = PanelBrush, BorderBrush = GridBrush, Foreground = TextBrush };
    }

    public void SetData(Observation[] weekly, Observation[] five, DateTimeOffset start, DateTimeOffset end,
        bool showWeekly, bool showFive, bool russian)
    {
        _weekly = weekly;
        _five = five;
        _start = start;
        _end = end;
        _showWeekly = showWeekly;
        _showFive = showFive;
        _russian = russian;
        _hover = null;
        _tip.IsOpen = false;
        InvalidateVisual();
    }

    private Rect Plot => new(48, 25, Math.Max(0, ActualWidth - 111), Math.Max(0, ActualHeight - 65));
    private double X(DateTimeOffset t, Rect r) => r.Left + Math.Clamp((t - _start).TotalSeconds / (_end - _start).TotalSeconds, 0, 1) * r.Width;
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

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var r = Plot;
        if (r.Width < 30 || r.Height < 20 || _end <= _start) return;
        var grid = new Pen(GridBrush, 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = r.Top + r.Height * i / 4;
            dc.DrawLine(grid, new Point(r.Left, y), new Point(r.Right, y));
            Label(dc, $"{100 - 25 * i}%", 1, y - 8, TextBrush);
        }
        int ticks = r.Width < 430 ? 3 : 5;
        for (int i = 0; i <= ticks; i++)
        {
            double x = r.Left + r.Width * i / ticks;
            dc.DrawLine(grid, new Point(x, r.Top), new Point(x, r.Bottom));
            var time = _start + TimeSpan.FromTicks((long)((_end - _start).Ticks * (double)i / ticks));
            string label = time.ToLocalTime().ToString((_end - _start).TotalHours > 24 ? "dd.MM HH:mm" : "HH:mm");
            double half = label.Length * 3.2;
            Label(dc, label, Math.Clamp(x - half, 0, Math.Max(0, ActualWidth - half * 2)), r.Bottom + 8, TextBrush);
        }
        if (_showWeekly) DrawSeries(dc, _weekly, WeeklyColor, r, 3.6);
        if (_showFive) DrawSeries(dc, _five, FiveHourColor, r, 2);
        var labels = new List<(Observation Point, Color Color)>();
        if (_showWeekly && _weekly.Length > 0) labels.Add((_weekly[^1], WeeklyColor));
        if (_showFive && _five.Length > 0) labels.Add((_five[^1], FiveHourColor));
        labels.Sort((a, b) => b.Point.Remaining.CompareTo(a.Point.Remaining));
        double previousY = double.NegativeInfinity, previousX = double.NegativeInfinity;
        foreach (var (point, color) in labels)
        {
            double y = Math.Clamp(Y(point.Remaining, r), r.Top, r.Bottom);
            double labelX = Math.Min(X(point.At, r) + 6, ActualWidth - 54);
            double labelY = Math.Abs(labelX - previousX) < 52 ? Math.Max(y, previousY + 21) : y;
            if (labelY > r.Bottom + 8) labelY = r.Bottom + 8;
            previousY = labelY;
            previousX = labelX;
            var ink = Ink(color);
            dc.DrawEllipse(ink, null, new Point(X(point.At, r), y), 3.5, 3.5);
            dc.DrawRoundedRectangle(PanelBrush, new Pen(ink, 1), new Rect(labelX, labelY - 10, 52, 20), 5, 5);
            Label(dc, $"{point.Remaining}%", labelX + 5, labelY - 9, ink, 13);
        }
    }

    private void DrawSeries(DrawingContext dc, Observation[] points, Color color, Rect r, double thickness)
    {
        var ink = Ink(color);
        var pen = new Pen(ink, thickness) { LineJoin = PenLineJoin.Round };
        var fill = new LinearGradientBrush(Color.FromArgb(65, color.R, color.G, color.B),
            Color.FromArgb(0, color.R, color.G, color.B), new Point(0, 0), new Point(0, 1));
        dc.PushClip(new RectangleGeometry(r));
        int start = 0;
        for (int i = 1; i <= points.Length; i++)
        {
            if (i < points.Length && HistoryAnalysis.Connected(points[i - 1], points[i])) continue;
            if (i > start)
            {
                var line = new StreamGeometry();
                using (var ctx = line.Open())
                {
                    ctx.BeginFigure(new Point(X(points[start].At, r), Y(points[start].Remaining, r)), false, false);
                    for (int j = start + 1; j < i; j++)
                        ctx.LineTo(new Point(X(points[j].At, r), Y(points[j].Remaining, r)), true, false);
                }
                if (i - start > 1)
                {
                    var area = new StreamGeometry();
                    using (var ctx = area.Open())
                    {
                        ctx.BeginFigure(new Point(X(points[start].At, r), r.Bottom), true, true);
                        for (int j = start; j < i; j++)
                            ctx.LineTo(new Point(X(points[j].At, r), Y(points[j].Remaining, r)), true, false);
                        ctx.LineTo(new Point(X(points[i - 1].At, r), r.Bottom), true, false);
                    }
                    dc.DrawGeometry(fill, null, area);
                    dc.DrawGeometry(null, pen, line);
                }
                else dc.DrawEllipse(ink, null, new Point(X(points[start].At, r), Y(points[start].Remaining, r)), 2, 2);
            }
            if (i < points.Length && HistoryAnalysis.ObservedReset(points[i - 1], points[i]) is { } reset
                && reset >= _start && reset <= _end)
            {
                var dashed = new Pen(ink, 1.5) { DashStyle = DashStyles.Dash };
                double x = X(reset, r);
                dc.DrawLine(dashed, new Point(x, r.Top), new Point(x, r.Bottom));
            }
            start = i;
        }
        dc.Pop();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var r = Plot;
        var p = e.GetPosition(this);
        if (!r.Contains(p) || r.Width <= 0 || _end <= _start) { _tip.IsOpen = false; _hover = null; return; }
        var target = _start + TimeSpan.FromTicks((long)((p.X - r.Left) / r.Width * (_end - _start).Ticks));
        var week = Nearest(_weekly, target);
        var five = Nearest(_five, target);
        var nearest = week is null ? five : five is null || Math.Abs((week.At - target).Ticks) <= Math.Abs((five.At - target).Ticks) ? week : five;
        if (nearest is null || Math.Abs((nearest.At - target).TotalMinutes) > 5)
        { _tip.IsOpen = false; _hover = null; return; }
        if (_hover == nearest.At) return;
        _hover = nearest.At;
        string Value(Observation? match)
        {
            if (match is null || Math.Abs((match.At - nearest.At).TotalMinutes) > 5) return "—";
            return $"{match.Remaining}%" + (match.At == nearest.At ? "" : $" ({match.At.ToLocalTime():HH:mm})");
        }
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = nearest.At.ToLocalTime().ToString("dd.MM HH:mm:ss"), Foreground = TextBrush });
        content.Children.Add(new TextBlock { Text = $"{(_russian ? "Неделя" : "Weekly")}  {Value(Nearest(_weekly, nearest.At))}", Foreground = Ink(WeeklyColor) });
        content.Children.Add(new TextBlock { Text = $"{(_russian ? "5 часов" : "5 hours")}  {Value(Nearest(_five, nearest.At))}", Foreground = Ink(FiveHourColor) });
        _tip.Content = content;
        _tip.IsOpen = true;
    }

    private static Observation? Nearest(Observation[] points, DateTimeOffset target)
    {
        if (points.Length == 0) return null;
        int lo = 0, hi = points.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (points[mid].At < target) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return points[0];
        if (lo == points.Length) return points[^1];
        return target - points[lo - 1].At <= points[lo].At - target ? points[lo - 1] : points[lo];
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _tip.IsOpen = false;
        _hover = null;
    }
}
