using Avalonia.Controls;
using Avalonia.Interactivity;
using ClamAVGui.App.ViewModels;

namespace ClamAVGui.App.Views;

public partial class MainWindow : Window
{
    private TrayIcon? _tray;
    private bool _closing;
    private bool _readyToClose;
    public Func<Task>? PrepareCloseAsync { get; init; }

    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) => _tray?.Dispose();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _readyToClose || e.CloseReason == WindowCloseReason.OSShutdown) return;
        if (_closing)
        {
            e.Cancel = true;
            return;
        }

        if (e.IsProgrammatic || e.CloseReason != WindowCloseReason.WindowClosing ||
            DataContext is not MainViewModel { Settings.MinimizeOnCloseEnabled: true } vm)
        {
            if (PrepareCloseAsync == null) return;
            e.Cancel = true;
            _closing = true;
            IsEnabled = false;
            FinishClosingAsync();
            return;
        }

        e.Cancel = true;
        // A Linux desktop may not have a status notifier host. Keep a taskbar entry
        // so the window is always recoverable in that case.
        if (!vm.Settings.HasTray)
        {
            WindowState = WindowState.Minimized;
            return;
        }

        if (_tray == null)
        {
            var show = new NativeMenuItem("Open ClamAV GUI");
            show.Click += (_, _) => RestoreWindow();
            var exit = new NativeMenuItem("Exit");
            exit.Click += (_, _) => Close();
            _tray = new TrayIcon
            {
                ToolTipText = "ClamAV GUI",
                Icon = Icon,
                Menu = new NativeMenu { Items = { show, exit } }
            };
            _tray.Clicked += (_, _) => RestoreWindow();
        }
        _tray.IsVisible = true;
        Hide();
    }

    private async void FinishClosingAsync()
    {
        // Leave the original Closing callback before requesting the final close.
        await Task.Yield();
        try { await PrepareCloseAsync!().WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Console.Error.WriteLine($"Shutdown cleanup failed. {ex.Message}"); }
        _readyToClose = true;
        Close();
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if (_tray != null) _tray.IsVisible = false;
    }

    private void ExitApplication(object? sender, RoutedEventArgs e) => Close();
}
