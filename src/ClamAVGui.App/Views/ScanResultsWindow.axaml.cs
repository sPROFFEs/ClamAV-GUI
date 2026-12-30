using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClamAVGui.App.ViewModels;

namespace ClamAVGui.App.Views;

public partial class ScanResultsWindow : Window
{
    private readonly DispatcherTimer _followTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private List<DisplayScanResult>? _lastResults;

    public ScanResultsWindow()
    {
        InitializeComponent();
        _followTimer.Tick += (_, _) => FollowLatest();
        Opened += (_, _) => _followTimer.Start();
        Closed += (_, _) => _followTimer.Stop();
    }

    private void FollowLatest()
    {
        if (DataContext is not ScanViewModel vm) return;
        var autoScroll = this.FindControl<CheckBox>("AutoScroll");
        if (autoScroll?.IsChecked != true)
        {
            _lastResults = null;
            return;
        }
        if (ReferenceEquals(_lastResults, vm.DetailedResults)) return;
        _lastResults = vm.DetailedResults;
        if (_lastResults.Count > 0)
            this.FindControl<ListBox>("ResultsList")?.ScrollIntoView(_lastResults[0]);
    }

    private void OnQuarantineClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DisplayScanResult item } && DataContext is ScanViewModel vm)
            vm.QuarantineItemCommand.Execute(item);
    }

    private void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DisplayScanResult item } && DataContext is ScanViewModel vm)
            vm.OpenContainingFolderCommand.Execute(item);
    }
}
