using Avalonia.Controls;
using Avalonia.Interactivity;
using ClamAVGui.App.ViewModels;

namespace ClamAVGui.App.Views;

public partial class SchedulerView : UserControl
{
    public SchedulerView()
    {
        InitializeComponent();
    }

    private void OnRemoveTargetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && DataContext is SchedulerViewModel vm)
            vm.RemoveTargetCommand.Execute(path);
    }
}