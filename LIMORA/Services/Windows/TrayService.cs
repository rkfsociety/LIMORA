using System.Drawing;
using System.Runtime.InteropServices;
using LIMORA.ViewModels;
using Forms = System.Windows.Forms;
using LIMORA.Models;

namespace LIMORA.Services.Windows;

public sealed class TrayService : IDisposable
{
    private static string L(string ru, string en) =>
        System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? ru : en;
    private static LimoraMenuItem Item(string text, string? icon = null) => new(text, icon);
    private readonly bool _preview;
    private readonly AppServices _services;
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _showOverlayItem;
    private readonly Forms.ToolStripMenuItem _startWithWindowsItem;
    private readonly Forms.ToolStripMenuItem _calibrateItem;
    private readonly Forms.ToolStripMenuItem _checkForUpdatesItem;
    private readonly Forms.ToolStripMenuItem _automaticPositionItem;
    private readonly Forms.ToolStripMenuItem _twoRowsItem = new LimoraMenuItem(L("В две строки", "Two rows")) { CheckOnClick = true };
    private readonly Dictionary<DisplayMode, Forms.ToolStripMenuItem> _displayItems = [];
    private readonly Dictionary<OverlayAnchor, Forms.ToolStripMenuItem> _anchorItems = [];
    private readonly Forms.ContextMenuStrip _menu;
    private readonly MemoryStream _iconStream;

    public TrayService(AppServices services, bool preview = false)
    {
        _services = services;
        _preview = preview;
        _showOverlayItem = Item(L("Показывать лимиты", "Show limits"));
        _showOverlayItem.CheckOnClick = true;
        _showOverlayItem.Click += (_, _) => _services.ToggleOverlay();

        var displayMenu = Item(L("Режим отображения", "Display mode"), "display");
        foreach (var mode in Enum.GetValues<DisplayMode>())
        {
            var item = Item(mode.Title());
            item.CheckOnClick = true;
            item.Click += (_, _) => _services.SetDisplayMode(mode);
            _displayItems[mode] = item;
            displayMenu.DropDownItems.Add(item);
        }

        displayMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        _twoRowsItem.Click += (_, _) => _services.SetTwoRows(_twoRowsItem.Checked);
        displayMenu.DropDownItems.Add(_twoRowsItem);

        var positionMenu = Item(L("Положение", "Position"), "position");
        _automaticPositionItem = Item(L("Автоматически", "Automatic"), "radio");
        _automaticPositionItem.Click += (_, _) =>
        {
            _services.SetAutomaticPosition();
            SyncPositionMenuState();
        };
        positionMenu.DropDownItems.Add(_automaticPositionItem);
        positionMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        foreach (var (anchor, label) in new[]
                 {
                     (OverlayAnchor.BottomLeft, L("Слева", "Left")),
                     (OverlayAnchor.BottomRight, L("Справа", "Right"))
                 })
        {
            var item = Item(label, "radio");
            item.Click += (_, _) =>
            {
                _services.SetAnchor(anchor);
                SyncPositionMenuState();
            };
            _anchorItems[anchor] = item;
            positionMenu.DropDownItems.Add(item);
        }

        _calibrateItem = Item(L("Настроить положение", "Calibrate position"), "calibrate");
        _calibrateItem.Click += (_, _) => _services.ToggleCalibration();
        var refreshItem = Item(L("Обновить лимиты", "Refresh limits"), "refresh");
        refreshItem.Click += (_, _) => _services.RefreshNow();
        var settingsItem = Item(L("Настройки…", "Settings…"), "settings");
        settingsItem.Click += (_, _) => _services.ShowSettings();
        _checkForUpdatesItem = Item(L("Проверить обновления", "Check for updates"), "update");
        _checkForUpdatesItem.Click += CheckForUpdates;
        _startWithWindowsItem = Item(L("Запускать вместе с Windows", "Start with Windows"));
        _startWithWindowsItem.CheckOnClick = true;
        _startWithWindowsItem.Click += (_, _) => _services.SetStartWithWindows(_startWithWindowsItem.Checked);
        var exitItem = Item(L("Выход", "Exit"), "exit");
        exitItem.Click += (_, _) => System.Windows.Application.Current.Shutdown();

        _menu = new Forms.ContextMenuStrip();
        var renderer = new LimoraMenuRenderer();
        LimoraMenuRenderer.Apply(_menu, renderer);
        LimoraMenuRenderer.Apply((Forms.ToolStripDropDownMenu)displayMenu.DropDown, renderer);
        LimoraMenuRenderer.Apply((Forms.ToolStripDropDownMenu)positionMenu.DropDown, renderer);
        var version = typeof(TrayService).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        _menu.Items.Add(Item($"LIMORA  v{version}", "header"));
        _menu.Items[0].Enabled = false;
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(_showOverlayItem);
        _menu.Items.Add(displayMenu);
        _menu.Items.Add(positionMenu);
        _menu.Items.Add(_calibrateItem);
        _menu.Items.Add(refreshItem);
        var history = Item(L("История расхода…", "Usage history…"), "history");
        history.Click += (_, _) => _services.ShowHistory();
        _menu.Items.Add(history);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(_checkForUpdatesItem);
        _menu.Items.Add(_startWithWindowsItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(exitItem);
        foreach (Forms.ToolStripItem entry in _menu.Items) StyleItem(entry);
        foreach (Forms.ToolStripItem entry in displayMenu.DropDownItems) StyleItem(entry);
        foreach (Forms.ToolStripItem entry in positionMenu.DropDownItems) StyleItem(entry);
        _menu.Opening += (_, _) => { if (!_preview) SyncMenuState(); };
        if (preview)
        {
            _showOverlayItem.Checked = true;
            _twoRowsItem.Checked = true;
            _automaticPositionItem.Checked = true;
            _displayItems[DisplayMode.Compact].Checked = true;
        }

        var iconResource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/limora.ico"))
                           ?? throw new InvalidOperationException("The LIMORA icon resource is missing.");
        _iconStream = new MemoryStream();
        iconResource.Stream.CopyTo(_iconStream);
        iconResource.Stream.Dispose();
        _iconStream.Position = 0;

        _icon = new Forms.NotifyIcon
        {
            Icon = new Icon(_iconStream),
            Text = "LIMORA · Лимиты Codex",
            ContextMenuStrip = _menu,
            Visible = !preview
        };
        _original = _icon.Icon!;
        _icon.DoubleClick += (_, _) => _services.ShowSettings();
    }

    private static void StyleItem(Forms.ToolStripItem item)
    {
        if (item is not Forms.ToolStripMenuItem) return;
        int dpi = item.Owner?.DeviceDpi ?? 96;
        item.Padding = new Forms.Padding(LimoraMenuRenderer.Scale(32, dpi), 0,
            LimoraMenuRenderer.Scale(12, dpi), 0);
        item.Margin = Forms.Padding.Empty;
    }

    private void SyncMenuState()
    {
        _showOverlayItem.Checked = _services.Settings.ShowOverlay;
        _twoRowsItem.Checked = _services.Settings.TwoRows;
        _startWithWindowsItem.Checked = _services.Settings.StartWithWindows;
        _calibrateItem.Checked = _services.IsCalibrating;
        _calibrateItem.Text = _services.IsCalibrating ? L("Завершить калибровку", "Finish calibration") : L("Настроить положение", "Calibrate position");
        SyncPositionMenuState();
        foreach (var pair in _displayItems) pair.Value.Checked = pair.Key == _services.Settings.DisplayMode;
    }

    private void SyncPositionMenuState()
    {
        var settings = _services.Settings;
        _automaticPositionItem.Checked = settings.AutomaticPosition;
        var anchor = settings.Anchor switch
        {
            OverlayAnchor.BottomLeft => OverlayAnchor.BottomLeft,
            OverlayAnchor.BottomRight => OverlayAnchor.BottomRight,
            _ => settings.OffsetX < 0 ? OverlayAnchor.BottomLeft : OverlayAnchor.BottomRight
        };
        foreach (var pair in _anchorItems)
        {
            pair.Value.Checked = !settings.AutomaticPosition && pair.Key == anchor;
            pair.Value.Enabled = true;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint handle);

    private Icon? _dynamic;
    private readonly Icon _original;
    private (int, string)? _rendered;

    public void ShowLimits(IReadOnlyList<LimitWindow> windows, AppSettings settings)
    {
        var text = string.Join(" · ", windows.Select(w => $"{w.DisplayName} {w.RemainingPercent}%" +
            (w.ResetsAt is { } reset ? $" ↻ {OverlayViewModel.FormatResetTime(reset, w.DurationMinutes)}" : "")));
        _icon.Text = text.Length > 127 ? text[..126] + "…" : text;
        var min = windows.Min(w => w.RemainingPercent);
        var color = OverlayViewModel.ColorFor(settings, min);
        if (_rendered == (min, color)) return;
        using var image = new Bitmap(32, 32);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.FillEllipse(Brushes.Black, 0, 0, 32, 32);
        using var brush = new SolidBrush(ColorTranslator.FromHtml(color));
        using var font = new Font("Segoe UI", min == 100 ? 15 : 21, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(min.ToString(), font, brush, new PointF(16, 15), format);
        var handle = image.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            var next = (Icon)borrowed.Clone();
            _icon.Icon = next;
            _dynamic?.Dispose();
            _dynamic = next;
            _rendered = (min, color);
        }
        finally { DestroyIcon(handle); }
    }

    public void SetStatus(string text)
    {
        _icon.Icon = _original;
        _rendered = null;
        _icon.Text = text.Length > 63 ? text[..63] : text;
    }

    public void ShowBalloonTip(string title, string text) =>
        _icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.Info);

    private async void CheckForUpdates(object? sender, EventArgs e)
    {
        _checkForUpdatesItem.Enabled = false;
        _checkForUpdatesItem.Text = L("Проверка обновлений…", "Checking for updates…");
        try
        {
            await _services.CheckForUpdatesAsync();
        }
        finally
        {
            _checkForUpdatesItem.Text = L("Проверить обновления", "Check for updates");
            _checkForUpdatesItem.Enabled = true;
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _dynamic?.Dispose();
        _original.Dispose();
        _iconStream.Dispose();
        _menu.Dispose();
    }
}
