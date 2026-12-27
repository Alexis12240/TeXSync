using Avalonia;
using TeXSync.Distribution;
using TeXSync.Rendering;

namespace TeXSync.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        FrameLog.Moment("empieza el programa");
        Installation.LeaveFolder(AppContext.BaseDirectory);

        // Sin preguntar, para quien administra equipos y para las pruebas del instalador.
        if (args is [UninstallWindow.Option, "--silencioso"])
        {
            return UninstallWindow.Remove() is null ? 0 : 1;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // También la usa el diseñador de XAML.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithEmojiFont().LogToTrace();
}
