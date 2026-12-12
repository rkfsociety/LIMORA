using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Input;
using LIMORA.Infrastructure;
using LIMORA.ViewModels;

namespace LIMORA.Views;

public partial class OverlayWindow : Window
{
    private readonly OverlayViewModel _viewModel;
    private HwndSource? _source;

    public OverlayWindow(OverlayViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        SourceInitialized += OnSourceInitialized;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
    }

    public event Action<double, double>? CalibrationFinished;

    public void SetCalibration(bool enabled)
    {
        _viewModel.IsCalibrating = enabled;
        if (enabled) Show();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _source = (HwndSource?)PresentationSource.FromVisual(this);
        _source?.AddHook(WindowHook);
    }

    public event Action? DetailsRequested;
    private const int DetailId = 0x4C;
    private bool _registered;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint hwnd, int id);

    public bool SetShortcut(bool enabled)
    {
        if (_source is null || _source.IsDisposed) return false;
        if (enabled && !_registered)
            _registered = RegisterHotKey(_source.Handle, DetailId, 0x4003, 0x4C); // No repeat, Ctrl + Alt + L
        else if (!enabled && _registered)
            _registered = !UnregisterHotKey(_source.Handle, DetailId);
        return enabled == _registered;
    }

    private nint WindowHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == DetailId)
        {
            handled = true;
            DetailsRequested?.Invoke();
        }
        const int WmMouseActivate = 0x0021;
        if (message == WmMouseActivate)
        {
            handled = true;
            return new nint(WindowsNative.MaNoActivate);
        }
        return 0;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.IsCalibrating) return;
        try
        {
            DragMove();
            if (WindowsNative.GetWindowRect(new WindowInteropHelper(this).Handle, out var rectangle))
                CalibrationFinished?.Invoke(rectangle.Left, rectangle.Top);
        }
        catch (InvalidOperationException)
        {
            // The mouse can be released before the drag loop captures it.
        }
        e.Handled = true;
    }
}
