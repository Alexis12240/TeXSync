using System.Diagnostics;
using System.Runtime.InteropServices;
using TeXSync.Distribution;

namespace TeXSync.Tex;

/// <summary>De quién es el LaTeX que hay en el equipo.</summary>
public enum TexSource
{
    None,

    /// <summary>El pequeño que descargó TeXSync, en su carpeta. Crece con los paquetes que hagan falta.</summary>
    Own,

    /// <summary>Uno que ya estaba, como TeX Live o MiKTeX. Se usa, pero no se le cambia nada.</summary>
    Installed,
}

/// <summary>
/// El LaTeX del equipo: dónde está, y cómo descargar uno pequeño si no hay. Es <see href="https://yihui.org/tinytex/">TinyTeX</see>,
/// una parte de TeX Live con lo más usado; no viene dentro de TeXSync, se baja de su sitio oficial y se comprueba.
/// </summary>
public static class TexEngine
{
    /// <summary>Lo que ocupa la descarga.</summary>
    public const long DownloadSize = 73_721_274;

    private const string Address = "https://github.com/rstudio/tinytex-releases/releases/download/v2026.12/TinyTeX-1-windows-v2026.12.exe";
    private const string Sha256 = "2fe98de937fbc12b3a39094b19165dfa4f8b03aced4d2152ecc35ccb4a7e4656";

    private static readonly SemaphoreSlim Installing = new(1);

    /// <summary>Se produce al instalarse o quitarse el LaTeX de TeXSync, en cualquier hilo.</summary>
    public static event Action? Changed;

    /// <summary>La carpeta del LaTeX de TeXSync. No cambia al actualizar la app.</summary>
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "latex", "TinyTeX");

    /// <summary>Solo hay descarga preparada para Windows en procesadores x64 (o ARM, que los imita).</summary>
    public static bool CanInstall => OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture is Architecture.X64 or Architecture.Arm64;

    public static TexSource Source => Find("pdflatex") is not { } path ? TexSource.None : IsOwn(path) ? TexSource.Own : TexSource.Installed;

    /// <summary>Dónde está un programa de LaTeX, como <c>pdflatex</c> o <c>xelatex</c>; <c>null</c> si no está.</summary>
    public static string? Find(string program) => Find(program, Folder, Environment.GetEnvironmentVariable("PATH"));

    internal static string? Find(string program, string own, string? path)
    {
        var name = OperatingSystem.IsWindows() ? program + ".exe" : program;
        string?[] folders =
        [
            Programs(own),
            OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyTeX", "bin", "windows") : null,
            .. (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim('"')).Where(Path.IsPathFullyQualified),
        ];
        return folders.OfType<string>().Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>La carpeta de los programas de una instalación: <c>bin/windows</c>, o la del sistema que sea.</summary>
    internal static string? Programs(string root)
    {
        var folder = Path.Combine(root, "bin");
        return Directory.Exists(folder) ? Directory.EnumerateDirectories(folder).FirstOrDefault() : null;
    }

    internal static bool IsOwn(string path) => path.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Descarga el LaTeX pequeño y lo deja listo. Se prepara en una carpeta aparte y se prueba antes de ponerlo en la suya, así
    /// que uno a medias no llega a usarse.
    /// </summary>
    /// <param name="progress">De 0 a 1.</param>
    public static async Task InstallAsync(IProgress<double>? progress = null, CancellationToken token = default)
    {
        if (!CanInstall)
        {
            throw new InvalidDataException("La descarga de LaTeX solo está preparada para Windows. Instala TeX Live y TeXSync lo encontrará.");
        }

        await Installing.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Source == TexSource.Own)
            {
                return;
            }

            var home = Path.GetDirectoryName(Folder)!;
            var archive = Path.Combine(home, "TinyTeX.exe");
            await Download.ToFileAsync(new Uri(Address), archive, DownloadSize, Sha256, new Part(progress, 0, 0.7), token).ConfigureAwait(false);

            var temporary = Path.Combine(home, "preparando");
            Remove(temporary);
            Directory.CreateDirectory(temporary);
            await TexProcess.RunAsync(archive, ["-y"], temporary, TimeSpan.FromMinutes(5), null, token).ConfigureAwait(false);
            progress?.Report(0.9);

            // El primer PDF prepara lo que falte; si no sale, no sirve de nada tenerlo.
            var prepared = Path.Combine(temporary, "TinyTeX");
            var test = Path.Combine(temporary, "prueba");
            Directory.CreateDirectory(test);
            await File.WriteAllTextAsync(Path.Combine(test, "a.tex"), "\\documentclass{article}\\begin{document}TeXSync\\end{document}", token).ConfigureAwait(false);
            var latex = Path.Combine(Programs(prepared) ?? throw new InvalidDataException("El LaTeX descargado no se pudo abrir."), "pdflatex.exe");
            await TexProcess.RunAsync(latex, ["-interaction=nonstopmode", "a.tex"], test, TimeSpan.FromMinutes(2), null, token).ConfigureAwait(false);
            if (!File.Exists(Path.Combine(test, "a.pdf")))
            {
                throw new InvalidDataException("El LaTeX descargado no funciona en este equipo.");
            }

            Remove(Folder);
            Directory.Move(prepared, Folder);
            Remove(temporary);
            File.Delete(archive);
            progress?.Report(1);
        }
        finally
        {
            Installing.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>Borra el LaTeX que descargó TeXSync, con sus paquetes. El que ya hubiera en el equipo no se toca.</summary>
    public static void Remove()
    {
        StopPrograms();
        Remove(Folder);
        Changed?.Invoke();
    }

    /// <summary>
    /// Cierra los programas de este LaTeX que sigan en marcha. Sin red, el gestor insiste unos minutos aunque TeXSync ya esté
    /// cerrado, y Windows no deja borrar la carpeta mientras tanto.
    /// </summary>
    private static void StopPrograms()
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path && IsOwn(path))
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                }
                catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Es del sistema o de otra persona, o se acaba de cerrar.
                }
            }
        }
    }

    private static void Remove(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Un trozo del progreso total.</summary>
    private sealed class Part(IProgress<double>? whole, double from, double to) : IProgress<double>
    {
        public void Report(double value) => whole?.Report(from + ((to - from) * value));
    }
}
