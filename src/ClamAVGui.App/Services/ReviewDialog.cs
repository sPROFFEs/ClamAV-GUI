using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;

namespace ClamAVGui.App.Services;

internal static class ReviewDialog
{
    // Closing the window or pressing Escape always cancels the action.
    public static async Task<bool> ShowAsync(string title, string details, string? action = null)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
            { MainWindow: { } owner }) return false;

        var window = new Window
        {
            Title = title,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = action == null ? 630 : 480,
            Height = action == null ? 500 : 260,
            MinWidth = 360,
            MinHeight = 210,
            ShowInTaskbar = false
        };
        var body = new DockPanel { Margin = new Thickness(22) };
        var heading = new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeight.SemiBold };
        DockPanel.SetDock(heading, Dock.Top);
        body.Children.Add(heading);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancel = new Button { Content = action == null ? "Close" : "Cancel", IsCancel = true, Classes = { "clamav-secondary" } };
        cancel.Click += (_, _) => window.Close(false);
        buttons.Children.Add(cancel);
        if (action != null)
        {
            var confirm = new Button { Content = action, Classes = { "clamav-danger" } };
            confirm.Click += (_, _) => window.Close(true);
            buttons.Children.Add(confirm);
        }
        DockPanel.SetDock(buttons, Dock.Bottom);
        body.Children.Add(buttons);
        body.Children.Add(new ScrollViewer
        {
            Margin = new Thickness(0, 16),
            Content = new SelectableTextBlock { Text = details, TextWrapping = TextWrapping.Wrap, LineHeight = 21 }
        });
        window.Content = body;
        return await window.ShowDialog<bool>(owner);
    }
}
