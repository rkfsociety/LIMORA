using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LIMORA.Services;

namespace LIMORA.Views;

public partial class HistoryLimitCard : UserControl
{
    private Observation? _last;
    private bool _ru;
    public HistoryLimitCard() => InitializeComponent();

    public void SetData(HistoryLimit limit, Observation? last, DateTimeOffset now, bool ru,
        string? periodStats = null, string? forecast = null, bool atRisk = false)
    {
        _last = last;
        _ru = ru;
        var color = limit == HistoryLimit.Weekly ? HistoryChart.WeeklyColor : HistoryChart.FiveHourColor;
        var accent = new SolidColorBrush(color);
        accent.Freeze();
        var badgeBg = new SolidColorBrush(Color.FromArgb(30, color.R, color.G, color.B));
        badgeBg.Freeze();
        var accentGradient = new LinearGradientBrush(
            Color.FromArgb(20, color.R, color.G, color.B),
            color,
            new Point(0, 0), new Point(1, 0));
        accentGradient.Freeze();

        AccentBar.Background = accentGradient;
        IconBadge.Background = badgeBg;
        Icon.Foreground = accent;
        Icon.Text = limit == HistoryLimit.Weekly ? "\uE787" : "\uE823";
        Heading.Text = limit == HistoryLimit.Weekly
            ? (ru ? "Недельный лимит" : "Weekly limit")
            : (ru ? "Лимит за 5 часов" : "5-hour limit");
        Ring.Color = color;
        Ring.Value = last?.Remaining;
        Ring.InvalidateVisual();
        Percent.Text = last is null ? "—" : $"{last.Remaining}%";
        SpentValue.Text = last is null ? "—" : $"{100 - last.Remaining}%";
        RingCaption.Text = ru ? "остаток" : "left";
        SpentLabel.Text = ru ? "Расход цикла" : "Cycle usage";
        ResetLabel.Text = ru ? "Сброс" : "Reset";
        ResetValue.Text = last?.Reset?.ToLocalTime().ToString("dd.MM HH:mm") ?? "—";
        PeriodStats.Text = periodStats ?? string.Empty;
        ForecastText.Text = forecast ?? string.Empty;
        ForecastText.Foreground = atRisk ? FreezeBrush(251, 191, 36) : FreezeBrush(141, 152, 173);
        UpdateClock(now);
    }

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public void UpdateClock(DateTimeOffset now)
    {
        bool stale = _last is not null && (now - _last.At > TimeSpan.FromMinutes(10) || _last.Reset <= now);
        string countdown = _last?.Reset is { } reset && reset > now
            ? (_ru ? "через " : "in ") + FormatDuration(reset - now, _ru) : "—";
        if (stale) countdown = (_ru ? "устарел · " : "stale · ") + countdown;
        Countdown.Text = countdown;
        StatusPill.Visibility = string.IsNullOrEmpty(countdown) || countdown == "—" ? Visibility.Collapsed : Visibility.Visible;
        Percent.Opacity = stale ? .6 : 1;
    }

    public static string FormatDuration(TimeSpan span, bool ru)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        int minutes = (int)Math.Ceiling(span.TotalMinutes);
        var units = new List<string>();
        if (minutes / 1440 > 0) units.Add($"{minutes / 1440} {(ru ? "д" : "d")}");
        if (minutes % 1440 / 60 > 0) units.Add($"{minutes % 1440 / 60} {(ru ? "ч" : "h")}");
        if (minutes % 60 > 0 || units.Count == 0) units.Add($"{minutes % 60} {(ru ? "м" : "m")}");
        return string.Join(" ", units);
    }
}

public sealed class HistoryRing : FrameworkElement
{
    private static readonly Color TrackBase = Color.FromRgb(38, 44, 62);
    private Color _color;
    private Pen? _trackPen;
    private Pen? _glowPen;
    private Pen? _inkPen;

    public Color Color
    {
        get => _color;
        set
        {
            if (_color == value && _inkPen is not null) return;
            _color = value;
            var track = new SolidColorBrush(TrackBase);
            track.Freeze();
            var glow = new SolidColorBrush(Color.FromArgb(40, value.R, value.G, value.B));
            glow.Freeze();
            var ink = new SolidColorBrush(value);
            ink.Freeze();
            _trackPen = new Pen(track, 6.5);
            _trackPen.Freeze();
            _glowPen = new Pen(glow, 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            _glowPen.Freeze();
            _inkPen = new Pen(ink, 6.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            _inkPen.Freeze();
        }
    }

    public int? Value { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (_trackPen is null || _inkPen is null || _glowPen is null) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double radius = Math.Max(0, Math.Min(ActualWidth, ActualHeight) / 2 - 6);
        dc.DrawEllipse(null, _trackPen, center, radius, radius);
        if (Value == 100)
        {
            dc.DrawEllipse(null, _glowPen, center, radius, radius);
            dc.DrawEllipse(null, _inkPen, center, radius, radius);
        }
        else if (Value is > 0 and < 100)
        {
            double angle = Value.Value * Math.PI * 2 / 100 - Math.PI / 2;
            var arc = new StreamGeometry();
            using (var ctx = arc.Open())
            {
                ctx.BeginFigure(new Point(center.X, center.Y - radius), false, false);
                ctx.ArcTo(new Point(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)),
                    new Size(radius, radius), 0, Value > 50, SweepDirection.Clockwise, true, false);
            }
            arc.Freeze();
            dc.DrawGeometry(null, _glowPen, arc);
            dc.DrawGeometry(null, _inkPen, arc);
        }
    }
}
