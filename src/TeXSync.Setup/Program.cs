using Avalonia;
using TeXSync.Distribution;

namespace TeXSync.Setup;

internal static class Program
{
    /// <summary>Lo abre la app para actualizarse: no pregunta nada y al acabar la vuelve a abrir.</summary>
    public const string Update = "--actualizar";

    /// <summary>Instala sin ventana y dice cómo fue con el código de salida. Para administrar equipos y para las pruebas.</summary>
    private const string Silent = "--silencioso";

    [STAThread]
    public static int Main(string[] args)
    {
        if (!args.Contains(Silent))
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        var setup = new Setup();
        try
        {
            if (Array.IndexOf(args, "--carpeta") is >= 0 and var at && at + 1 < args.Length)
            {
                setup.Folder = args[at + 1];
            }

            setup.DesktopShortcut = false;
            setup.Install();
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine(Installation.Explain(exception, setup.Folder));
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
