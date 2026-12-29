using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using LIMORA.Models;
using LIMORA.ViewModels;
using LIMORA.Services.Settings;
using System.Windows.Controls;
using System.Windows.Media;

namespace LIMORA.Views;

public partial class SettingsWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    private readonly AppSettings _settings;
    private bool _manualOffsetsInitialized;
    private string? _initialState;
    private readonly bool _ru = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
    private string Tr(string ru, string en) => _ru ? ru : en;

    private readonly OverlayViewModel _preview;
    private readonly List<(string Key, CheckBox Box)> _choices = [];

    public SettingsWindow(AppSettings settings, LimitSnapshot? snapshot = null)
    {
        InitializeComponent();
        _settings = SettingsSerialization.Deserialize(SettingsSerialization.Serialize(settings));
        _preview = new OverlayViewModel(_settings);
        Preview.DataContext = _preview;
        var now = DateTimeOffset.Now;
        var sample = snapshot ?? new LimitSnapshot([
            new("5h", 82, now.AddMinutes(95), 300) { Key = "codex/primary/300" },
            new("Week", 18, now.AddDays(3), 10080) { Key = "codex/secondary/10080" }
        ], null, null, null, null, null, now);
        _preview.SetSnapshot(sample);
        FormatBox.ItemsSource = Enum.GetValues<ResetFormat>().Select(value => new { Value = value, Title = value.Title() });
        FormatBox.SelectedValue = settings.ResetFormat;
        NormalBox.Text = settings.NormalColor;
        WarningBox.Text = settings.WarningColor;
        CriticalBox.Text = settings.CriticalColor;
        BackgroundBox.Text = settings.BackgroundColor;
        OpacitySlider.Value = settings.BackgroundOpacity;
        RadiusSlider.Value = settings.Radius;
        SpacingSlider.Value = settings.Spacing;
        AlertsBox.IsChecked = settings.Notifications;
        UpdatesBox.IsChecked = settings.AutoUpdate;
        AdaptiveBox.IsChecked = settings.AdaptiveRefresh;
        ShortcutBox.IsChecked = settings.DetailShortcut;
        DefaultLimitsBox.IsChecked = settings.LimitOrder.Count == 0;
        foreach (var key in settings.LimitOrder.Concat(sample.Available.Select(w => w.Key)).Distinct())
        {
            var window = sample.Available.FirstOrDefault(w => w.Key == key);
            var label = window is null
                ? $"{key} (недоступен)"
                : $"{(window.Source == LimitSource.Antigravity ? "Antigravity" : "Codex")} · {window.DisplayName}";
            var box = new CheckBox
            {
                Content = label,
                IsChecked = settings.LimitOrder.Count == 0 ? sample.Windows.Any(w => w.Key == key) : settings.LimitOrder.Contains(key),
                ToolTip = key
            };
            _choices.Add((key, box));
        }
        RenderChoices();
        _manualOffsetsInitialized = !_settings.AutomaticPosition;
        DisplayModeBox.ItemsSource = Enum.GetValues<DisplayMode>().Select(value => new { Value = value, Title = value.Title() });
        DisplayModeBox.SelectedValue = _settings.DisplayMode;
        AutomaticPositionRadio.IsChecked = _settings.AutomaticPosition;
        AllowMoveBox.IsChecked = _settings.AllowMove;
        LeftPositionRadio.IsChecked = !_settings.AutomaticPosition && _settings.Anchor == OverlayAnchor.BottomLeft;
        RightPositionRadio.IsChecked = !_settings.AutomaticPosition && _settings.Anchor == OverlayAnchor.BottomRight;
        ShowOverlayBox.IsChecked = _settings.ShowOverlay;
        ShowResetTimeBox.IsChecked = _settings.ShowResetTime;
        TwoRowsBox.IsChecked = _settings.TwoRows;
        OverlayFontSizeSlider.Value = _settings.OverlayFontSize;
        OffsetXBox.Text = _settings.OffsetX.ToString(CultureInfo.InvariantCulture);
        OffsetYBox.Text = _settings.OffsetY.ToString(CultureInfo.InvariantCulture);
        RefreshIntervalBox.Text = _settings.RefreshIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        WarningThresholdBox.Text = _settings.WarningThreshold.ToString(CultureInfo.InvariantCulture);
        CriticalThresholdBox.Text = _settings.CriticalThreshold.ToString(CultureInfo.InvariantCulture);
        StartWithWindowsBox.IsChecked = _settings.StartWithWindows;
        AutomaticPositionRadio.Checked += (_, _) => SetManualFieldsEnabled(false);
        LeftPositionRadio.Checked += (_, _) => SetManualFieldsEnabled(true);
        RightPositionRadio.Checked += (_, _) => SetManualFieldsEnabled(true);
        AutomaticPositionRadio.Unchecked += (_, _) => SetManualFieldsEnabled(true);
        SetManualFieldsEnabled(!_settings.AutomaticPosition);
        GeneralButton.IsEnabled = false;
        AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdatePreview()));
        AddHandler(ComboBox.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => UpdatePreview()));
        AddHandler(Slider.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((_, _) => UpdatePreview()));
        AddHandler(CheckBox.CheckedEvent, new RoutedEventHandler((_, _) => UpdatePreview()));
        AddHandler(CheckBox.UncheckedEvent, new RoutedEventHandler((_, _) => UpdatePreview()));
        AddHandler(RadioButton.CheckedEvent, new RoutedEventHandler((_, _) => UpdatePreview()));
        VersionText.Text = "LIMORA v" + (typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "1.1.12");
        if (!_ru) Localize(this);
        UpdatePreview();
        _initialState = State();
        DirtyText.Visibility = Visibility.Collapsed;
    }

    private string State() => string.Join("|", new object?[] {
        DisplayModeBox.SelectedValue, FormatBox.SelectedValue, OverlayFontSizeSlider.Value,
        ShowOverlayBox.IsChecked, TwoRowsBox.IsChecked, ShowResetTimeBox.IsChecked,
        AutomaticPositionRadio.IsChecked, AllowMoveBox.IsChecked, LeftPositionRadio.IsChecked, RightPositionRadio.IsChecked,
        OffsetXBox.Text, OffsetYBox.Text, RefreshIntervalBox.Text, WarningThresholdBox.Text, CriticalThresholdBox.Text,
        StartWithWindowsBox.IsChecked, AdaptiveBox.IsChecked, AlertsBox.IsChecked, ShortcutBox.IsChecked,
        UpdatesBox.IsChecked, DefaultLimitsBox.IsChecked, NormalBox.Text, WarningBox.Text, CriticalBox.Text,
        BackgroundBox.Text, OpacitySlider.Value, RadiusSlider.Value, SpacingSlider.Value,
        string.Join(",", _choices.Select(c => c.Key + ":" + c.Box.IsChecked))
    });

    private static void Localize(DependencyObject root)
    {
        var translations = new Dictionary<string, string> {
            ["◆  Настройки"] = "◆  Settings", ["Параметры приложения и лимитов"] = "Application and limit settings",
            ["Основные"] = "General", ["Оформление и лимиты"] = "Appearance and limits",
            ["Предпросмотр оверлея"] = "Overlay preview", ["▣  Отображение"] = "▣  Display",
            ["Режим"] = "Mode", ["Размер текста (DIP)"] = "Text size (DIP)",
            ["Показывать оверлей рядом с Codex / Antigravity"] = "Show overlay near Codex / Antigravity",
            ["Лимиты в две строки"] = "Limits in two rows",
            ["Время сброса при низком остатке и в подробном режиме"] = "Reset time for low balances and in detailed mode",
            ["⌖  Положение окна"] = "⌖  Window position",
            ["Разрешить перемещение мышью (позиция сохраняется)"] = "Allow dragging with mouse (position is saved)",
            ["Авто к полю ввода"] = "Auto near input", ["Слева"] = "Left", ["Справа"] = "Right", ["Смещение (DIP)"] = "Offset (DIP)",
            ["При включённом перемещении перетащите панель мышью — новое место сохранится автоматически для каждого окна, монитора и размера."] = "When moving is enabled, drag the panel with the mouse; its position is saved automatically per app, monitor, and window size.",
            ["◇  Лимиты"] = "◇  Limits", ["Опрос лимитов (30–300 с)"] = "Limit polling (30–300 s)",
            ["Предупреждение (%)"] = "Warning (%)", ["Критический порог (%)"] = "Critical threshold (%)",
            ["▷  Запуск и фоновые задачи"] = "▷  Startup and background tasks",
            ["Отслеживать Codex и Antigravity при входе в Windows"] = "Track Codex and Antigravity at Windows sign-in",
            ["Учитывать активность и сбросы при опросе"] = "Adjust polling for activity and resets",
            ["Уведомлять о расходе и восстановлении лимитов"] = "Notify about usage and recovery",
            ["Ctrl + Alt + L — подробности на 8 секунд"] = "Ctrl + Alt + L — details for 8 seconds",
            ["Автообновление с перезапуском"] = "Auto-update and restart",
            ["Проверять новые версии каждые 5 минут"] = "Check for updates every 5 minutes",
            ["Оформление"] = "Appearance", ["Время сброса"] = "Reset time", ["Цвета   ·   #RRGGBB"] = "Colors   ·   #RRGGBB",
            ["Норма"] = "Normal", ["Критический"] = "Critical", ["Фон"] = "Background",
            ["Непрозрачность (%)"] = "Opacity (%)", ["Скругление углов"] = "Corner radius", ["Интервал"] = "Spacing",
            ["Видимые лимиты"] = "Visible limits",
            ["Выбирать доступные лимиты автоматически"] = "Select available limits automatically",
            ["Отключите автовыбор, чтобы отметить лимиты и изменить их порядок. При ручном выборе видны названия."] = "Disable automatic selection to choose and reorder limits. Names appear for manual selection.",
            ["Отмена"] = "Cancel", ["Сохранить"] = "Save",
            ["  •  Есть несохранённые изменения"] = "  •  Unsaved changes"
        };
        void Visit(DependencyObject item)
        {
            if (item is TextBlock t && translations.TryGetValue(t.Text, out var text)) t.Text = text;
            if (item is ContentControl c && c.Content is string content && translations.TryGetValue(content, out var translated)) c.Content = translated;
            foreach (var child in LogicalTreeHelper.GetChildren(item).OfType<DependencyObject>().ToArray()) Visit(child);
        }
        Visit(root);
    }

    private void OnGeneral(object sender, RoutedEventArgs e) => SetPage(false);
    private void OnStyle(object sender, RoutedEventArgs e) => SetPage(true);

    private void SetPage(bool style)
    {
        GeneralButton.IsEnabled = style;
        StyleButton.IsEnabled = !style;
        GeneralPage.Visibility = style ? Visibility.Collapsed : Visibility.Visible;
        Appearance.Visibility = style ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderChoices()
    {
        LimitRows.Children.Clear();
        for (int i = 0; i < _choices.Count; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var index = i;
            foreach (var direction in new[] { 1, -1 })
            {
                var button = new Button { Content = direction == 1 ? "↓" : "↑", Width = 40, MinWidth = 40, Padding = new Thickness(0), FontSize = 17, Margin = new Thickness(4,0,0,0),
                    IsEnabled = index + direction >= 0 && index + direction < _choices.Count };
                DockPanel.SetDock(button, Dock.Right);
                button.Click += (_, _) =>
                {
                    var next = index + direction;
                    (_choices[index], _choices[next]) = (_choices[next], _choices[index]);
                    foreach (DockPanel old in LimitRows.Children) old.Children.Clear();
                    RenderChoices();
                    UpdatePreview();
                };
                row.Children.Add(button);
            }
            row.Children.Add(_choices[i].Box);
            LimitRows.Children.Add(row);
        }
    }

    private bool UpdatePreview()
    {
        if (_initialState is not null) DirtyText.Visibility = State() == _initialState ? Visibility.Collapsed : Visibility.Visible;
        LimitRows.IsEnabled = DefaultLimitsBox.IsChecked != true;
        _settings.LimitOrder = LimitRows.IsEnabled ? _choices.Where(c => c.Box.IsChecked == true).Select(c => c.Key).ToList() : [];
        if (new[] { NormalBox, WarningBox, CriticalBox, BackgroundBox }.Any(box => !AppSettings.ValidColor(box.Text)))
            return false;
        _settings.NormalColor = NormalBox.Text;
        _settings.WarningColor = WarningBox.Text;
        _settings.CriticalColor = CriticalBox.Text;
        _settings.BackgroundColor = BackgroundBox.Text;
        _settings.BackgroundOpacity = (int)OpacitySlider.Value;
        _settings.Radius = (int)RadiusSlider.Value;
        _settings.Spacing = (int)SpacingSlider.Value;
        _settings.ResetFormat = (ResetFormat)FormatBox.SelectedValue;
        _settings.DisplayMode = (DisplayMode)DisplayModeBox.SelectedValue;
        _settings.ShowResetTime = ShowResetTimeBox.IsChecked == true;
        _settings.TwoRows = TwoRowsBox.IsChecked == true;
        _settings.OverlayFontSize = OverlayFontSizeSlider.Value;
        if (int.TryParse(WarningThresholdBox.Text, out var warning)) _settings.WarningThreshold = warning;
        if (int.TryParse(CriticalThresholdBox.Text, out var critical)) _settings.CriticalThreshold = critical;
        _preview.UpdateSettings(_settings);
        return true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTitleBarTheme();
    }

    public event Action<AppSettings>? SettingsSaved;

    private void OnOverlayFontSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayFontSizeValue is not null)
            OverlayFontSizeValue.Text = Math.Round(e.NewValue).ToString(CultureInfo.InvariantCulture);
    }

    private void SetManualFieldsEnabled(bool enabled)
    {
        if (enabled && !_manualOffsetsInitialized)
        {
            OffsetXBox.Text = "0";
            OffsetYBox.Text = "0";
            _manualOffsetsInitialized = true;
        }
        AllowMoveBox.IsEnabled = enabled;
        OffsetXBox.IsEnabled = enabled;
        OffsetYBox.IsEnabled = enabled;
    }

    private void ApplyTitleBarTheme()
    {
        var handle = new WindowInteropHelper(this).Handle;
        SetDwmAttribute(handle, DwmwaUseImmersiveDarkMode, 1);
        SetDwmAttribute(handle, DwmwaCaptionColor, ToColorRef(0x05, 0x17, 0x21));
        SetDwmAttribute(handle, DwmwaTextColor, ToColorRef(0xF1, 0xF2, 0xF4));
        SetDwmAttribute(handle, DwmwaBorderColor, ToColorRef(0x35, 0x38, 0x40));
    }

    private static int ToColorRef(byte red, byte green, byte blue) =>
        red | (green << 8) | (blue << 16);

    private static void SetDwmAttribute(nint handle, int attribute, int value)
    {
        var result = DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
        if (result < 0)
            Debug.WriteLine($"DwmSetWindowAttribute({attribute}) failed with HRESULT 0x{result:X8}.");
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(OffsetXBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var offsetX) ||
            !double.TryParse(OffsetYBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var offsetY) ||
            !int.TryParse(RefreshIntervalBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var refresh) ||
            !int.TryParse(WarningThresholdBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var warning) ||
            !int.TryParse(CriticalThresholdBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var critical))
        {
            StatusText.Text = "Введите числа. Дробную часть можно отделить запятой или точкой.";
            return;
        }
        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY))
        {
            StatusText.Text = "Укажите конечные значения смещения.";
            return;
        }
        if (refresh is < 30 or > 300 || warning is < 1 or > 99 || critical < 0 || critical >= warning)
        {
            StatusText.Text = "Интервал — от 30 до 300 секунд. Пороги — от 0 до 99 %. Критический порог должен быть ниже порога предупреждения.";
            return;
        }

        if (!UpdatePreview() || (LimitRows.IsEnabled && _settings.LimitOrder.Count == 0))
        {
            StatusText.Text = "Укажите цвета в формате #RRGGBB и выберите хотя бы один лимит.";
            return;
        }
        _settings.AutoUpdate = UpdatesBox.IsChecked == true;
        _settings.Notifications = AlertsBox.IsChecked == true;
        _settings.DetailShortcut = ShortcutBox.IsChecked == true;
        _settings.AdaptiveRefresh = AdaptiveBox.IsChecked == true;
        _settings.AutomaticPosition = AutomaticPositionRadio.IsChecked == true;
        _settings.AllowMove = !_settings.AutomaticPosition && AllowMoveBox.IsChecked == true;
        if (LeftPositionRadio.IsChecked == true) _settings.Anchor = OverlayAnchor.BottomLeft;
        else if (RightPositionRadio.IsChecked == true) _settings.Anchor = OverlayAnchor.BottomRight;
        _settings.ShowOverlay = ShowOverlayBox.IsChecked == true;
        _settings.OffsetX = offsetX;
        _settings.OffsetY = offsetY;
        _settings.RefreshIntervalSeconds = refresh;
        _settings.WarningThreshold = warning;
        _settings.CriticalThreshold = critical;
        _settings.StartWithWindows = StartWithWindowsBox.IsChecked == true;
        SettingsSaved?.Invoke(_settings);
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int valueSize);
}
