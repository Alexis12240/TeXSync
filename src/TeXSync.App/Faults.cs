using System.Globalization;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace TeXSync.App;

/// <summary>
/// Un error que nadie esperaba no cierra TeXSync: lo que se estaba haciendo no se hace, pero los documentos siguen abiertos, y antes de
/// nada se escriben sus copias de recuperación. Solo si falla sin parar se deja cerrar, ya con las copias hechas.
/// </summary>
internal static class Faults
{
    /// <summary>Más errores que estos en <see cref="Span"/> no son una orden que falló: es algo que falla en cada cuadro.</summary>
    private const int Limit = 10;

    private const long MaxLog = 200_000;

    private static readonly TimeSpan Span = TimeSpan.FromSeconds(10);
    private static readonly Queue<DateTime> Recent = new();

    /// <summary>Qué falló y dónde, para poder arreglarlo. Solo se queda en este equipo.</summary>
    private static string LogFile => Path.Combine(UserFolder.Local, "errores.txt");

    public static void Watch(IClassicDesktopStyleApplicationLifetime desktop)
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log(e.Exception);
            e.Handled = Survives([.. desktop.Windows.OfType<MainWindow>()], DateTime.UtcNow);
        };

        // Fuera del hilo de la interfaz no se puede evitar que se cierre; sí llevarse antes las copias.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                return; // Ya pasó por arriba.
            }

            Log(e.ExceptionObject);
            try
            {
                Dispatcher.UIThread.Invoke(() => KeepCopies(desktop.Windows.OfType<MainWindow>()), DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(10));
            }
            catch (Exception)
            {
                // Se cierra igual.
            }
        };
    }

    /// <summary>Guarda las copias y dice si se puede seguir. Mientras se arma la primera ventana, no: se quedaría a medias para siempre.</summary>
    internal static bool Survives(IReadOnlyList<MainWindow> windows, DateTime now)
    {
        KeepCopies(windows);
        Recent.Enqueue(now);
        while (now - Recent.Peek() > Span)
        {
            Recent.Dequeue();
        }

        if (Recent.Count > Limit || !windows.Any(w => w.IsBuilt))
        {
            return false;
        }

        foreach (var window in windows.Where(w => w.IsBuilt))
        {
            window.SayFault();
        }

        return true;
    }

    private static void KeepCopies(IEnumerable<MainWindow> windows)
    {
        foreach (var window in windows.Where(w => w.IsBuilt))
        {
            window.WriteRecovery();
        }
    }

    private static void Log(object fault)
    {
        try
        {
            Directory.CreateDirectory(UserFolder.Local);
            if (new FileInfo(LogFile) is { Exists: true, Length: > MaxLog })
            {
                File.Delete(LogFile);
            }

            File.AppendAllText(LogFile, string.Create(CultureInfo.InvariantCulture, $"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss}, TeXSync {typeof(Faults).Assembly.GetName().Version}\n{fault}\n"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Sin poder anotarlo se sigue igual.
        }
    }
}
