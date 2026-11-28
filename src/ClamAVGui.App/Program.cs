using Avalonia;
using ClamAVGui.App.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ClamAVGui.App;

internal class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--update-definitions"])
        {
            using var services = App.BuildServices();
            services.GetRequiredService<ApplicationMaintenance>().RunScheduledUpdateAsync().GetAwaiter().GetResult();
            return;
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
