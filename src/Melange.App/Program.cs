using Avalonia;
using Melange.App.Services;
using Velopack;

namespace Melange.App;

internal static class Program
{
    // Avalonia is not ready before Main: nothing that touches it may run in static constructors.
    [STAThread]
    public static int Main(string[] args)
    {
        // The installer and the updater also start Melange, for a moment, with their own arguments: this answers them
        // and exits. It also installs a downloaded update, which closes every open Melange, so not while one is.
        VelopackApp.Build().SetAutoApplyOnStartup(!RunningCopies.Others()).Run();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
