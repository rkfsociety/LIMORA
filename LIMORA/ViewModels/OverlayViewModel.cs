using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using LIMORA.Models;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace LIMORA.ViewModels;

public sealed record Indicator(
    string Text,
    Brush Color,
    double Gap,
    bool Ring,
    DoubleCollection Dash,
    bool Bar = false,
    double BarWidth = 0,
    LimitSource? Source = null,
    bool ShowDivider = false,
    double IconSize = 14)
{
    public bool IsCodexIcon => Source == LimitSource.Codex;
    public bool IsAntigravityIcon => Source == LimitSource.Antigravity;
    public bool HasSourceIcon => Source is not null;
}

public sealed class OverlayViewModel : INotifyPropertyChanged
{
    private AppSettings _settings;
    private LimitSnapshot? _snapshot;
    private bool _codexOnline;
    private bool _calibrating;
    private string _text = "Codex / Antigravity недоступны";
    public LimitSnapshot? Snapshot => _snapshot;
    public bool Stale { get; private set; }
    public bool Expanded { get; private set; }
    public IReadOnlySet<string> Risks { get; set; } = new HashSet<string>();
    public List<Indicator> Items { get; private set; } = [];
    public bool TwoRows => _settings.TwoRows && Items.Count > 1;
    public System.Windows.CornerRadius Radius => new(_settings.Radius);
    public Brush Background => new SolidColorBrush(Parse(_settings.BackgroundColor)) { Opacity = _settings.BackgroundOpacity / 100d };
    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    public static string ColorFor(AppSettings settings, int percent) =>
        percent <= settings.CriticalThreshold ? settings.CriticalColor :
        percent <= settings.WarningThreshold ? settings.WarningColor : settings.NormalColor;

    private string _tooltip = "Ожидание запуска Codex Desktop или Antigravity.";

    public OverlayViewModel(AppSettings settings) => _settings = settings;

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Text { get => _text; private set => Set(ref _text, value); }
    public double OverlayFontSize => _settings.OverlayFontSize;
    public string Tooltip { get => _tooltip; private set => Set(ref _tooltip, value); }
    public bool IsCalibrating { get => _calibrating; set { if (Set(ref _calibrating, value)) OnPropertyChanged(nameof(CalibrationAccent)); } }
    public Brush CalibrationAccent => IsCalibrating ? new SolidColorBrush(Color.FromRgb(169, 124, 242)) : new SolidColorBrush(Color.FromArgb(102, 126, 126, 136));

    public void SetCodexOnline(bool online)
    {
        if (_codexOnline == online) return;
        _codexOnline = online;
        if (_snapshot is null) Rebuild();
        if (!online) Tooltip = "Codex Desktop и Antigravity недоступны.";
    }

    public void SetSnapshot(LimitSnapshot? snapshot)
    {
        Stale = snapshot is null && _snapshot is not null;
        if (snapshot is not null) _snapshot = snapshot;
        Rebuild();
    }

    public void Clear()
    {
        _snapshot = null;
        SetSnapshot(null);
    }

    public void Expand(bool enabled)
    {
        Expanded = enabled;
        Rebuild();
    }

    public void UpdateSettings(AppSettings settings)
    {
        _settings = settings;
        OnPropertyChanged(nameof(OverlayFontSize));
        OnPropertyChanged(nameof(Background));
        OnPropertyChanged(nameof(Radius));
        Rebuild();
    }
    public void RefreshCountdowns() => Rebuild();

    private void Rebuild()
    {
        if (_snapshot is null || _snapshot.Windows.Count == 0)
        {
            Text = _codexOnline ? "Лимиты недоступны" : "Codex недоступен";
            Items = [new(Text, Brushes.Silver, 0, false, [])];
            OnPropertyChanged(nameof(TwoRows));
            OnPropertyChanged(nameof(Items));
            Tooltip = _codexOnline ? "Приложение запущено, но данные о лимитах недоступны." : "Ожидание запуска Codex Desktop или Antigravity.";
            return;
        }

        var windows = _settings.SelectWindows(_snapshot);
        var mode = Expanded ? DisplayMode.Detailed : _settings.DisplayMode;
        var hasMultipleSources = windows.Select(w => w.Source).Distinct().Count() > 1;
        var iconSize = Math.Round(Math.Clamp(_settings.OverlayFontSize * 0.9, 12, 22));
        var twoRows = _settings.TwoRows && windows.Count > 1;
        var secondRow = twoRows ? (windows.Count + 1) / 2 : -1;
        var anyStale = Stale || windows.Any(w => w.IsStale);

        Items = [];
        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            var isRowStart = i == 0 || i == secondRow;
            var sourceChanged = i > 0 && w.Source != windows[i - 1].Source;
            var showIcon = i == 0 || sourceChanged || (twoRows && i == secondRow);
            var showDivider = !isRowStart && sourceChanged;
            var isStale = Stale || w.IsStale;

            var value = $"{w.RemainingPercent}%";
            var risk = !isStale && Risks.Contains(w.Key);
            var detailed = mode == DisplayMode.Detailed ||
                w.RemainingPercent <= _settings.WarningThreshold ||
                mode == DisplayMode.Adaptive && risk;
            if (detailed && (Expanded || _settings.ShowResetTime) && w.ResetsAt is { } reset)
            {
                var absolute = FormatResetTime(reset, w.DurationMinutes);
                var time = (Expanded ? ResetFormat.Both : _settings.ResetFormat) switch
                {
                    ResetFormat.Countdown => FormatRemaining(reset),
                    ResetFormat.Both => $"{absolute} ({FormatRemaining(reset)})",
                    _ => absolute
                };
                value += $" · {time}";
            }
            if (Expanded || _settings.LimitOrder.Count > 0 || w.Source == LimitSource.Antigravity)
                value = $"{w.DisplayName}  {value}";
            if (risk) value += " ⚡";
            var color = isStale ? Brushes.Silver : new SolidColorBrush(Parse(ColorFor(_settings, w.RemainingPercent)));
            var gap = isRowStart ? 0 : (sourceChanged ? Math.Max(10, _settings.Spacing) : _settings.Spacing);
            // A 20 DIP ellipse with a 2.5 DIP stroke has a centreline length of 7π stroke widths.
            Items.Add(new(value, color, gap, mode == DisplayMode.Rings,
                [7 * Math.PI * w.RemainingPercent / 100, 24], mode == DisplayMode.Bars, w.RemainingPercent * .68,
                showIcon ? w.Source : null, showDivider, iconSize));
        }
        if (Stale) Items.Add(new($"Данные устарели · {_snapshot.UpdatedAt.ToLocalTime():dd.MM HH:mm}", Brushes.Silver, 12, false, []));
        else if (anyStale && hasMultipleSources)
        {
            // Individual stale items are already shown in silver; keep tooltip informative.
        }
        if (TwoRows && secondRow > 0 && secondRow < Items.Count)
            Items[secondRow] = Items[secondRow] with { Gap = 0, ShowDivider = false };
        OnPropertyChanged(nameof(TwoRows));
        Text = string.Join("  ·  ", Items.Select(i => i.Text));
        OnPropertyChanged(nameof(Items));
        var plan = string.IsNullOrWhiteSpace(_snapshot.PlanType) ? "" : $"Тариф: {_snapshot.PlanType}. ";
        Tooltip = plan + string.Join("; ", windows.Select(window =>
        {
            var sourceLabel = window.Source == LimitSource.Antigravity ? "Antigravity" : "Codex";
            var staleSuffix = (Stale || window.IsStale) ? " (устарели)" : "";
            var resetSuffix = window.ResetsAt is { } reset ? $", сброс в {FormatResetTime(reset, window.DurationMinutes)}" : "";
            return $"{sourceLabel} {window.DisplayName}: осталось {window.RemainingPercent}%{resetSuffix}{staleSuffix}";
        }));
        if (_snapshot.ResetCreditsAvailable is int credits)
            Tooltip += $". Доступно сбросов: {credits}.";
        if (_snapshot.OrdinaryUsageAllowed is false)
            Tooltip += " Обычный режим использования временно недоступен.";
        if (_snapshot.SpendControlReached is true)
            Tooltip += " Достигнут лимит расходов.";
        if (_snapshot.RateLimitReachedType is { } reached)
            Tooltip += $" Состояние лимита: {reached}.";
    }

    public static string FormatRemaining(DateTimeOffset resetAt, DateTimeOffset? now = null)
    {
        var remaining = resetAt - (now ?? DateTimeOffset.Now);
        if (remaining <= TimeSpan.Zero) return "сейчас";
        if (remaining.TotalDays >= 1) return $"{(int)remaining.TotalDays} д {remaining.Hours} ч";
        if (remaining.TotalHours >= 1) return $"{(int)remaining.TotalHours} ч {remaining.Minutes:D2} мин";
        return $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} мин";
    }

    public static string FormatResetTime(DateTimeOffset resetAt, long? durationMinutes) =>
        resetAt.ToLocalTime().ToString(durationMinutes == 300 ? "HH:mm" : "dd.MM HH:mm");

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
