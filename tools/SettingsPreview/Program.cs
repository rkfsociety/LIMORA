using System.Windows;
using LIMORA.Models;
using LIMORA.Views;
using LIMORA.Infrastructure;
using LIMORA.Services;
using System.Windows.Threading;
using LIMORA.ViewModels;
using System.Windows.Media.Imaging;
using Controls = System.Windows.Controls;
using Media = System.Windows.Media;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var outputPath = System.IO.Path.GetFullPath(args.Length > 0
            ? args[0]
            : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LIMORA-settings-preview.png"));

        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var window = new SettingsWindow(new AppSettings())
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
            ShowInTaskbar = false
        };

        try
        {
            // The real settings view is created off-screen; LIMORA's application startup is not run.
            window.Show();
            window.UpdateLayout();
            app.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);

            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(outputPath)!);
            Save(window, outputPath);
            Console.WriteLine(outputPath);
            if (args.Contains("--gallery"))
            {
                var directory = System.IO.Path.GetDirectoryName(outputPath)!;
                var display = (Controls.ComboBox)window.FindName("DisplayModeBox");
                display.SelectedValue = DisplayMode.Rings;
                ((Controls.Button)window.FindName("StyleButton")).RaiseEvent(new RoutedEventArgs(Controls.Button.ClickEvent));
                ((Controls.CheckBox)window.FindName("DefaultLimitsBox")).IsChecked = false;
                window.UpdateLayout();
                Save(window, System.IO.Path.Combine(directory, "appearance.png"));
                var rows = (Controls.StackPanel)window.FindName("LimitRows");
                var row = (Controls.DockPanel)rows.Children[0];
                ((Controls.Button)row.Children[0]).RaiseEvent(new RoutedEventArgs(Controls.Button.ClickEvent));
                var preview = (IndicatorPanel)window.FindName("Preview");
                if (((OverlayViewModel)preview.DataContext).Items[0].Text != "Неделя  18%")
                    throw new InvalidOperationException("Moving a limit did not update the preview.");
                RenderModes(System.IO.Path.Combine(directory, "modes.png"));
                RenderHistory(System.IO.Path.Combine(directory, "history.png"));
                VerifySave();
                VerifyOverlay();
            }
            return 0;
        }
        finally
        {
            window.Close();
            app.Shutdown();
        }
    }

    private static void VerifyOverlay()
    {
        var vm = new OverlayViewModel(new AppSettings());
        vm.SetCodexOnline(true);
        var now = DateTimeOffset.Now;
        vm.SetSnapshot(new LimitSnapshot([new("5h", 50, now.AddHours(1), 300)], null, null, null, null, null, now));
        var window = new OverlayWindow(vm) { Left = -32000, Top = -32000 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var compact = window.ActualWidth;
            vm.Expand(true);
            window.UpdateLayout();
            if (compact < 30 || window.ActualWidth <= compact)
                throw new InvalidOperationException("Overlay did not resize for details.");
            if (window.SetShortcut(true))
            {
                if (!window.SetShortcut(false)) throw new InvalidOperationException("Shortcut was not released.");
                Console.WriteLine("PASS shortcut registration and release");
            }
            else Console.WriteLine("Shortcut already in use or unavailable");
        }
        finally { window.Close(); }
    }

    private static void VerifySave()
    {
        var original = new AppSettings();
        var dialog = new SettingsWindow(original) { Left = -32000, Top = -32000, WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false, ShowInTaskbar = false };
        AppSettings? saved = null;
        dialog.SettingsSaved += value => saved = value;
        dialog.Loaded += (_, _) =>
        {
            ((Controls.ComboBox)dialog.FindName("DisplayModeBox")).SelectedValue = DisplayMode.Adaptive;
            ((Controls.RadioButton)dialog.FindName("LeftPositionRadio")).IsChecked = true;
            ((Controls.TextBox)dialog.FindName("OffsetXBox")).Text = "1,5";
            ((Controls.ComboBox)dialog.FindName("FormatBox")).SelectedValue = ResetFormat.Both;
            ((Controls.TextBox)dialog.FindName("WarningBox")).Text = "#FAB123";
            ((Controls.Button)dialog.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Controls.Button.ClickEvent));
            if (dialog.IsVisible) dialog.Close();
        };
        dialog.ShowDialog();
        if (saved is not { DisplayMode: DisplayMode.Adaptive, ResetFormat: ResetFormat.Both, WarningColor: "#FAB123", AutomaticPosition: false, Anchor: OverlayAnchor.BottomLeft, OffsetX: 1.5, OffsetY: 0 } || original.DisplayMode != DisplayMode.Compact)
            throw new InvalidOperationException("Settings dialog failed to save a separate copy.");
    }

    private static void RenderHistory(string path)
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("limora-preview-");
        var history = new UsageHistory(directory.FullName, new LocalLogger());
        var settings = new AppSettings { Notifications = false };
        var window = new HistoryWindow(history, settings, () => { }, null) { Left = -32000, Top = -32000, WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            var now = DateTimeOffset.Now;
            for (var i = 0; i <= 288; i++)
            {
                var remaining = 100 - i / 5 - Math.Max(i - 265, 0);
                history.Record(new LimitSnapshot([
                    new("Week", remaining, now.AddDays(2), 10080) { Key = "codex/secondary/10080" },
                    new("5h", (int)(100 - (i % 60) * 1.5),
                        now.AddMinutes((i / 60 * 60 + 60 - 288) * 5), 300) { Key = "codex/primary/300" }],
                    null, null, null, null, null, now.AddMinutes((i - 288) * 5)), settings);
            }
            window.Show();
            foreach (var name in new[] { "Days7", "Hours5", "Hours24" })
            {
                var button = (Controls.Primitives.ToggleButton)window.FindName(name);
                button.RaiseEvent(new RoutedEventArgs(Controls.Primitives.ButtonBase.ClickEvent));
                var load = window.ReloadAsync();
                var frame = new DispatcherFrame();
                load.GetAwaiter().OnCompleted(() => frame.Continue = false);
                Dispatcher.PushFrame(frame);
                load.GetAwaiter().GetResult();
                window.UpdateLayout();
                if (window.FindName("Chart") is not HistoryChart { ActualWidth: > 0, ActualHeight: > 0 })
                    throw new InvalidOperationException("Missing usage graph.");
            }
            Save(window, path);
        }
        finally
        {
            window.Close();
            directory.Delete(recursive: true);
        }
    }

    private static void Save(FrameworkElement visual, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight),
            96, 96, Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = System.IO.File.Create(path);
        encoder.Save(stream);
    }

    private static void RenderModes(string path)
    {
        var list = new Controls.StackPanel();
        var panel = new Controls.Border
        {
            Background = new Media.SolidColorBrush(Media.Color.FromRgb(38, 40, 46)),
            Padding = new Thickness(26, 16, 26, 16),
            Child = list
        };
        var now = DateTimeOffset.Now;
        foreach (var mode in Enum.GetValues<DisplayMode>())
        {
            var vm = new OverlayViewModel(new AppSettings { DisplayMode = mode });
            vm.SetSnapshot(new LimitSnapshot([
                new("5h", 82, now.AddHours(2), 300), new("Week", 18, now.AddDays(3), 10080)
            ], null, null, null, null, null, now));
            var row = new Controls.StackPanel { Orientation = Controls.Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 5) };
            row.Children.Add(new Controls.TextBlock { Text = mode.Title(), Width = 140, FontSize = 16,
                Foreground = Media.Brushes.WhiteSmoke, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new IndicatorPanel { DataContext = vm });
            list.Children.Add(row);
        }
        panel.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        panel.Arrange(new Rect(panel.DesiredSize));
        panel.UpdateLayout();
        Save(panel, path);
    }
}
