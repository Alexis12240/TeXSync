using Avalonia;
using TeXSync.Rendering;

namespace TeXSync.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // También la usa el diseñador de XAML.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithEmojiFont().LogToTrace();
}
