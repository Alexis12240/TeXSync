using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        TeXSync.App.KeptPdfs.Folder = Directory.CreateTempSubdirectory("texsync-pdf-").FullName;
        TeXSync.App.FaultReports.Mailbox = null; // Ninguna prueba manda nada al de verdad.
        TeXSync.App.FaultReports.Folder = Directory.CreateTempSubdirectory("texsync-reportes-").FullName;
        TeXSync.App.MyTemplates.Folder = Directory.CreateTempSubdirectory("texsync-plantillas-").FullName;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            AppBuilder.Configure<TeXSync.App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithEmojiFont()
                .SetupWithoutStarting();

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

    private static readonly MouseDevice Mouse = new();

    public static void Start() => _ = Platform.Value;

    /// <summary>
    /// Un clic con su hora, como los de Windows, que lleva la de cuando se pulsó. <c>MouseDown</c> le pone la de cuando se
    /// atiende: en una máquina cargada, los dos clics seguidos de una prueba dejaban de ser un doble clic.
    /// </summary>
    /// <param name="time">En milisegundos.</param>
    /// <param name="held">Lo que pasa antes de soltar.</param>
    public static void Click(Window window, Point at, ulong time, Action? held = null)
    {
        Send(RawPointerEventType.LeftButtonDown);
        held?.Invoke();
        Send(RawPointerEventType.LeftButtonUp);

        void Send(RawPointerEventType type)
        {
            Dispatcher.UIThread.RunJobs();
            window.PlatformImpl!.Input!(new RawPointerEventArgs(Mouse, time, (IInputRoot)window.GetPresentationSource()!, type, at, RawInputModifiers.None));
        }
    }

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
