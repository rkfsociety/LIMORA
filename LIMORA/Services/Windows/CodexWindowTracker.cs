using System.Drawing;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using LIMORA.Infrastructure;
using LIMORA.Models;
using LIMORA.Services.Settings;
using LIMORA.Views;

namespace LIMORA.Services.Windows;

public sealed class CodexWindowTracker : IDisposable
{
    private readonly LocalLogger _logger;
    private readonly List<nint> _hooks = [];
    private readonly WindowsNative.WinEventProc _callback;
    private readonly DispatcherTimer _coalesceTimer;
    private readonly DispatcherTimer _discoveryTimer;
    private nint _codexTarget;
    private nint _antigravityTarget;
    private nint _overlay;
    private TargetApp _preferredApp = TargetApp.Codex;
    private bool _disposed;

    public CodexWindowTracker(LocalLogger logger)
    {
        _logger = logger;
        _callback = OnWinEvent;
        _coalesceTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(75)
        };
        _coalesceTimer.Tick += (_, _) =>
        {
            _coalesceTimer.Stop();
            PublishCurrentState();
        };
        _discoveryTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _discoveryTimer.Tick += (_, _) => DiscoverTarget();
    }

    public event Action<TargetWindowState?>? StateChanged;
    public TargetWindowState? CurrentState { get; private set; }
    public TargetWindowState? CodexState { get; private set; }
    public TargetWindowState? AntigravityState { get; private set; }

    public void SetOverlayWindow(Window overlay)
    {
        _overlay = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
    }

    public void Start()
    {
        Hook(WindowsNative.EventSystemForeground);
        Hook(WindowsNative.EventObjectShow);
        Hook(WindowsNative.EventObjectHide);
        Hook(WindowsNative.EventObjectDestroy);
        Hook(WindowsNative.EventObjectLocationChange);
        Hook(WindowsNative.EventSystemMinimizeStart);
        Hook(WindowsNative.EventSystemMinimizeEnd);
        _discoveryTimer.Start();
        DiscoverTarget();
    }

    private void Hook(uint eventType)
    {
        var hook = WindowsNative.SetWinEventHook(eventType, eventType, 0, _callback, 0, 0, WindowsNative.WineventOutOfContext);
        if (hook != 0) _hooks.Add(hook);
        else _logger.Write("warning", "window_event_hook_failed", eventType.ToString("X"));
    }

    private void OnWinEvent(nint hook, uint eventType, nint hwnd, int objectId, int childId, uint eventThread, uint eventTime)
    {
        if (_disposed || hwnd == 0 || objectId != WindowsNative.ObjidWindow || childId != 0) return;

        if (eventType == WindowsNative.EventSystemForeground)
        {
            if (_codexTarget != 0 && hwnd == _codexTarget)
            {
                _preferredApp = TargetApp.Codex;
                ScheduleStateRefresh();
            }
            else if (_antigravityTarget != 0 && hwnd == _antigravityTarget)
            {
                _preferredApp = TargetApp.Antigravity;
                ScheduleStateRefresh();
            }
            return;
        }

        if ((_codexTarget != 0 && hwnd == _codexTarget) || (_antigravityTarget != 0 && hwnd == _antigravityTarget))
        {
            if (eventType is WindowsNative.EventObjectLocationChange or WindowsNative.EventSystemMinimizeStart or WindowsNative.EventSystemMinimizeEnd)
                ScheduleStateRefresh();
            else if (eventType is WindowsNative.EventObjectHide or WindowsNative.EventObjectDestroy)
                ScheduleStateRefresh();
            return;
        }

        if (eventType == WindowsNative.EventObjectShow && (_codexTarget == 0 || _antigravityTarget == 0))
            Application.Current.Dispatcher.BeginInvoke(DiscoverTarget, DispatcherPriority.Background);
    }

    private void ScheduleStateRefresh()
    {
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _coalesceTimer.Stop();
            _coalesceTimer.Start();
        }, DispatcherPriority.Background);
    }

    private void DiscoverTarget()
    {
        if (_disposed) return;
        var windows = WindowsNative.EnumerateTopLevelWindows()
            .Where(WindowsNative.IsWindowVisible)
            .Select(hwnd => (Hwnd: hwnd, Path: GetWindowPath(hwnd)))
            .ToArray();

        var foundCodex = windows
            .Where(item => IsCodexDesktopPath(item.Path))
            .Select(item => item.Hwnd)
            .OrderByDescending(GetWindowArea)
            .FirstOrDefault();

        var foundAntigravity = windows
            .Where(item => IsAntigravityDesktopPath(item.Path))
            .Select(item => item.Hwnd)
            .OrderByDescending(GetWindowArea)
            .FirstOrDefault();

        var changed = false;
        if (foundCodex != _codexTarget)
        {
            if (foundCodex == 0 && _codexTarget != 0)
                _logger.Write("info", "codex_window_closed", "Codex Desktop main window is not available.");
            else if (foundCodex != 0)
                _logger.Write("info", "codex_window_found", "A Codex Desktop window was detected.");
            _codexTarget = foundCodex;
            changed = true;
        }

        if (foundAntigravity != _antigravityTarget)
        {
            if (foundAntigravity == 0 && _antigravityTarget != 0)
                _logger.Write("info", "antigravity_window_closed", "Antigravity main window is not available.");
            else if (foundAntigravity != 0)
                _logger.Write("info", "antigravity_window_found", "An Antigravity window was detected.");
            _antigravityTarget = foundAntigravity;
            changed = true;
        }

        if (!changed) return;

        var foreground = WindowsNative.GetForegroundWindow();
        if (foreground != 0)
        {
            if (foreground == _antigravityTarget) _preferredApp = TargetApp.Antigravity;
            else if (foreground == _codexTarget) _preferredApp = TargetApp.Codex;
        }

        PublishCurrentState();
    }

    private void PublishCurrentState()
    {
        if (_disposed) return;

        var codexValid = _codexTarget != 0 && WindowsNative.IsWindow(_codexTarget) && WindowsNative.IsWindowVisible(_codexTarget);
        var antigravityValid = _antigravityTarget != 0 && WindowsNative.IsWindow(_antigravityTarget) && WindowsNative.IsWindowVisible(_antigravityTarget);
        if ((_codexTarget != 0 && !codexValid) || (_antigravityTarget != 0 && !antigravityValid))
        {
            DiscoverTarget();
            return;
        }

        CodexState = codexValid ? ReadWindowState(_codexTarget, TargetApp.Codex) : null;
        AntigravityState = antigravityValid ? ReadWindowState(_antigravityTarget, TargetApp.Antigravity) : null;

        TargetWindowState? selected = (CodexState, AntigravityState) switch
        {
            (null, null) => null,
            (var c, null) => c,
            (null, var a) => a,
            (var c, var a) when c.IsMinimized && !a.IsMinimized => a,
            (var c, var a) when !c.IsMinimized && a.IsMinimized => c,
            (var c, var a) => _preferredApp == TargetApp.Antigravity ? a : c
        };

        CurrentState = selected;
        StateChanged?.Invoke(CurrentState);
    }

    private static TargetWindowState? ReadWindowState(nint hwnd, TargetApp app)
    {
        if (!WindowsNative.GetWindowRect(hwnd, out var nativeRect)) return null;
        var bounds = Rectangle.FromLTRB(nativeRect.Left, nativeRect.Top, nativeRect.Right, nativeRect.Bottom);
        var minimized = WindowsNative.IsIconic(hwnd);
        var placement = WindowsNative.WindowPlacement.Create();
        var maximized = WindowsNative.GetWindowPlacement(hwnd, ref placement) && placement.ShowCmd == 3;
        var dpi = WindowsNative.GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        return new TargetWindowState(hwnd, bounds, minimized, maximized, dpi, app);
    }

    private static string? GetWindowPath(nint hwnd)
    {
        WindowsNative.GetWindowThreadProcessId(hwnd, out var processId);
        return WindowsNative.GetProcessImagePath(processId);
    }

    private static bool IsCodexDesktopPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.GetFileName(path).Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase) &&
        path.Contains("\\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase);

    private static bool IsAntigravityDesktopPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.GetFileName(path).Equals("Antigravity.exe", StringComparison.OrdinalIgnoreCase) &&
        path.Contains("\\antigravity", StringComparison.OrdinalIgnoreCase);

    private static long GetWindowArea(nint hwnd)
    {
        return WindowsNative.GetWindowRect(hwnd, out var rect) ? (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top) : 0;
    }

    private (nint Handle, AutomationElement Panel)? _composer;
    private Task<Rectangle?>? _pendingSearch;

    public async Task<Rectangle?> FindComposerBoundsAsync(nint hwnd, Rectangle windowBounds, CancellationToken cancellationToken)
    {
        // A timeout cannot cancel an outstanding UI Automation call.
        if (_pendingSearch is { IsCompleted: false }) return null;
        try
        {
            _pendingSearch = Task.Run(() => FindComposerBounds(hwnd, windowBounds), cancellationToken);
            return await _pendingSearch.WaitAsync(TimeSpan.FromSeconds(4), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _logger.Write("debug", "composer_detection_unavailable", ex.GetType().Name);
            return null;
        }
    }

    private Rectangle? FindComposerBounds(nint hwnd, Rectangle windowBounds)
    {
        if (_composer is { } cached && cached.Handle == hwnd)
        {
            try
            {
                if (PanelBounds(cached.Panel, windowBounds) is { } bounds) return bounds;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                _logger.Write("debug", "composer_panel_detached", ex.GetType().Name);
            }
        }
        _composer = null;
        var root = AutomationElement.FromHandle(hwnd);
        var condition = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
        var elements = root.FindAll(TreeScope.Descendants, condition);
        Rectangle? best = null;
        var bestScore = double.MinValue;
        var examined = Math.Min(elements.Count, 250);
        for (var index = 0; index < examined; index++)
        {
            var element = elements[index];
            var info = element.Current;
            var rectangle = info.BoundingRectangle;
            if (rectangle.IsEmpty || info.IsOffscreen || !info.IsEnabled) continue;
            if (info.ControlType == ControlType.Edit && info.ClassName.Contains("ProseMirror", StringComparison.Ordinal))
            {
                var parent = TreeWalker.RawViewWalker.GetParent(element);
                for (int level = 0; level < 3 && parent is not null; level++, parent = TreeWalker.RawViewWalker.GetParent(parent))
                {
                    if (!parent.Current.ClassName.Contains("ComposerLayoutBody", StringComparison.Ordinal)) continue;
                    if (PanelBounds(parent, windowBounds) is { } panel)
                    {
                        _composer = (hwnd, parent);
                        return panel;
                    }
                }
            }
            if (rectangle.Width < windowBounds.Width * 0.22 || rectangle.Height < 22 || rectangle.Height > 500)
                continue;
            if (rectangle.Left < windowBounds.Left || rectangle.Right > windowBounds.Right ||
                rectangle.Top < windowBounds.Top + windowBounds.Height * 0.48 || rectangle.Bottom > windowBounds.Bottom)
                continue;

            var candidate = Rectangle.FromLTRB((int)rectangle.Left, (int)rectangle.Top, (int)rectangle.Right, (int)rectangle.Bottom);
            var score = rectangle.Width + (rectangle.Top - windowBounds.Top) * 1.8;
            if (score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }
        return best;
    }

    private static Rectangle? PanelBounds(AutomationElement panel, Rectangle window)
    {
        var rect = panel.Current.BoundingRectangle;
        if (rect.IsEmpty || panel.Current.IsOffscreen || rect.Width < 100 || rect.Height < 22 ||
            rect.Bottom < window.Top + window.Height * .5 || rect.Height > window.Height * .85)
            return null;
        var bounds = Rectangle.FromLTRB((int)rect.Left, (int)rect.Top, (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));
        return window.Contains(bounds) ? bounds : null;
    }

    public void PositionOverlay(OverlayWindow overlay, TargetWindowState state, AppSettings settings, Rectangle? composerBounds)
    {
        if (_overlay == 0 || state.IsMinimized) return;
        var scale = state.Dpi / 96d;
        var width = Math.Max(1, (int)Math.Ceiling(overlay.ActualWidth * scale));
        var height = Math.Max(1, (int)Math.Ceiling(overlay.ActualHeight * scale));
        var clampBounds = settings.AutomaticPosition
            ? (Rectangle?)null
            : System.Windows.Forms.SystemInformation.VirtualScreen;
        var position = OverlayPositionCalculator.Calculate(state.Bounds, new System.Drawing.Size(width, height), state.Dpi, settings, composerBounds, clampBounds);
        WindowsNative.SetWindowPos(_overlay, WindowsNative.HwndTopmost, position.X, position.Y, width, height,
            WindowsNative.SwpNoActivate | WindowsNative.SwpShowWindow);
    }

    public void SetClickThrough(bool enabled)
    {
        if (_overlay == 0) return;
        var style = WindowsNative.GetWindowLongPtr(_overlay, WindowsNative.GwlExStyle).ToInt64();
        style |= WindowsNative.WsExNoActivate | WindowsNative.WsExToolWindow | WindowsNative.WsExLayered;
        if (enabled) style |= WindowsNative.WsExTransparent;
        else style &= ~WindowsNative.WsExTransparent;
        WindowsNative.SetWindowLongPtr(_overlay, WindowsNative.GwlExStyle, new nint(style));
    }

    public System.Windows.Point GetOverlayPositionDip(uint dpi)
    {
        if (!WindowsNative.GetWindowRect(_overlay, out var rectangle)) return default;
        var scale = dpi / 96d;
        return new System.Windows.Point(rectangle.Left / scale, rectangle.Top / scale);
    }

    public void Dispose()
    {
        _disposed = true;
        _coalesceTimer.Stop();
        _discoveryTimer.Stop();
        foreach (var hook in _hooks) WindowsNative.UnhookWinEvent(hook);
        _hooks.Clear();
    }
}
