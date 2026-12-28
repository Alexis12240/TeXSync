using System.Diagnostics;
using System.Runtime.InteropServices;
using TeXSync.Distribution;

namespace TeXSync.Tex;

/// <summary>De quién es el LaTeX que se usa.</summary>
public enum TexSource
{
    None,

    /// <summary>El pequeño que descargó TeXSync, en su carpeta. Crece con los paquetes que hagan falta.</summary>
    Own,

    /// <summary>Uno que ya estaba, como TeX Live o MiKTeX. Se usa, pero no se le cambia nada sin permiso.</summary>
    Installed,
}

/// <summary>
/// Los LaTeX del equipo: cuáles hay, cuál se usa, y cómo descargar uno pequeño si no hay. Es <see href="https://yihui.org/tinytex/">TinyTeX</see>,
/// una parte de TeX Live con lo más usado; no viene dentro de TeXSync, se baja de su sitio oficial y se comprueba.
/// </summary>
public static class TexEngine
{
    /// <summary>Lo que ocupa la descarga.</summary>
    public const long DownloadSize = 73_721_274;

    private const string Address = "https://github.com/rstudio/tinytex-releases/releases/download/v2026.12/TinyTeX-1-windows-v2026.12.exe";
    private const string Sha256 = "2fe98de937fbc12b3a39094b19165dfa4f8b03aced4d2152ecc35ccb4a7e4656";

    private static readonly SemaphoreSlim Installing = new(1);

    /// <summary>Se produce al instalarse o quitarse el LaTeX de TeXSync y al elegir otro, en cualquier hilo.</summary>
    public static event Action? Changed;

    /// <summary>La carpeta del LaTeX de TeXSync. No cambia al actualizar la app.</summary>
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "latex", "TinyTeX");

    /// <summary>Solo hay descarga preparada para Windows en procesadores x64 (o ARM, que los imita).</summary>
    public static bool CanInstall => OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture is Architecture.X64 or Architecture.Arm64;

    /// <summary>Lo elegido en la configuración; lo pone la app.</summary>
    public static TexChoices Choices
    {
        get;
        set
        {
            field = value;
            Changed?.Invoke();
        }
    } = TexChoices.None;

    public static TexSource Source => Current is not { } tex ? TexSource.None : tex.Kind == TexKind.Own ? TexSource.Own : TexSource.Installed;

    /// <summary>El de los documentos que no tienen uno propio; <c>null</c> si no hay ninguno en el equipo.</summary>
    public static TexDistribution? Current => For(null);

    /// <summary>El que toca a un documento: el suyo, el general o el primero que haya. Uno elegido que ya no está no cuenta.</summary>
    public static TexDistribution? For(string? document) => Choose(Distributions(), Choices, document);

    internal static TexDistribution? Choose(IReadOnlyList<TexDistribution> all, TexChoices choices, string? document) =>
        (document is not null && choices.Documents.TryGetValue(document, out var own) ? all.FirstOrDefault(t => t.Id == own) : null)
        ?? all.FirstOrDefault(t => t.Id == choices.General)
        ?? (all.Count > 0 ? all[0] : null);

    /// <summary>TeXSync puede agregarle y quitarle paquetes: es el suyo, o se le dio permiso.</summary>
    public static bool MayChange(TexDistribution tex)
    {
        ArgumentNullException.ThrowIfNull(tex);
        return tex.CanManage && (tex.Kind == TexKind.Own || Choices.Allowed.Contains(tex.Id));
    }

    /// <summary>Todos los que hay en el equipo; primero, el que se usa si no se elige otro.</summary>
    public static IReadOnlyList<TexDistribution> Distributions() => Distributions(Folder, KnownPlaces(), Environment.GetEnvironmentVariable("PATH"));

    internal static IReadOnlyList<TexDistribution> Distributions(string own, IEnumerable<string?> known, string? path)
    {
        // El de TeXSync, los del PATH y los que están en su sitio de siempre aunque no estén en el PATH.
        var folders = new[] { Programs(own) }.Concat(known.Take(1))
            .Concat((path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim('"')).Where(Path.IsPathFullyQualified))
            .Concat(known.Skip(1));
        return [.. folders.OfType<string>().Select(f => Path.TrimEndingDirectorySeparator(f)).Distinct(StringComparer.OrdinalIgnoreCase).Select(f => TexDistribution.At(f, own)).OfType<TexDistribution>().DistinctBy(t => t.Folder, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Dónde se instalan solos; primero TinyTeX.</summary>
    private static IEnumerable<string?> KnownPlaces()
    {
        if (!OperatingSystem.IsWindows())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return [Programs(Path.Combine(home, ".TinyTeX")), .. Years("/usr/local/texlive"), Path.Combine(home, "bin")];
        }

        var drive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        string[] miktex = [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)];
        return [Programs(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyTeX")), .. miktex.Select(f => Path.Combine(f, "MiKTeX", "miktex", "bin", "x64")), .. Years(Path.Combine(drive, "texlive"))];

        static IEnumerable<string?> Years(string place) => Directory.Exists(place) ? Directory.EnumerateDirectories(place).OrderDescending(StringComparer.Ordinal).Select(Programs) : [];
    }

    /// <summary>Dónde está un programa del LaTeX general, como <c>pdflatex</c> o <c>xelatex</c>; <c>null</c> si no está.</summary>
    public static string? Find(string program) => Current?.Find(program);

    /// <summary>La carpeta de los programas de una instalación: <c>bin/windows</c>, o la del sistema que sea.</summary>
    internal static string? Programs(string root)
    {
        var folder = Path.Combine(root, "bin");
        return Directory.Exists(folder) ? Directory.EnumerateDirectories(folder).FirstOrDefault() : null;
    }

    internal static bool IsOwn(string path) => path.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>El pequeño de TeXSync está instalado, aunque se use otro.</summary>
    public static bool HasOwn => Programs(Folder) is { } programs && TexDistribution.At(programs, Folder) is not null;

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
            if (HasOwn)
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
            Clean(temporary);
            TexManager.Discard(archive);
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
        TexCompiler.StopReady();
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

    /// <summary>LaTeX ya está puesto: lo que quede de prepararlo se borra la próxima vez.</summary>
    private static void Clean(string folder)
    {
        try
        {
            Remove(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // El antivirus puede estar mirándolo.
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
