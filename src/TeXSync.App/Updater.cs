using System.Diagnostics;
using Avalonia.Threading;
using TeXSync.Distribution;

namespace TeXSync.App;

/// <summary>Qué hace TeXSync cuando sale una versión nueva.</summary>
internal enum UpdateMode
{
    /// <summary>Avisa, y se descarga si se le dice.</summary>
    Notify,

    /// <summary>La descarga sola y avisa cuando está lista para poner.</summary>
    Download,

    /// <summary>No busca nada hasta que se le pide.</summary>
    Manual,
}

internal enum UpdateState
{
    /// <summary>Todavía no se ha buscado.</summary>
    Unknown,
    Checking,
    UpToDate,
    Available,
    Downloading,

    /// <summary>Descargada y comprobada: falta reiniciar.</summary>
    Ready,
    Failed,
}

/// <summary>
/// Las actualizaciones de la app, una sola vez para todas las ventanas: busca en el canal elegido, descarga el instalador y lo
/// abre al cerrarse TeXSync. Nunca se reinicia sin que se le diga.
/// </summary>
internal static class Updater
{
    private static readonly string Folder = Path.Combine(UserFolder.Local, "actualizaciones");
    private static readonly DispatcherTimer Clock = new() { Interval = TimeSpan.FromHours(4) };

    private static string? _installer;
    private static bool _restarts;

    /// <summary>Cambió algo de lo de abajo. Llega en el hilo de la interfaz.</summary>
    public static event Action? Changed;

    public static UpdateState State { get; private set; }

    /// <summary>La versión que se ofrece; <c>null</c> si no hay ninguna más nueva.</summary>
    public static Release? Offer { get; private set; }

    /// <summary>La última que ofrece el canal, aunque sea más vieja que esta.</summary>
    public static AppVersion? Newest { get; private set; }

    public static string? Problem { get; private set; }

    public static double Progress { get; private set; }

    public static DateTimeOffset? CheckedAt { get; private set; }

    /// <summary>La puso el instalador. La de quien desarrolla TeXSync, por ejemplo, no se actualiza sola.</summary>
    public static bool IsInstalled { get; } = OperatingSystem.IsWindows() && new Installation(AppContext.BaseDirectory).Version is not null;

    /// <summary>Hay algo que enseñar fuera de la configuración: una versión nueva que no se ha dejado para luego.</summary>
    public static bool HasNews => State is UpdateState.Available or UpdateState.Ready && Offer is { } offer && Settings.DismissedUpdate != $"{offer.Version} {State}";

    /// <summary>Busca al rato de abrir la app, para no estorbar, y cada pocas horas si sigue abierta.</summary>
    public static void Start()
    {
        if (!IsInstalled || !Updates.AreSetUp)
        {
            return;
        }

        Clock.Tick += (_, _) => Automatic();
        Clock.Start();
        DispatcherTimer.RunOnce(Automatic, TimeSpan.FromSeconds(8));

        static void Automatic()
        {
            if (Settings.Updates != UpdateMode.Manual)
            {
                _ = CheckAsync();
            }
        }
    }

    public static async Task CheckAsync()
    {
        if (State is UpdateState.Checking or UpdateState.Downloading)
        {
            return;
        }

        var before = State;
        Set(UpdateState.Checking);
        var channel = Settings.Channel;
        try
        {
            var latest = await Updates.LatestAsync(channel);
            CheckedAt = DateTimeOffset.Now;
            Newest = latest?.Number;
            var offer = latest is not null && latest.Number > AppVersion.Current ? latest : null;
            if (before == UpdateState.Ready && offer is not null && offer.Sha256 == Offer?.Sha256)
            {
                Set(UpdateState.Ready);
                return;
            }

            Offer = offer;
            Set(offer is null ? UpdateState.UpToDate : UpdateState.Available);
            if (offer is not null && Settings.Updates == UpdateMode.Download && IsInstalled)
            {
                await DownloadAsync();
            }
        }
        catch (Exception exception) when (Distribution.Download.IsExpected(exception))
        {
            if (before == UpdateState.Ready)
            {
                Set(before); // La que ya está descargada se puede poner sin Internet.
            }
            else
            {
                Fail(exception, "No se pudo buscar");
            }
        }

        if (channel != Settings.Channel)
        {
            _ = CheckAsync(); // Se cambió de canal mientras.
        }
    }

    public static async Task DownloadAsync()
    {
        if (Offer is not { } offer || State is UpdateState.Downloading or UpdateState.Ready)
        {
            return;
        }

        Progress = 0;
        Set(UpdateState.Downloading);
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (State == UpdateState.Downloading && value - Progress >= 0.01)
                {
                    Progress = value;
                    Changed?.Invoke();
                }
            });
            _installer = await Updates.FetchAsync(offer, Folder, progress);
            Set(UpdateState.Ready);
        }
        catch (Exception exception) when (Distribution.Download.IsExpected(exception))
        {
            Fail(exception, "No se pudo descargar");
        }
    }

    /// <summary>Cierra las ventanas, que preguntan por lo que no esté guardado, y al salir pone la versión nueva.</summary>
    public static void Restart(IReadOnlyList<MainWindow> windows)
    {
        if (State != UpdateState.Ready)
        {
            return;
        }

        _restarts = true;
        foreach (var window in windows)
        {
            window.Close();
        }
    }

    /// <summary>Alguien prefirió seguir con su documento: la versión nueva espera.</summary>
    public static void CancelRestart() => _restarts = false;

    /// <summary>Se llama al cerrarse la app.</summary>
    public static void Finish()
    {
        if (_restarts && _installer is { } installer && File.Exists(installer))
        {
            try
            {
                Process.Start(new ProcessStartInfo(installer, ["--actualizar"]) { UseShellExecute = false, WorkingDirectory = Folder })?.Dispose();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // El antivirus pudo quitarlo: la próxima vez se vuelve a descargar.
            }
        }
    }

    public static void Dismiss()
    {
        if (Offer is { } offer)
        {
            Settings.DismissedUpdate = $"{offer.Version} {State}";
            Changed?.Invoke();
        }
    }

    private static void Fail(Exception exception, string what)
    {
        Problem = $"{what}: {SystemErrors.Reason(exception)}";
        Set(UpdateState.Failed);
    }

    private static void Set(UpdateState state)
    {
        State = state;
        Changed?.Invoke();
    }
}
