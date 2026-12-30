using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClamAVGui.App.ViewModels;
using ClamAVGui.App.Views;
using ClamAVGui.Platform.Interfaces;
using Moq;
using Xunit;

namespace ClamAVGui.App.Tests;

public class SchedulerViewTests
{
    [Fact]
    public void RendersAndRemovesSavedTargets()
    {
        AppBuilder.Configure<Application>().UseHeadless(new AvaloniaHeadlessPlatformOptions())
            .SetupWithoutStarting();
        Application.Current!.Styles.Add(new FluentTheme());

        var vm = new SchedulerViewModel(Mock.Of<ISchedulerService>(), null!, null!, null!);
        var path = Path.Combine(Path.GetTempPath(), "scheduled target");
        vm.ScheduledTargets.Add(path);
        var view = new SchedulerView { DataContext = vm };
        var window = new Window { Width = 900, Height = 700, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var remove = view.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, "Remove"));
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(vm.ScheduledTargets);
        }
        finally { window.Close(); }
    }
}