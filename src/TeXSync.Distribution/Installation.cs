using System.Diagnostics;
using System.IO.Compression;

namespace TeXSync.Distribution;

/// <summary>
/// La carpeta donde está instalado TeXSync. Una versión nueva se prepara entera al lado y luego se cambia una carpeta por la
/// otra: si algo falla o se apaga el equipo, queda la anterior.
/// </summary>
public sealed class Installation
{
    /// <summary>Dice que la carpeta la hizo el instalador, y su versión. Sin él, no se cambia ni se borra nada.</summary>
    private const string Mark = "texsync-instalado.txt";

    public Installation(string folder) => Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    /// <summary>En la carpeta del usuario: no hace falta ser administrador.</summary>
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TeXSync");

    public string Folder { get; }

    public string Program => Path.Combine(Folder, OperatingSystem.IsWindows() ? "TeXSync.exe" : "TeXSync");

    private string Next => Folder + ".nuevo";

    private string Previous => Folder + ".anterior";

    /// <summary>La versión instalada ahí; <c>null</c> si no hay.</summary>
    public AppVersion? Version =>
        File.Exists(Path.Combine(Folder, Mark)) && AppVersion.TryParse(File.ReadLines(Path.Combine(Folder, Mark)).FirstOrDefault(), out var version) ? version : null;

    /// <summary>La carpeta donde va TeXSync si se elige <paramref name="chosen"/>: una con otras cosas no se toca, va en una suya dentro.</summary>
    public static string FolderIn(string chosen)
    {
        var folder = new Installation(chosen);
        return folder.Version is null && Directory.Exists(folder.Folder) && Directory.EnumerateFileSystemEntries(folder.Folder).Any()
            ? Path.Combine(folder.Folder, "TeXSync")
            : folder.Folder;
    }

    /// <summary>Instala lo que hay en <paramref name="package"/>, un ZIP, o cambia por ello la versión que hubiera.</summary>
    /// <param name="progress">De 0 a 1.</param>
    /// <exception cref="IOException">No se pudo; sigue la versión que había.</exception>
    public void Install(Stream package, AppVersion version, IProgress<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(version);
        Recover();
        if (Version is null && Directory.Exists(Folder) && Directory.EnumerateFileSystemEntries(Folder).Any())
        {
            throw new IOException($"La carpeta {Folder} tiene otras cosas. Elige otra.");
        }

        Delete(Next);
        try
        {
            Extract(package, Next, progress);
            File.WriteAllText(Path.Combine(Next, Mark), $"{version}\n");
            var replaces = Directory.Exists(Folder);
            if (replaces)
            {
                Move(Folder, Previous);
            }

            try
            {
                Move(Next, Folder);
            }
            catch (IOException) when (replaces)
            {
                Move(Previous, Folder);
                throw;
            }
        }
        catch
        {
            Delete(Next);
            throw;
        }

        Delete(Previous);
    }

    /// <summary>Si la última vez se apagó el equipo entre un cambio y el otro, vuelve a poner la versión que había.</summary>
    internal void Recover()
    {
        if (!Directory.Exists(Previous))
        {
            return;
        }

        if (Directory.Exists(Folder))
        {
            Delete(Previous);
        }
        else
        {
            Directory.Move(Previous, Folder);
        }
    }

    /// <summary>
    /// Borra la carpeta cuando se cierre TeXSync, que está dentro. Solo la que hizo el instalador.
    /// </summary>
    public void RemoveOnExit()
    {
        if (Version is null)
        {
            return;
        }

        // Un programa no puede borrarse a sí mismo: lo hace la consola de Windows en cuanto se cierra. La ruta va en una
        // variable, para que ningún signo de su nombre se tome como parte de la orden.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = "/d /v:on /c \"for /l %i in (1,1,30) do if exist \"!TEXSYNC_CARPETA!\" (rmdir /s /q \"!TEXSYNC_CARPETA!\" 2>nul & ping -n 2 127.0.0.1 >nul)\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        start.Environment["TEXSYNC_CARPETA"] = Folder;
        Process.Start(start)?.Dispose();
    }

    /// <summary>Las ventanas de TeXSync abiertas desde esta carpeta, sin contar esta.</summary>
    public IReadOnlyList<Process> Running() =>
    [
        .. Process.GetProcessesByName("TeXSync").Where(process =>
        {
            try
            {
                return process.Id != Environment.ProcessId && string.Equals(process.MainModule?.FileName, Program, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return false; // Es de otro usuario, o se acaba de cerrar.
            }
        }),
    ];

    private static void Extract(Stream package, string folder, IProgress<double>? progress)
    {
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        var total = Math.Max(1, zip.Entries.Sum(e => e.Length));
        var done = 0L;
        var root = folder + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(folder);
        foreach (var entry in zip.Entries)
        {
            var path = Path.GetFullPath(Path.Combine(folder, entry.FullName));
            if (!path.StartsWith(root, StringComparison.Ordinal))
            {
                throw new InvalidDataException("El paquete de TeXSync está dañado.");
            }

            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(path);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
            progress?.Report((double)(done += entry.Length) / total);
        }
    }

    /// <summary>El antivirus o TeXSync, que se está cerrando, pueden tener un archivo cogido un momento.</summary>
    private static void Move(string from, string to) => Retry(() => Directory.Move(from, to));

    private static void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Retry(() => Directory.Delete(folder, recursive: true));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Son sobras: se borran la próxima vez.
        }
    }

    private static void Retry(Action action)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && tries < 20)
            {
                Thread.Sleep(250);
            }
        }
    }
}
