using System.Drawing;
using System.Net.Http;
using System.Windows.Threading;
using LIMORA.Infrastructure;
using LIMORA.Models;
using LIMORA.Services.Antigravity;
using LIMORA.Services.Codex;
using LIMORA.Services.Settings;
using LIMORA.Services.Updates;
using LIMORA.ViewModels;
using LIMORA.Views;
using DipPoint = System.Windows.Point;

namespace LIMORA.Services.Windows;

public sealed class AppServices : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly CodexAppServerRateLimitProvider _provider;
    private readonly AntigravityUsageProvider? _antigravityProvider;
    private readonly CodexWindowTracker _tracker;
    private readonly OverlayViewModel _viewModel;
    private readonly OverlayWindow _overlay;
    private readonly LocalLogger _logger;
    private readonly UpdateService _updateService = new();
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _notificationTimer;
    private readonly DispatcherTimer _countdownTimer;
    private readonly DispatcherTimer _composerTimer;
    private readonly DispatcherTimer? _codexExitTimer;
    private TargetWindowState? _latestState;
    private Rectangle? _composerRelative;
    private System.Drawing.Size _lastWindowSize;
    private uint _lastDpi;
    private nint _lastWindow;
    private long _positionRevision;
    private int _composerRetries;
    private bool _searchingComposer;
    private bool _disposed;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _refreshingAntigravity;
    private LimitSnapshot? _codexSnapshot;
    private LimitSnapshot? _antigravitySnapshot;
    private bool _codexStale;
    private bool _antigravityStale;
    private bool _updating;
    private bool _editing;
    private readonly UsageHistory _history;
    private readonly DispatcherTimer _details = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _updates = new() { Interval = TimeSpan.FromMinutes(1) };
    private string? _profile;
    private HistoryWindow? _historyWindow;

    public AppServices(SettingsService settingsService, AppSettings settings,
        CodexAppServerRateLimitProvider provider, CodexWindowTracker tracker,
        OverlayViewModel viewModel, OverlayWindow overlay, LocalLogger logger, bool exitWhenCodexCloses,
        AntigravityUsageProvider? antigravityProvider = null)
    {
        _settingsService = settingsService;
        Settings = settings;
        _provider = provider;
        _antigravityProvider = antigravityProvider;
        _tracker = tracker;
        _viewModel = viewModel;
        _overlay = overlay;
        _logger = logger;
        _history = new UsageHistory(Path.Combine(settingsService.DirectoryPath, "history"), logger);
        _overlay.DetailsRequested += ShowDetails;
        _overlay.SizeChanged += (_, _) =>
        {
            if (!IsCalibrating && IsTargetVisible) Position(_latestState!, GetComposerBounds(_latestState!));
        };
        _details.Tick += (_, _) =>
        {
            _details.Stop();
            _viewModel.Expand(false);
            if (!Settings.ShowOverlay && !IsCalibrating) _overlay.Hide();
        };
        _updates.Tick += (_, _) => _ = CheckForUpdatesAsync(automatic: true);

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(Settings.RefreshIntervalSeconds) };
        _refreshTimer.Tick += (_, _) => { if (IsTargetAvailable) _ = RefreshAsync(); };
        _notificationTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _notificationTimer.Tick += (_, _) => { _notificationTimer.Stop(); if (IsTargetAvailable) _ = RefreshAsync(); };
        _countdownTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        _countdownTimer.Tick += (_, _) => _viewModel.RefreshCountdowns();
        _composerTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _composerTimer.Tick += (_, _) =>
        {
            if (Settings.AutomaticPosition && IsTargetVisible && !IsCalibrating && !_editing && (Settings.ShowOverlay || _viewModel.Expanded))
                _ = SearchForComposerAsync(_latestState!, _positionRevision);
        };
        if (exitWhenCodexCloses)
        {
            _codexExitTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            _codexExitTimer.Tick += (_, _) =>
            {
                _codexExitTimer.Stop();
                if (_tracker.CurrentState is null) System.Windows.Application.Current.Shutdown();
            };
        }

        _provider.SnapshotChanged += OnCodexSnapshotChanged;
        _provider.UpdatedNotification += OnRateLimitNotification;
        if (_antigravityProvider is not null)
            _antigravityProvider.SnapshotChanged += OnAntigravitySnapshotChanged;
        _tracker.StateChanged += OnWindowStateChanged;
        _overlay.SourceInitialized += (_, _) =>
        {
            _tracker.SetOverlayWindow(_overlay);
            if (Settings.AutoUpdate)
            {
                _updates.Start();
                _ = CheckForUpdatesAsync(automatic: true);
            }
            IsCalibrating = Settings.AllowMove;
            _viewModel.IsCalibrating = Settings.AllowMove;
            _tracker.SetClickThrough(enabled: !Settings.AllowMove);
        };
        _refreshTimer.Start();
        _countdownTimer.Start();
    }

    public AppSettings Settings { get; private set; }
    public TrayService? Tray { get; set; }
    private bool IsTargetAvailable => _latestState is { } state && WindowsNative.IsWindow(state.Handle) && WindowsNative.IsWindowVisible(state.Handle);
    private bool IsCodexAvailable => _tracker.CodexState is { } state && WindowsNative.IsWindow(state.Handle) && WindowsNative.IsWindowVisible(state.Handle);
    public bool IsTargetVisible => _latestState is { IsMinimized: false } && WindowsNative.IsWindow(_latestState.Handle);
    public bool IsCalibrating { get; private set; }

    public void OnWindowStateChanged(TargetWindowState? state)
    {
        if (_disposed) return;
        if (state is null) _codexExitTimer?.Start();
        else _codexExitTimer?.Stop();

        var codexAvailable = IsCodexAvailable;
        var anyTargetVisible = state is { IsMinimized: false } &&
                               WindowsNative.IsWindow(state.Handle) &&
                               WindowsNative.IsWindowVisible(state.Handle);
        _provider.SetDeckWindowVisible(codexAvailable && anyTargetVisible);
        _antigravityProvider?.SetDeckWindowVisible(anyTargetVisible);
        if (!codexAvailable && _codexSnapshot is not null)
        {
            _codexSnapshot = null;
            _codexStale = false;
            _ = _provider.SuspendAsync();
        }

        if (state is null)
        {
            _latestState = state;
            _composerTimer.Stop();
            _composerRelative = null;
            _lastWindow = 0;
            _overlay.SetShortcut(false);
            _codexSnapshot = null;
            _codexStale = false;
            _antigravitySnapshot = null;
            _antigravityStale = false;
            if (_viewModel.Snapshot is not null) _viewModel.SetSnapshot(null);
            _viewModel.SetCodexOnline(false);
            _viewModel.Clear();
            Tray?.SetStatus("Codex / Antigravity недоступны");
            _overlay.Hide();
            _ = _provider.SuspendAsync();
            return;
        }

        if (state.IsMinimized)
        {
            var newlyAvailable = _latestState is null || _latestState.Handle != state.Handle;
            _latestState = state;
            _composerTimer.Stop();
            _overlay.SetShortcut(false);
            _overlay.Hide();
            _viewModel.SetCodexOnline(true);
            RefreshTray();
            if (newlyAvailable) _ = RefreshAsync();
            return;
        }

        var becameVisible = _latestState is null || _latestState.IsMinimized || _latestState.Handle != state.Handle;
        var geometryChanged = _lastWindow != state.Handle || _lastWindowSize != state.Bounds.Size || _lastDpi != state.Dpi;
        _latestState = state;
        _viewModel.SetCodexOnline(true);
        if (becameVisible)
        {
            ConfigureShortcut();
            if (_viewModel.Snapshot is null) Tray?.SetStatus("LIMORA · Загрузка лимитов");
            else RefreshTray();
        }
        var rawProfile = OverlayPositionCalculator.ProfileKey(
            System.Windows.Forms.Screen.FromRectangle(state.Bounds).DeviceName, state.Bounds.Size, state.Dpi);
        var profile = state.App == TargetApp.Antigravity ? $"antigravity:{rawProfile}" : rawProfile;
        if (_profile != profile)
        {
            _profile = profile;
            if (Settings.Profiles.TryGetValue(profile, out var position))
            {
                Settings.Anchor = position.Anchor;
                Settings.OffsetX = position.X;
                Settings.OffsetY = position.Y;
            }
        }
        if (geometryChanged)
        {
            _lastWindow = state.Handle;
            _lastWindowSize = state.Bounds.Size;
            _lastDpi = state.Dpi;
            _composerRelative = null;
            _composerRetries = 0;
            _positionRevision++;
        }

        _tracker.SetClickThrough(enabled: !IsCalibrating);
        if (!_editing && (Settings.ShowOverlay || IsCalibrating || _viewModel.Expanded)) _overlay.Show();
        else _overlay.Hide();
        Position(state, GetComposerBounds(state));

        if (geometryChanged || becameVisible)
        {
            if (Settings.AutomaticPosition)
            {
                _composerTimer.Interval = TimeSpan.FromSeconds(2);
                _composerTimer.Start();
                _ = SearchForComposerAsync(state, _positionRevision);
            }
            else
            {
                _composerTimer.Stop();
                _composerRelative = null;
            }
        }
        if (becameVisible)
        {
            _ = RefreshAsync();
        }
    }

    public void ToggleOverlay()
    {
        Settings.ShowOverlay = !Settings.ShowOverlay;
        SaveSettings();
        if (!Settings.ShowOverlay && !IsCalibrating) _overlay.Hide();
        else if (IsTargetVisible)
        {
            _overlay.Show();
            Position(_latestState!, GetComposerBounds(_latestState!));
        }
    }

    public void SetTwoRows(bool enabled) => SetLayout(enabled ? PanelLayout.TwoRows : PanelLayout.OneRow);

    public void SetLayout(PanelLayout layout)
    {
        Settings.Layout = layout;
        _viewModel.UpdateSettings(Settings);
        SaveSettings();
    }

    public void SetDisplayMode(DisplayMode mode)
    {
        Settings.DisplayMode = mode;
        _viewModel.UpdateSettings(Settings);
        SaveSettings();
    }

    public void SetAnchor(OverlayAnchor anchor)
    {
        if (Settings.AutomaticPosition)
        {
            Settings.OffsetX = 0;
            Settings.OffsetY = 0;
        }
        _composerTimer.Stop();
        _composerRelative = null;
        _composerRetries = 0;
        _positionRevision++;
        Settings.Anchor = anchor;
        Settings.AutomaticPosition = false;
        RememberPosition();
        SaveSettings();
        if (_latestState is { IsMinimized: false } state)
            Position(state, null);
    }

    public void SetAutomaticPosition(bool enabled = true)
    {
        if (!enabled)
        {
            DisableAutomaticPosition();
            return;
        }
        Settings.AutomaticPosition = true;
        Settings.AllowMove = false;
        IsCalibrating = false;
        _viewModel.IsCalibrating = false;
        _tracker.SetClickThrough(enabled: true);
        _composerRelative = null;
        _composerRetries = 0;
        _positionRevision++;
        SaveSettings();
        if (_latestState is { IsMinimized: false } state)
        {
            Position(state, null);
            _composerTimer.Interval = TimeSpan.FromSeconds(2);
            _composerTimer.Start();
            _ = SearchForComposerAsync(state, _positionRevision);
        }
    }

    private void DisableAutomaticPosition()
    {
        if (!Settings.AutomaticPosition) return;
        _composerTimer.Stop();
        _composerRelative = null;
        _composerRetries = 0;
        _positionRevision++;
        if (_overlay.IsVisible && IsTargetVisible &&
            WindowsNative.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(_overlay).Handle, out var rect))
        {
            SaveCalibration(rect.Left, rect.Top);
            return;
        }
        Settings.AutomaticPosition = false;
        RememberPosition();
        SaveSettings();
        if (_latestState is { IsMinimized: false } state)
            Position(state, null);
    }

    public void SetStartWithWindows(bool enabled)
    {
        Settings.StartWithWindows = enabled;
        SaveSettings();
    }

    public void RefreshNow() => _ = RefreshAsync();

    private void RememberPosition()
    {
        if (_profile is not null && IsTargetVisible && !Settings.AutomaticPosition)
            Settings.Profiles[_profile] = new(Settings.Anchor, Settings.OffsetX, Settings.OffsetY);
    }

    private void ConfigureShortcut()
    {
        if (!_overlay.SetShortcut(Settings.DetailShortcut && IsTargetVisible))
            Tray?.ShowBalloonTip("LIMORA", "Не удалось назначить Ctrl + Alt + L. Возможно, сочетание уже занято.");
    }

    private void ShowDetails()
    {
        if (!IsTargetVisible || _editing || IsCalibrating || !Settings.DetailShortcut) return;
        _details.Stop();
        _viewModel.Expand(true);
        _overlay.Show();
        Position(_latestState!, GetComposerBounds(_latestState!));
        _details.Start();
    }

    public void ShowHistory()
    {
        if (_historyWindow is null)
        {
            _historyWindow = new HistoryWindow(_history, Settings, SaveSettings, _viewModel.Snapshot);
            _historyWindow.Closed += (_, _) => _historyWindow = null;
            _historyWindow.Show();
        }
        _historyWindow.WindowState = System.Windows.WindowState.Normal;
        _historyWindow.Activate();
    }

    public async Task CheckForUpdatesAsync(bool automatic = false)
    {
        var installed = string.Equals(Environment.ProcessPath, Path.Combine(_settingsService.DirectoryPath, "LIMORA.exe"),
            StringComparison.OrdinalIgnoreCase);
        if (_updating || _disposed || (automatic && (!Settings.AutoUpdate || _editing || !installed))) return;
        _updating = true;
        try
        {
            var marker = Path.Combine(_settingsService.DirectoryPath, "last-update-check");
            if (automatic)
            {
                if (!UpdateService.IsCheckDue(marker, DateTime.UtcNow)) return;
                File.WriteAllText(marker, "retry");
            }
            var update = await _updateService.FindAvailableUpdateAsync();
            if (_disposed) return;
            if (automatic && (!Settings.AutoUpdate || _editing))
            {
                File.Delete(marker);
                return;
            }
            if (automatic && update is null)
            {
                File.WriteAllText(marker, string.Empty);
                return;
            }
            if (update is null)
            {
                System.Windows.MessageBox.Show(
                    $"Установлена последняя версия LIMORA (v{_updateService.CurrentVersion.ToString(3)}).",
                    "Обновления LIMORA", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                return;
            }

            var executablePath = Environment.ProcessPath;
            if (!installed || executablePath is null)
            {
                System.Windows.MessageBox.Show(
                    "Для установки обновлений запустите опубликованный LIMORA.exe. Он установится в папку LIMORA в AppData.",
                    "Обновления LIMORA", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            if (!automatic)
            {
                var sizeInMegabytes = Math.Ceiling(update.Size / (1024d * 1024d));
                var answer = System.Windows.MessageBox.Show(
                    $"Доступна LIMORA v{update.Version.ToString(3)} ({sizeInMegabytes:N0} МБ). Скачать и установить обновление? После проверки файла LIMORA перезапустится.",
                    "Доступно обновление LIMORA", System.Windows.MessageBoxButton.YesNo,
                    System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No);
                if (answer != System.Windows.MessageBoxResult.Yes) return;
            }

            Tray?.ShowBalloonTip("Обновление LIMORA", "Загрузка и проверка обновления. После проверки LIMORA перезапустится.");
            var stagedPath = await _updateService.DownloadAndStageAsync(update, executablePath);
            _logger.Write("info", "update_download_verified", $"Verified LIMORA {update.Version.ToString(3)}.");
            if (_disposed || (automatic && (!Settings.AutoUpdate || _editing)))
            {
                // Keep the download for revalidation after the dialog or calibration ends.
                if (!Settings.AutoUpdate) File.Delete(stagedPath);
                if (!_disposed) File.Delete(marker);
                return;
            }
            // Avoid an install loop if the helper restarts the previous version.
            var retryOnLock = installed && Settings.AutoUpdate;
            if (retryOnLock) File.WriteAllText(marker, "install");
            _updateService.StartInstallAfterExit(stagedPath, executablePath, Environment.ProcessId, retryOnLock);
            _logger.Write("info", "update_install_started", $"Installing LIMORA {update.Version.ToString(3)} after shutdown.");
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            if (_disposed || System.Windows.Application.Current.Dispatcher.HasShutdownStarted) return;
            var failure = ex is HttpRequestException http && http.StatusCode is { } status
                ? $"{ex.GetType().Name}: HTTP {(int)status}" : ex.GetType().Name;
            _logger.Write("error", "update_failed", failure);
            if (automatic) return;
            var message = ex switch
            {
                HttpRequestException or HttpIOException or OperationCanceledException =>
                    "Не удалось связаться с GitHub или загрузить обновление. Проверьте подключение и повторите попытку позже.",
                InvalidDataException =>
                    "Данные релиза или контрольная сумма не прошли проверку. Обновление не установлено.",
                UnauthorizedAccessException or IOException =>
                    "Не удалось записать обновление в папку LIMORA. Проверьте свободное место и права доступа.",
                _ => "Не удалось обновить LIMORA. Подробности доступны в локальном журнале."
            };
            System.Windows.MessageBox.Show(
                message,
                "Обновление LIMORA", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
        finally { _updating = false; }
    }

    public void SetAllowMove(bool enabled)
    {
        if (enabled && Settings.AutomaticPosition)
            DisableAutomaticPosition();
        Settings.AllowMove = enabled;
        IsCalibrating = enabled;
        _viewModel.IsCalibrating = enabled;
        _tracker.SetClickThrough(enabled: !enabled);
        SaveSettings();
        if (enabled && IsTargetVisible)
        {
            _overlay.Show();
            Position(_latestState!, GetComposerBounds(_latestState!));
        }
        else if (!enabled)
        {
            _ = CheckForUpdatesAsync(automatic: true);
            if (!Settings.ShowOverlay) _overlay.Hide();
        }
    }

    public void BeginCalibration() => SetAllowMove(true);

    public void ToggleCalibration() => SetAllowMove(!Settings.AllowMove);

    public void EndCalibration() => SetAllowMove(false);

    public void SaveCalibration(double screenLeft, double screenTop)
    {
        if (_latestState is not { } state) return;
        var scale = state.Dpi / 96d;
        var width = _overlay.ActualWidth * scale;
        var height = _overlay.ActualHeight * scale;
        Settings.Anchor = screenLeft + width / 2 < state.Bounds.Left + state.Bounds.Width / 2
            ? OverlayAnchor.BottomLeft
            : OverlayAnchor.BottomRight;
        // Always save dragged position relative to the window bounds, never the composer.
        var anchor = OverlayPositionCalculator.CalculateAnchorPosition(
            state.Bounds,
            new System.Drawing.Size((int)Math.Ceiling(width), (int)Math.Ceiling(height)),
            Settings.Anchor,
            composer: null);
        Settings.OffsetX = (screenLeft - anchor.X) / scale;
        Settings.OffsetY = (screenTop - anchor.Y) / scale;
        Settings.AutomaticPosition = false;
        _composerTimer.Stop();
        _composerRelative = null;
        _positionRevision++;
        RememberPosition();
        SaveSettings();
        _logger.Write("info", "position_calibrated", "Overlay offsets were saved relative to the window.");
    }

    public void ShowSettings()
    {
        if (_editing) return;
        _editing = true;
        _overlay.Hide();
        var dialog = new SettingsWindow(Settings, _viewModel.Snapshot);
        var editedProfile = _profile;
        dialog.SettingsSaved += settings =>
        {
            if (editedProfile != _profile && !settings.AutomaticPosition && editedProfile is not null)
            {
                settings.Profiles[editedProfile] = new(settings.Anchor, settings.OffsetX, settings.OffsetY);
                settings.Anchor = Settings.Anchor;
                settings.OffsetX = Settings.OffsetX;
                settings.OffsetY = Settings.OffsetY;
            }
            ApplySettings(settings);
        };
        dialog.ShowDialog();
        _editing = false;
        _ = CheckForUpdatesAsync(automatic: true);
        if ((Settings.ShowOverlay || IsCalibrating || _viewModel.Expanded) && IsTargetVisible)
        {
            _overlay.Show();
            Position(_latestState!, GetComposerBounds(_latestState!));
        }
    }

    private void ApplySettings(AppSettings settings)
    {
        Settings = settings;
        IsCalibrating = Settings.AllowMove;
        _viewModel.IsCalibrating = Settings.AllowMove;
        _tracker.SetClickThrough(enabled: !Settings.AllowMove);
        RememberPosition();
        SaveSettings();
        ConfigureShortcut();
        _updates.IsEnabled = settings.AutoUpdate;
        RefreshTray();
        _viewModel.UpdateSettings(Settings);
        _refreshTimer.Interval = TimeSpan.FromSeconds(Settings.RefreshIntervalSeconds);
        _positionRevision++;
        if (!Settings.AutomaticPosition)
        {
            _composerTimer.Stop();
            _composerRelative = null;
        }
        if (_latestState is { IsMinimized: false } state)
        {
            if (Settings.ShowOverlay || Settings.AllowMove) _overlay.Show(); else _overlay.Hide();
            Position(state, GetComposerBounds(state));
            if (Settings.AutomaticPosition && _composerRelative is null)
            {
                _composerRetries = 0;
                _composerTimer.Interval = TimeSpan.FromSeconds(2);
                _composerTimer.Start();
                _ = SearchForComposerAsync(state, _positionRevision);
            }
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settingsService.Save(Settings);
            _settingsService.ApplyStartupRegistration(Settings.StartWithWindows, Environment.ProcessPath);
        }
        catch (Exception ex)
        {
            _logger.Write("error", "settings_save_failed", ex.GetType().Name);
        }
    }

    private void OnCodexSnapshotChanged(LimitSnapshot? snapshot) => System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
    {
        if (_disposed) return;

        // RPC responses can arrive after a short-lived window event reports Codex unavailable.
        // Reconcile with the tracker's current state before publishing the snapshot.
        var codexOnline = IsCodexAvailable;
        if (!codexOnline)
        {
            _codexSnapshot = null;
            _codexStale = false;
        }
        else if (snapshot is not null)
        {
            _codexSnapshot = snapshot;
            _codexStale = false;
        }
        else if (_codexSnapshot is not null)
        {
            _codexStale = true;
        }

        PublishCombinedSnapshot(freshSnapshot: codexOnline ? snapshot : null);
    });

    private void OnAntigravitySnapshotChanged(LimitSnapshot? snapshot) => System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
    {
        if (_disposed) return;

        var currentState = _tracker.CurrentState;
        var online = currentState is not null &&
                     WindowsNative.IsWindow(currentState.Handle) &&
                     WindowsNative.IsWindowVisible(currentState.Handle);
        if (!online)
        {
            _antigravitySnapshot = null;
            _antigravityStale = false;
        }
        else if (snapshot is not null)
        {
            _antigravitySnapshot = snapshot;
            _antigravityStale = false;
        }
        else if (_antigravitySnapshot is not null)
        {
            _antigravityStale = true;
        }

        PublishCombinedSnapshot(freshSnapshot: online ? snapshot : null);
    });

    private static LimitSnapshot? MarkStale(LimitSnapshot? snapshot, bool stale) =>
        snapshot is null || !stale ? snapshot : snapshot with
        {
            Windows = snapshot.Windows.Select(w => w with { IsStale = true }).ToArray(),
            Available = snapshot.Available.Select(w => w with { IsStale = true }).ToArray()
        };

    private void PublishCombinedSnapshot(LimitSnapshot? freshSnapshot)
    {
        var currentState = _tracker.CurrentState;
        var online = currentState is not null &&
                     WindowsNative.IsWindow(currentState.Handle) &&
                     WindowsNative.IsWindowVisible(currentState.Handle);
        _latestState = currentState;
        _viewModel.SetCodexOnline(online);

        var combined = LimitSnapshot.Combine(
            MarkStale(_codexSnapshot, _codexStale),
            MarkStale(_antigravitySnapshot, _antigravityStale));

        if (online)
        {
            _refreshTimer.Stop();
            _refreshTimer.Interval = UsageHistory.NextRefresh(Settings, combined, _viewModel.Snapshot);
            _refreshTimer.Start();
            if (freshSnapshot is not null && currentState is { IsMinimized: false })
            {
                var alerts = _history.Record(freshSnapshot, Settings);
                _viewModel.Risks = _history.Risks;
                if (alerts.Count != 0) Tray?.ShowBalloonTip("LIMORA", string.Join(Environment.NewLine, alerts));
                _historyWindow?.Reload(combined ?? freshSnapshot);
            }
            if (combined is not null && combined.Windows.Count > 0 && combined.Windows.All(w => w.IsStale))
                _viewModel.SetSnapshot(null);
            else
                _viewModel.SetSnapshot(combined);
        }
        RefreshTray();
        if (!online || currentState!.IsMinimized)
        {
            _overlay.Hide();
            return;
        }

        if (!_editing && (Settings.ShowOverlay || IsCalibrating || _viewModel.Expanded)) _overlay.Show();
        else _overlay.Hide();
        Position(currentState!, GetComposerBounds(currentState!));
    }

    private void RefreshTray()
    {
        if (!IsTargetAvailable) Tray?.SetStatus("Codex / Antigravity недоступны");
        else if (_viewModel.Snapshot is not { } snapshot) Tray?.SetStatus("LIMORA · Лимиты недоступны");
        else if (_viewModel.Stale) Tray?.SetStatus($"LIMORA · Данные устарели · {snapshot.UpdatedAt.ToLocalTime():dd.MM HH:mm}");
        else Tray?.ShowLimits(Settings.SelectWindows(snapshot), Settings);
    }

    private void OnRateLimitNotification() => System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
    {
        _notificationTimer.Stop();
        _notificationTimer.Start();
    });

    private async Task RefreshAsync()
    {
        if (!IsTargetAvailable || _disposed) return;

        var codexTask = RefreshCodexAsync();
        var antigravityTask = RefreshAntigravityAsync();
        await Task.WhenAll(codexTask, antigravityTask);
    }

    private async Task RefreshCodexAsync()
    {
        if (!IsCodexAvailable || _disposed) return;
        if (_refreshing)
        {
            _refreshPending = true;
            return;
        }
        _refreshing = true;
        try { await _provider.RefreshAsync(); }
        finally
        {
            _refreshing = false;
            if (_refreshPending && !_disposed) _notificationTimer.Start();
            _refreshPending = false;
        }
    }

    private async Task RefreshAntigravityAsync()
    {
        if (_antigravityProvider is null || !IsTargetAvailable || _disposed || _refreshingAntigravity) return;
        _refreshingAntigravity = true;
        try { await _antigravityProvider.RefreshAsync(); }
        finally { _refreshingAntigravity = false; }
    }

    private async Task SearchForComposerAsync(TargetWindowState state, long revision)
    {
        if (!Settings.AutomaticPosition || _searchingComposer || !IsTargetVisible) return;
        _searchingComposer = true;
        Rectangle? bounds;
        try
        {
            bounds = await _tracker.FindComposerBoundsAsync(state.Handle, state.Bounds, CancellationToken.None);
        }
        finally { _searchingComposer = false; }

        if (_disposed || IsCalibrating || revision != _positionRevision ||
            _latestState is not { IsMinimized: false } current || current.Handle != state.Handle || current.Bounds != state.Bounds)
            return;

        if (bounds is { } composer)
        {
            _composerRetries = 0;
            _composerTimer.Interval = TimeSpan.FromSeconds(2);
            var relative = new Rectangle(composer.Left - current.Bounds.Left, composer.Top - current.Bounds.Top, composer.Width, composer.Height);
            if (_composerRelative == relative) return;
            _composerRelative = relative;
            Position(current, composer);
        }
        else if (++_composerRetries == 3)
        {
            _composerTimer.Interval = TimeSpan.FromSeconds(30);
            _composerRelative = null;
            Position(current, null);
            _logger.Write("info", "composer_detection_fallback", "The Codex composer could not be located; using the configured window anchor.");
        }
    }

    private Rectangle? GetComposerBounds(TargetWindowState state)
    {
        if (!Settings.AutomaticPosition || _composerRelative is not { } relative) return null;
        return new Rectangle(state.Bounds.Left + relative.Left, state.Bounds.Top + relative.Top, relative.Width, relative.Height);
    }

    private void Position(TargetWindowState state, Rectangle? composer)
    {
        if (!_overlay.IsVisible || (!Settings.ShowOverlay && !IsCalibrating && !_viewModel.Expanded)) return;
        _overlay.MaxWidth = Math.Max(1, (state.Bounds.Width - 8) * 96d / state.Dpi);
        _tracker.PositionOverlay(_overlay, state, Settings, composer);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _updates.Stop();
        _details.Stop();
        _overlay.SetShortcut(false);
        _overlay.DetailsRequested -= ShowDetails;
        _refreshTimer.Stop();
        _notificationTimer.Stop();
        _countdownTimer.Stop();
        _composerTimer.Stop();
        _codexExitTimer?.Stop();
        _provider.SnapshotChanged -= OnCodexSnapshotChanged;
        _provider.UpdatedNotification -= OnRateLimitNotification;
        if (_antigravityProvider is not null)
            _antigravityProvider.SnapshotChanged -= OnAntigravitySnapshotChanged;
        _tracker.StateChanged -= OnWindowStateChanged;
        Tray?.Dispose();
        _updateService.Dispose();
        _antigravityProvider?.Dispose();
        _provider.Dispose();
        _tracker.Dispose();
    }
}
