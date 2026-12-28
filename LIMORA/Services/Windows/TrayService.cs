using System.Drawing;
using System.Runtime.InteropServices;
using LIMORA.ViewModels;
using Forms = System.Windows.Forms;
using LIMORA.Models;

namespace LIMORA.Services.Windows;

public sealed class TrayService : IDisposable
{
    private sealed class LimoraMenuColors : Forms.ProfessionalColorTable
    {
        private static Color Shade(int r, int g, int b) => Color.FromArgb(r, g, b);
        public override Color ToolStripDropDownBackground => Shade(6, 27, 39);
        public override Color ImageMarginGradientBegin => Shade(6, 27, 39);
        public override Color ImageMarginGradientMiddle => Shade(6, 27, 39);
        public override Color ImageMarginGradientEnd => Shade(6, 27, 39);
        public override Color MenuItemSelected => Shade(18, 75, 73);
        public override Color MenuItemBorder => Shade(74, 240, 176);
        public override Color MenuBorder => Shade(49, 88, 106);
        public override Color SeparatorDark => Shade(49, 88, 106);
    }
    private readonly AppServices _services;
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _showOverlayItem;
    private readonly Forms.ToolStripMenuItem _startWithWindowsItem;
    private readonly Forms.ToolStripMenuItem _calibrateItem;
    private readonly Forms.ToolStripMenuItem _checkForUpdatesItem;
    private readonly Forms.ToolStripMenuItem _automaticPositionItem;
    private readonly Forms.ToolStripMenuItem _twoRowsItem = new("В две строки") { CheckOnClick = true };
    private readonly Dictionary<DisplayMode, Forms.ToolStripMenuItem> _displayItems = [];
    private readonly Dictionary<OverlayAnchor, Forms.ToolStripMenuItem> _anchorItems = [];
    private readonly Forms.ContextMenuStrip _menu;
    private readonly MemoryStream _iconStream;

    public TrayService(AppServices services)
    {
        _services = services;
        _showOverlayItem = new Forms.ToolStripMenuItem("Показывать лимиты") { CheckOnClick = true };
        _showOverlayItem.Click += (_, _) => _services.ToggleOverlay();

        var displayMenu = new Forms.ToolStripMenuItem("Режим отображения");
        foreach (var mode in Enum.GetValues<DisplayMode>())
        {
            var item = new Forms.ToolStripMenuItem(mode.Title()) { CheckOnClick = true };
            item.Click += (_, _) => _services.SetDisplayMode(mode);
            _displayItems[mode] = item;
            displayMenu.DropDownItems.Add(item);
        }

        displayMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        _twoRowsItem.Click += (_, _) => _services.SetTwoRows(_twoRowsItem.Checked);
        displayMenu.DropDownItems.Add(_twoRowsItem);

        var positionMenu = new Forms.ToolStripMenuItem("Положение");
        _automaticPositionItem = new Forms.ToolStripMenuItem("Автоматически");
        _automaticPositionItem.Click += (_, _) =>
        {
            _services.SetAutomaticPosition();
            SyncPositionMenuState();
        };
        positionMenu.DropDownItems.Add(_automaticPositionItem);
        positionMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        foreach (var (anchor, label) in new[]
                 {
                     (OverlayAnchor.BottomLeft, "Слева"),
                     (OverlayAnchor.BottomRight, "Справа")
                 })
        {
            var item = new Forms.ToolStripMenuItem(label);
            item.Click += (_, _) =>
            {
                _services.SetAnchor(anchor);
                SyncPositionMenuState();
            };
            _anchorItems[anchor] = item;
            positionMenu.DropDownItems.Add(item);
        }

        _calibrateItem = new Forms.ToolStripMenuItem("Настроить положение");
        _calibrateItem.Click += (_, _) => _services.ToggleCalibration();
        var refreshItem = new Forms.ToolStripMenuItem("Обновить лимиты");
        refreshItem.Click += (_, _) => _services.RefreshNow();
        var settingsItem = new Forms.ToolStripMenuItem("Настройки…");
        settingsItem.Click += (_, _) => _services.ShowSettings();
        _checkForUpdatesItem = new Forms.ToolStripMenuItem("Проверить обновления");
        _checkForUpdatesItem.Click += CheckForUpdates;
        _startWithWindowsItem = new Forms.ToolStripMenuItem("Запускать вместе с Windows") { CheckOnClick = true };
        _startWithWindowsItem.Click += (_, _) => _services.SetStartWithWindows(_startWithWindowsItem.Checked);
        var exitItem = new Forms.ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => System.Windows.Application.Current.Shutdown();

        _menu = new Forms.ContextMenuStrip
        {
            Renderer = new Forms.ToolStripProfessionalRenderer(new LimoraMenuColors())
        };
        _menu.ForeColor = Color.FromArgb(241, 247, 250);
        _menu.Items.Add(new Forms.ToolStripMenuItem("LIMORA") { Enabled = false });
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(_showOverlayItem);
        _menu.Items.Add(displayMenu);
        _menu.Items.Add(positionMenu);
        _menu.Items.Add(_calibrateItem);
        _menu.Items.Add(refreshItem);
        _menu.Items.Add("История расхода…", null, (_, _) => _services.ShowHistory());
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(_checkForUpdatesItem);
        _menu.Items.Add(_startWithWindowsItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(exitItem);
        _menu.Opening += (_, _) => SyncMenuState();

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
            Visible = true
        };
        _original = _icon.Icon!;
        _icon.DoubleClick += (_, _) => _services.ShowSettings();
    }

    private void SyncMenuState()
    {
        _showOverlayItem.Checked = _services.Settings.ShowOverlay;
        _twoRowsItem.Checked = _services.Settings.TwoRows;
        _startWithWindowsItem.Checked = _services.Settings.StartWithWindows;
        _calibrateItem.Checked = _services.IsCalibrating;
        _calibrateItem.Text = _services.IsCalibrating ? "Завершить калибровку" : "Настроить положение";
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
        _checkForUpdatesItem.Text = "Проверка обновлений…";
        try
        {
            await _services.CheckForUpdatesAsync();
        }
        finally
        {
            _checkForUpdatesItem.Text = "Проверить обновления";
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
