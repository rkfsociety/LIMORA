using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using LIMORA.Models;
using LIMORA.Services;
using LIMORA.ViewModels;

namespace LIMORA.Views;

public partial class HistoryWindow : Window
{
    private readonly UsageHistory _history;
    private List<Observation> _data = [];
    private DateTimeOffset _now;
    private int _revision;
    private int Days => Range.SelectedIndex switch { 1 => 7, 2 => 30, _ => 1 };

    public HistoryWindow(UsageHistory history)
    {
        InitializeComponent();
        _history = history;
        Loaded += (_, _) => Reload();
        Range.SelectionChanged += (_, _) => Reload();
        Limit.SelectionChanged += (_, _) => Draw();
        Chart.SizeChanged += (_, _) => Draw();
    }

    public void Reload() => _ = ReloadAsync();

    public async Task ReloadAsync()
    {
        var revision = ++_revision;
        var now = DateTimeOffset.Now;
        var start = now.AddDays(-Days);
        var data = await Task.Run(() => _history.Read(start));
        if (revision != _revision || !IsVisible) return;
        _data = data;
        _now = now;
        var key = Limit.SelectedValue;
        Limit.ItemsSource = data.DistinctBy(o => o.Key).Select(o => new { o.Key, Name = LimitWindow.LocalizeName(o.Name) }).ToList();
        Limit.SelectedValue = key;
        if (Limit.SelectedIndex < 0 && data.Count > 0) Limit.SelectedIndex = 0;
        Draw();
    }

    private void Draw()
    {
        Chart.Children.Clear();
        var points = _data.Where(o => o.Key == Limit.SelectedValue as string).OrderBy(o => o.At).ToArray();
        Metrics.Visibility = Estimate.Visibility = GapNote.Visibility =
            points.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = points.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        WarningBadge.Visibility = Visibility.Collapsed;
        if (points.Length == 0)
        {
            Footer.Text = "История хранится только на этом устройстве.";
            return;
        }
        var last = points[^1];
        var spent = points.Zip(points.Skip(1)).Where(pair => pair.First.Reset == pair.Second.Reset)
            .Sum(pair => Math.Max(0, pair.First.Remaining - pair.Second.Remaining));
        RemainingValue.Text = $"{last.Remaining}%";
        SpentValue.Text = $"{spent} п. п.";
        ResetValue.Text = last.Reset is { } at ? $"{at.ToLocalTime():dd.MM  HH:mm}" : "—";
        var forecast = UsageHistory.Estimate(points, _now);
        if (_now - last.At > TimeSpan.FromMinutes(10))
            Estimate.Text = "Ожидание свежих данных.";
        else if (last.Remaining == 0)
        {
            Estimate.Visibility = Visibility.Collapsed;
            WarningBadge.Visibility = Visibility.Visible;
            WarningText.Text = "Лимит исчерпан";
        }
        else if (forecast is null)
            Estimate.Text = "Для прогноза нужны минимум 10 минут наблюдений и два снижения остатка.";
        else
        {
            var duration = OverlayViewModel.FormatRemaining(last.At + forecast.TimeLeft, _now);
            Estimate.Text = $"{forecast.PointsPerHour:F1} п. п./ч   ·   Хватит примерно на {duration}";
            if (forecast.AtRisk)
            {
                WarningBadge.Visibility = Visibility.Visible;
                WarningText.Text = "Лимит может закончиться до сброса";
            }
        }
        Footer.Text = $"Последний замер  {last.At.ToLocalTime():dd.MM HH:mm}";
        var width = Chart.ActualWidth - 70;
        var height = Chart.ActualHeight - 44;
        if (width <= 0 || height <= 0) return;
        void Add(UIElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            Chart.Children.Add(element);
        }
        void Label(string text, double x, double y) =>
            Add(new TextBlock { Text = text, FontSize = 12, Foreground = Footer.Foreground }, x, y);
        var start = _now.AddDays(-Days);
        for (int i = 0; i <= 4; i++)
        {
            var y = 10 + height * i / 4;
            Label($"{100 - 25 * i}%", 0, y - 9);
            Add(new Line { X2 = width, Stroke = Brushes.White, Opacity = .09 }, 46, y);
            Label(start.AddHours(6 * Days * i).ToLocalTime().ToString(Days == 1 ? "HH:mm" : "dd.MM"),
                27 + width * i / 4, height + 20);
        }
        var geometry = new StreamGeometry();
        Point endpoint = default;
        using (var context = geometry.Open())
        {
            Observation? previous = null;
            foreach (var sample in points)
            {
                var point = new Point(46 + width * (sample.At - start).TotalDays / Days, 10 + height * (100 - sample.Remaining) / 100);
                if (previous is null || previous.Reset != sample.Reset || sample.At - previous.At > TimeSpan.FromMinutes(10))
                {
                    context.BeginFigure(point, false, false);
                    context.LineTo(point + new Vector(0.5, 0), true, false);
                }
                else context.LineTo(point, true, false);
                endpoint = point;
                previous = sample;
            }
        }
        Add(new System.Windows.Shapes.Path { Data = geometry, Stroke = RemainingValue.Foreground, StrokeThickness = 2.5,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }, 0, 0);
        Add(new Ellipse { Width = 18, Height = 18, Fill = RemainingValue.Foreground, Opacity = .18 },
            endpoint.X - 9, endpoint.Y - 9);
        Add(new Ellipse { Width = 8, Height = 8, Fill = RemainingValue.Foreground },
            endpoint.X - 4, endpoint.Y - 4);
    }
}
