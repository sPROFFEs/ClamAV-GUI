using Avalonia.Controls;
using Avalonia.Interactivity;
using ClamAVGui.App.ViewModels;
using ClamAVGui.Core.Models;

namespace ClamAVGui.App.Views;

public partial class ScanView : UserControl
{
    private ScanResultsWindow? _resultsWindow;

    public ScanView()
    {
        InitializeComponent();
    }

    private void OnProgressPanelSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var wide = this.FindControl<ScrollViewer>("WideProgress");
        var compact = this.FindControl<ScrollViewer>("CompactProgress");
        if (wide is null || compact is null) return;

        // Leave room for the table columns and its vertical scrollbar.
        var useCompactLayout = e.NewSize.Width < 680;
        wide.IsVisible = !useCompactLayout;
        compact.IsVisible = useCompactLayout;
    }
    private void OnPopOutClick(object? sender, RoutedEventArgs e)
    {
        if (_resultsWindow != null)
        {
            _resultsWindow.Activate();
            return;
        }
        _resultsWindow = new ScanResultsWindow { DataContext = DataContext };
        _resultsWindow.Closed += (_, _) => _resultsWindow = null;
        if (TopLevel.GetTopLevel(this) is Window owner) _resultsWindow.Show(owner);
        else _resultsWindow.Show();
    }

    private async void OnRemoveTargetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ScanTarget target } && DataContext is ScanViewModel vm)
            await vm.RemoveTargetAsync(target);
    }

    private void OnQuarantineClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DisplayScanResult item && DataContext is ScanViewModel vm)
        {
            vm.QuarantineItemCommand.Execute(item);
        }
    }

    private void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DisplayScanResult item && DataContext is ScanViewModel vm)
        {
            vm.OpenContainingFolderCommand.Execute(item);
        }
    }
}
