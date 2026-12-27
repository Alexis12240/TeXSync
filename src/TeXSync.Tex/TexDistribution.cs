using System.Text.RegularExpressions;

namespace TeXSync.Tex;

/// <summary>Qué LaTeX es.</summary>
public enum TexKind
{
    /// <summary>El pequeño que descargó TeXSync, en su carpeta.</summary>
    Own,
    TinyTeX,
    TeXLive,
    MiKTeX,
}

/// <summary>Un LaTeX de este equipo.</summary>
/// <param name="Programs">La carpeta de sus programas.</param>
/// <param name="Root">La carpeta de toda la instalación, si TeXSync sabe administrar sus paquetes; si no, <c>null</c>.</param>
/// <param name="Year">El año o la versión, si se sabe.</param>
public sealed partial record TexDistribution(TexKind Kind, string Programs, string? Root, string? Year)
{
    /// <summary>Cómo se recuerda en los ajustes el de TeXSync: su carpeta no cambia, pero la de otro equipo sería otra.</summary>
    public const string OwnId = "TeXSync";

    private static readonly string[] Engines = ["pdflatex", "xelatex"];

    /// <summary>Con qué se recuerda cuál se eligió.</summary>
    public string Id => Kind == TexKind.Own ? OwnId : Programs;

    public string Name => Kind switch
    {
        TexKind.Own => "El pequeño de TeXSync",
        TexKind.TinyTeX => "TinyTeX",
        TexKind.TeXLive => "TeX Live",
        _ => "MiKTeX",
    } + (Year is null ? string.Empty : Kind == TexKind.Own ? $" ({Year})" : $" {Year}");

    /// <summary>La carpeta para enseñar y para abrir.</summary>
    public string Folder => Root ?? Programs;

    /// <summary>TeXSync sabe ver, agregar y quitar sus paquetes. Los de un LaTeX que vino con Linux los lleva el sistema.</summary>
    public bool CanManage => Root is not null || Kind == TexKind.MiKTeX;

    /// <summary>Dónde está uno de sus programas, como <c>pdflatex</c>; <c>null</c> si no lo tiene.</summary>
    public string? Find(string program)
    {
        var path = Path.Combine(Programs, Executable(program));
        return File.Exists(path) ? path : null;
    }

    private static string Executable(string program) => OperatingSystem.IsWindows() ? program + ".exe" : program;

    /// <summary>El que tiene sus programas en esa carpeta; <c>null</c> si ahí no hay LaTeX.</summary>
    internal static TexDistribution? At(string programs, string own)
    {
        string? latex;
        try
        {
            latex = Engines.Select(p => Path.Combine(programs, Executable(p))).FirstOrDefault(File.Exists);
            if (latex is null)
            {
                return null;
            }

            if (File.Exists(Path.Combine(programs, Executable("miktex"))))
            {
                var version = OperatingSystem.IsWindows() ? System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(programs, "miktex.exe")).ProductVersion : null;
                return new(TexKind.MiKTeX, programs, null, version is null ? null : Version().Match(version) is { Success: true } found ? found.Value : null);
            }

            // En Linux suele haber enlaces a los programas en una carpeta del PATH.
            var folder = File.ResolveLinkTarget(latex, returnFinalTarget: true) is { } real ? Path.GetDirectoryName(real.FullName)! : programs;
            foreach (var place in new[] { programs, folder }.Distinct())
            {
                if (Path.GetDirectoryName(Path.GetDirectoryName(place)) is { } root && File.Exists(Path.Combine(root, "tlpkg", "texlive.tlpdb")))
                {
                    var kind = root.Equals(own, StringComparison.OrdinalIgnoreCase) ? TexKind.Own
                        : Path.GetFileName(root).TrimStart('.').Equals("TinyTeX", StringComparison.OrdinalIgnoreCase) ? TexKind.TinyTeX
                        : TexKind.TeXLive;
                    return new(kind, place, root, YearOf(root));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null; // Una carpeta del PATH que no se puede leer.
        }

        return new(TexKind.TeXLive, programs, null, null);
    }

    private static string? YearOf(string root)
    {
        var file = Path.Combine(root, "release-texlive.txt");
        return File.Exists(file) && File.ReadLines(file).FirstOrDefault() is { } line && LiveYear().Match(line) is { Success: true } year ? year.Groups[1].Value : null;
    }

    [GeneratedRegex(@"version (\d{4})")]
    private static partial Regex LiveYear();

    [GeneratedRegex(@"\d+\.\d+")]
    private static partial Regex Version();
}

/// <summary>Lo que se eligió en la configuración.</summary>
/// <param name="General">El de todos los documentos, por su <see cref="TexDistribution.Id"/>; vacío, el que haya.</param>
/// <param name="Documents">El de algunos documentos, por su ruta.</param>
/// <param name="Allowed">Los que no son de TeXSync y se le permitió cambiar.</param>
public sealed record TexChoices(string General, IReadOnlyDictionary<string, string> Documents, IReadOnlySet<string> Allowed)
{
    public static TexChoices None { get; } = new(string.Empty, new Dictionary<string, string>(), new HashSet<string>());
}
