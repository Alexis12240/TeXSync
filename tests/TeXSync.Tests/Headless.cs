using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>
/// Plataforma de Avalonia sin ventanas, con Skia real: mide texto y decodifica imágenes igual que la app.
/// Se inicia en un hilo de interfaz propio con su bucle de mensajes. La maquetación funciona desde cualquier
/// hilo; los controles se crean y usan dentro de <see cref="Run"/>.
/// </summary>
internal static class Headless
{
    private static readonly Lazy<bool> Platform = new(() =>
    {
        // Nada de lo que escriben las pruebas va con los documentos de quien las corre.
        TeXSync.App.ProjectFile.HistoryFolder = Directory.CreateTempSubdirectory("texsync-historial-").FullName;
        TeXSync.App.MainWindow.RecoveryFolder = Directory.CreateTempSubdirectory("texsync-recuperacion-").FullName;
        TeXSync.App.MainWindow.SettingsFolder = Directory.CreateTempSubdirectory("texsync-ajustes-").FullName;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            AppBuilder.Configure<TeXSync.App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithEmojiFont()
                .SetupWithoutStarting();

            // Los subrayados comunes de Avalonia son del primer hilo que los usa: en la app, siempre el de interfaz.
            _ = Avalonia.Media.TextDecorations.Underline;
            Window.WindowOpenedEvent.AddClassHandler(typeof(Window), (sender, _) => Opened!.Add((Window)sender!));
            ready.Set();
            Dispatcher.UIThread.MainLoop(CancellationToken.None);
        })
        {
            IsBackground = true,
            Name = "Avalonia",
        };
        thread.Start();
        ready.Wait();
        return true;
    });

    /// <summary>Las clases corren a la vez: sin turnos, al esperar una prueba se colaría otra y le quitaría el foco.</summary>
    private static readonly Lock Turn = new();

    private static readonly List<Window> Opened = [];

    public static void Start() => _ = Platform.Value;

    /// <summary>Ejecuta una prueba con controles en el hilo de interfaz.</summary>
    public static void Run(Action test)
    {
        Start();
        lock (Turn)
        {
            Dispatcher.UIThread.Invoke(() =>
            {
                try
                {
                    test();
                }
                finally
                {
                    // Una ventana que se queda abierta se dibuja también en los cuadros de las demás pruebas, y las retrasa.
                    Opened.ForEach(w => w.Hide());
                    Opened.Clear();
                }
            });
        }
    }
}
