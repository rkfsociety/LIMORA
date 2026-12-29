using System.Globalization;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using LIMORA.Infrastructure;
using LIMORA.Models;
using LIMORA.Services;

namespace LIMORA.Views;

public partial class HistoryWindow : Window
{
    private readonly UsageHistory _history;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly bool _ru = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
    private readonly System.Windows.Threading.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(15) };
    private List<Observation> _data = [];
    private DateTimeOffset? _readThrough;
    private LimitSnapshot? _snapshot;
    private LimitIcon _provider = LimitIcon.Codex;
    private int _revision;

    public HistoryWindow(UsageHistory history, AppSettings settings, Action save, LimitSnapshot? snapshot)
    {
        InitializeComponent();
        _history = history;
        _settings = settings;
        _save = save;
        _snapshot = snapshot;
        Title = _ru ? "LIMORA · История расхода" : "LIMORA · Usage history";
        TitleText.Text = _ru ? "История расхода" : "Usage history";
        Hours5.Content = _ru ? "5 ч" : "5h";
        Hours24.Content = _ru ? "24 ч" : "24h";
        Days7.Content = _ru ? "7 д" : "7d";
        WeeklyLegendText.Text = _ru ? "Неделя" : "Weekly";
        FiveLegendText.Text = _ru ? "5 часов" : "5 hours";
        SetProviderButtons();
        SetPeriodButtons();
        StateChanged += (_, _) => UpdateFrameForState();
        Loaded += (_, _) => { _clock.Start(); Reload(_snapshot); };
        _clock.Tick += (_, _) =>
        {
            var now = DateTimeOffset.Now;
            WeeklyCard.UpdateClock(now);
            FiveCard.UpdateClock(now);
        };
        Closed += (_, _) => { _clock.Stop(); _revision++; };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowsNative.ApplyModernWindowFrame(new WindowInteropHelper(this).Handle);
        UpdateFrameForState();
    }

    private void UpdateFrameForState()
    {
        if (WindowState == WindowState.Maximized)
        {
            RootFrame.CornerRadius = new CornerRadius(0);
            RootFrame.BorderThickness = new Thickness(0);
            RootFrame.Margin = new Thickness(7);
        }
        else
        {
            RootFrame.CornerRadius = new CornerRadius(8);
            RootFrame.BorderThickness = new Thickness(1);
            RootFrame.Margin = new Thickness(0);
        }
    }

    public void Reload(LimitSnapshot? snapshot)
    {
        _snapshot = snapshot;
        _ = ReloadAsync();
    }

    public async Task ReloadAsync()
    {
        int revision = ++_revision;
        var now = DateTimeOffset.Now;
        var from = _readThrough?.AddMinutes(-1) ?? now.AddDays(-7);
        var incoming = await Task.Run(() => _history.Read(from));
        if (revision != _revision || !IsVisible) return;
        _data = _data.Concat(incoming).Where(o => o.At >= now.AddDays(-7) && o.At <= now)
            .DistinctBy(o => (o.Key, o.At)).OrderBy(o => o.At).ToList();
        _readThrough = now;
        RenderData(now);
    }

    private string ProviderTitle => _provider switch
    {
        LimitIcon.Gemini => "Gemini",
        LimitIcon.Claude => "Claude / GPT",
        _ => "Codex"
    };

    private void SetProviderButtons()
    {
        ProviderCodex.IsChecked = _provider == LimitIcon.Codex;
        ProviderGemini.IsChecked = _provider == LimitIcon.Gemini;
        ProviderClaude.IsChecked = _provider == LimitIcon.Claude;
    }

    private void ChangeProvider(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string value } || !Enum.TryParse<LimitIcon>(value, out var provider))
            return;
        _provider = provider;
        SetProviderButtons();
        RenderData(DateTimeOffset.Now);
    }

    private void RenderData(DateTimeOffset now)
    {
        var start = now.AddHours(-_settings.HistoryHours);
        string? weeklyKey = HistoryAnalysis.SelectKey(HistoryLimit.Weekly, _snapshot, _data, _provider);
        string? fiveKey = HistoryAnalysis.SelectKey(HistoryLimit.FiveHour, _snapshot, _data, _provider);
        var weeklyAll = _data.Where(o => o.Key == weeklyKey).ToArray();
        var fiveAll = _data.Where(o => o.Key == fiveKey).ToArray();
        var weekly = weeklyAll.Where(o => o.At >= start && o.At <= now).ToArray();
        var five = fiveAll.Where(o => o.At >= start && o.At <= now).ToArray();

        var (weeklyStats, weeklyForecast, weeklyRisk) = FormatAnalytics(weekly, weeklyAll, start, now);
        var (fiveStats, fiveForecast, fiveRisk) = FormatAnalytics(five, fiveAll, start, now);

        WeeklyCard.SetData(HistoryLimit.Weekly, weeklyAll.LastOrDefault(), now, _ru, weeklyStats, weeklyForecast, weeklyRisk);
        FiveCard.SetData(HistoryLimit.FiveHour, fiveAll.LastOrDefault(), now, _ru, fiveStats, fiveForecast, fiveRisk);

        ChartTitle.Text = (_ru ? "Остаток лимитов · " : "Remaining limits · ") + ProviderTitle;
        var periodText = _settings.HistoryHours switch
        {
            5 => _ru ? "последние 5 часов" : "last 5 hours",
            168 => _ru ? "последние 7 дней" : "last 7 days",
            _ => _ru ? "последние 24 часа" : "last 24 hours"
        };
        Subtitle.Text = _ru
            ? $"График остатка и расхода за {periodText}"
            : $"Remaining quota and usage over {periodText}";

        var last = weeklyAll.Concat(fiveAll).OrderByDescending(o => o.At).FirstOrDefault();
        Footer.Text = last is null
            ? (_ru ? $"Нет замеров для {ProviderTitle}. Дождитесь обновления лимитов для сбора истории."
                : $"No samples for {ProviderTitle}. Wait for limit updates to collect history.")
            : (_ru ? "Последний замер: " : "Last sample: ") + last.At.ToLocalTime().ToString("dd.MM HH:mm")
            + (_ru ? "  ·  Пунктир — сбросы  ·  Колесо — масштаб  ·  Перетаскивание — сдвиг  ·  Двойной щелчок — сброс"
                : "  ·  Dashes mark resets  ·  Scroll to zoom  ·  Drag to pan  ·  Double-click to reset");
        Chart.SetData(weeklyAll, fiveAll, start, now, WeeklyLegend.IsChecked == true, FiveLegend.IsChecked == true, _ru);
    }

    private (string Stats, string Forecast, bool AtRisk) FormatAnalytics(
        Observation[] selected, Observation[] all, DateTimeOffset start, DateTimeOffset now)
    {
        var result = HistoryAnalysis.Analyze(selected, start, now);
        var stats = (_ru ? "Мин. " : "Min. ") + (result.Minimum is { } min ? $"{min}%" : "—")
            + "  ·  " + (_ru ? "Расход за период " : "Period usage ") + (result.Last is null ? "—" : $"{result.Spent}%");
        var estimate = UsageHistory.Estimate(all, now);
        var last = all.LastOrDefault();
        var atRisk = estimate?.AtRisk == true;
        var forecast = last?.Remaining == 0 ? (_ru ? "Лимит исчерпан" : "Limit exhausted") :
            estimate is null || last is null
                ? (_ru ? "Для прогноза нужны 10 мин и 2 снижения" : "Forecast needs 10 min and 2 drops")
                : last.Reset is not null && !atRisk
                    ? (_ru ? "По прогнозу хватит до сброса" : "Expected to last until reset")
                    : (_ru ? "⚡ Прогноз: " : "⚡ Forecast: ") + (last.At + estimate.TimeLeft).ToLocalTime().ToString("dd.MM HH:mm")
                        + (atRisk ? (_ru ? " · до сброса" : " · before reset") : "");
        return (stats, forecast, atRisk);
    }

    private void SetPeriodButtons()
    {
        Hours5.IsChecked = _settings.HistoryHours == 5;
        Hours24.IsChecked = _settings.HistoryHours == 24;
        Days7.IsChecked = _settings.HistoryHours == 168;
    }

    private void ChangePeriod(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string value } || !int.TryParse(value, out int hours)) return;
        _settings.HistoryHours = hours;
        SetPeriodButtons();
        _save();
        RenderData(DateTimeOffset.Now);
    }

    private void ToggleLegend(object sender, RoutedEventArgs e) => RenderData(DateTimeOffset.Now);
    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeWindow(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
}
