using Avalonia;
using ClamAVGui.App.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ClamAVGui.App;

internal class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        CrashLog.Install();
        if (args is ["--update-definitions"])
        {
            try
            {
                using var services = App.BuildServices();
                var success = services.GetRequiredService<ApplicationMaintenance>().RunScheduledUpdateAsync().GetAwaiter().GetResult();
                Environment.ExitCode = success ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                Environment.ExitCode = 1;
            }
            return;
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
                CompositionMode = [Win32CompositionMode.RedirectionSurface],
                ShouldRenderOnUIThread = true
            })
            .WithInterFont()
            .LogToTrace();
}
