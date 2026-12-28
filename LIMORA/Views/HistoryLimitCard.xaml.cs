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

    public void SetData(HistoryLimit limit, Observation? last, DateTimeOffset now, bool ru)
    {
        _last = last;
        _ru = ru;
        var color = limit == HistoryLimit.Weekly ? HistoryChart.WeeklyColor : HistoryChart.FiveHourColor;
        var brush = new SolidColorBrush(color);
        Frame.BorderBrush = brush;
        Icon.Foreground = brush;
        Icon.Text = limit == HistoryLimit.Weekly ? "\uE787" : "\uE823";
        Heading.Text = limit == HistoryLimit.Weekly ? (ru ? "Недельный лимит" : "Weekly limit") : (ru ? "Лимит за 5 часов" : "5-hour limit");
        Ring.Color = color;
        Ring.Value = last?.Remaining;
        Ring.InvalidateVisual();
        Percent.Text = RemainingValue.Text = last is null ? "—" : $"{last.Remaining}%";
        SpentValue.Text = last is null ? "—" : $"{100 - last.Remaining}%";
        RingCaption.Text = ru ? "остаток" : "remaining";
        RemainingLabel.Text = ru ? "Остаток" : "Remaining";
        SpentLabel.Text = ru ? "Расход цикла" : "Cycle usage";
        ResetLabel.Text = ru ? "Сброс" : "Reset";
        ResetValue.Text = last?.Reset?.ToLocalTime().ToString("dd.MM HH:mm") ?? "—";
        UpdateClock(now);
    }

    public void UpdateClock(DateTimeOffset now)
    {
        bool stale = _last is not null && (now - _last.At > TimeSpan.FromMinutes(10) || _last.Reset <= now);
        string countdown = _last?.Reset is { } reset && reset > now
            ? (_ru ? "через " : "in ") + FormatDuration(reset - now) : "—";
        if (stale) countdown = (_ru ? "Устаревший замер · " : "Stale sample · ") + countdown;
        Countdown.Text = countdown;
        Percent.Opacity = RemainingValue.Opacity = stale ? .65 : 1;
    }

    internal static string FormatDuration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        int minutes = (int)Math.Ceiling(span.TotalMinutes);
        bool ru = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
        return minutes >= 1440 ? $"{minutes / 1440}{(ru ? "д" : "d")} {minutes % 1440 / 60}{(ru ? "ч" : "h")}"
            : $"{minutes / 60}{(ru ? "ч" : "h")} {minutes % 60:00}{(ru ? "м" : "m")}";
    }
}

public sealed class HistoryRing : FrameworkElement
{
    public Color Color { get; set; }
    public int? Value { get; set; }
    protected override void OnRender(DrawingContext dc)
    {
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double radius = Math.Max(0, Math.Min(ActualWidth, ActualHeight) / 2 - 4);
        var ink = new SolidColorBrush(Color);
        var track = new SolidColorBrush(System.Windows.Media.Color.FromArgb(55, Color.R, Color.G, Color.B));
        dc.DrawEllipse(null, new Pen(track, 6), center, radius, radius);
        if (Value == 100) dc.DrawEllipse(null, new Pen(ink, 6), center, radius, radius);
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
            dc.DrawGeometry(null, new Pen(ink, 6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
        }
    }
}
