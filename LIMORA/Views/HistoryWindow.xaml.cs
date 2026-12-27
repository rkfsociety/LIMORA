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
        ForecastPanel.Visibility = points.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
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
        RemainingProgress.Value = last.Remaining;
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
        const double left = 52;
        const double top = 32;
        var width = Chart.ActualWidth - left - 20;
        var height = Chart.ActualHeight - top - 34;
        if (width <= 0 || height <= 0) return;
        void Add(UIElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            Chart.Children.Add(element);
        }
        void Label(string text, double x, double y, double labelWidth, TextAlignment alignment) =>
            Add(new TextBlock { Text = text, FontSize = 14, Foreground = (Brush)FindResource("MutedText"),
                Width = labelWidth, TextAlignment = alignment }, x, y);
        var start = _now.AddDays(-Days);
        var end = _now;
        var reset = last.Reset;
        if (reset is { } futureReset && futureReset > _now && futureReset - _now <= TimeSpan.FromDays(Days) / 2)
            end = futureReset + TimeSpan.FromDays(Days * .04);
        var span = end - start;
        double X(DateTimeOffset at) => left + width * Math.Clamp((at - start).TotalSeconds / span.TotalSeconds, 0, 1);
        if (end > _now)
            Add(new Rectangle { Width = X(end) - X(_now), Height = height,
                Fill = new SolidColorBrush(Color.FromArgb(15, 99, 245, 190)) }, X(_now), top);
        var gridBrush = new SolidColorBrush(Color.FromRgb(45, 68, 87));
        for (int i = 0; i <= 4; i++)
        {
            var y = top + height * i / 4;
            Label($"{100 - 25 * i}%", 0, y - 9, 37, TextAlignment.Right);
            Add(new Line { X2 = width, Stroke = gridBrush, StrokeThickness = 1 }, left, y);
            var x = left + width * i / 4;
            Label(start.AddTicks(span.Ticks / 4 * i).ToLocalTime().ToString(Days == 1 ? "HH:mm" : "dd.MM"),
                Math.Clamp(x - 24, 0, Math.Max(0, Chart.ActualWidth - 48)), top + height + 7, 48, TextAlignment.Center);
        }

        Point Position(Observation sample) => new(
            X(sample.At),
            top + height * (100 - sample.Remaining) / 100);

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var lineContext = line.Open())
        using (var areaContext = area.Open())
        {
            var first = Position(points[0]);
            var endPoint = Position(points[^1]);
            lineContext.BeginFigure(first, false, false);
            areaContext.BeginFigure(new Point(first.X, top + height), true, true);
            areaContext.LineTo(first, true, false);
            foreach (var sample in points.Skip(1))
            {
                var point = Position(sample);
                lineContext.LineTo(point, true, false);
                areaContext.LineTo(point, true, false);
            }
            areaContext.LineTo(new Point(endPoint.X, top + height), true, false);
        }
        Add(new System.Windows.Shapes.Path { Data = area, Fill = new LinearGradientBrush(
            Color.FromArgb(65, 50, 222, 164), Color.FromArgb(0, 50, 222, 164), 90) }, 0, 0);
        Add(new System.Windows.Shapes.Path { Data = line, Stroke = RemainingValue.Foreground, StrokeThickness = 2.5,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }, 0, 0);
        if (reset is { } resetAt)
        {
            var inRange = resetAt >= start && resetAt <= end;
            var markerX = inRange ? X(resetAt) : resetAt > end ? left + width : left;
            var markerBrush = new SolidColorBrush(Color.FromRgb(133, 190, 218));
            if (inRange)
                Add(new Line { Y2 = height, Stroke = markerBrush, StrokeThickness = 1.5,
                    StrokeDashArray = new DoubleCollection { 3, 3 } }, markerX, top);
            var label = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(20, 45, 61)),
                BorderBrush = markerBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock { Text = $"Сброс · {resetAt.ToLocalTime():dd.MM HH:mm}" +
                    (inRange ? "" : resetAt > end ? " ↗" : " ↖"),
                    FontSize = 12, Foreground = markerBrush }
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Add(label, Math.Clamp(markerX - label.DesiredSize.Width / 2, left,
                Math.Max(left, left + width - label.DesiredSize.Width)), 1);
        }
        var endpoint = Position(last);
        Add(new Ellipse { Width = 18, Height = 18, Fill = RemainingValue.Foreground, Opacity = .18 },
            endpoint.X - 9, endpoint.Y - 9);
        Add(new Ellipse { Width = 8, Height = 8, Fill = RemainingValue.Foreground },
            endpoint.X - 4, endpoint.Y - 4);
        if (width > 220 && height > 80)
        {
            var value = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(12, 39, 43)),
                BorderBrush = RemainingValue.Foreground,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5, 1, 5, 1),
                Child = new TextBlock { Text = $"{last.Remaining}%", FontSize = 13,
                    FontWeight = FontWeights.SemiBold, Foreground = RemainingValue.Foreground }
            };
            Add(value, Math.Clamp(endpoint.X - 54, left, left + width - 54),
                endpoint.Y > top + 32 ? endpoint.Y - 30 : endpoint.Y + 10);
        }
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void ToggleMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
}
