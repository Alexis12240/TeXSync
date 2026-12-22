using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;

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
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            AppBuilder.Configure<TeXSync.App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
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

    public static void Start() => _ = Platform.Value;

    /// <summary>Ejecuta una prueba con controles en el hilo de interfaz.</summary>
    public static void Run(Action test)
    {
        Start();
        Dispatcher.UIThread.Invoke(test);
    }
}
