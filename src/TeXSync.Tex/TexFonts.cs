using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Tex;

/// <summary>
/// Las fuentes de Windows y de Office, para XeLaTeX y LuaLaTeX: se usan donde están, sin copiarlas ni descargar otras. TinyTeX
/// solo mira la carpeta de fuentes de Windows; las que instaló una persona solo para sí y las que baja Office (Aptos, por
/// ejemplo) están en otras. pdfLaTeX no puede leerlas: usa las de sus paquetes.
/// </summary>
internal static partial class TexFonts
{
    /// <summary>Dónde las hay en este equipo.</summary>
    public static IReadOnlyList<string> Folders()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft");
        return [.. new[] { Environment.GetFolderPath(Environment.SpecialFolder.Fonts), Path.Combine(own, "Windows", "Fonts"), Path.Combine(own, "FontCache", "4", "CloudFonts") }.Where(Directory.Exists)];
    }

    /// <summary>Le dice a XeLaTeX dónde buscarlas, en los ajustes del LaTeX de TeXSync; los de otro LaTeX no se tocan.</summary>
    public static void Prepare(TexDistribution tex)
    {
        var folders = Folders();
        var file = Path.Combine(TexEngine.Folder, "texmf-var", "fonts", "conf", "fonts.conf");
        if (tex.Kind != TexKind.Own || folders.Count == 0 || !File.Exists(file))
        {
            return;
        }

        try
        {
            var before = File.ReadAllText(file);
            var fonts = Path.Combine(TexEngine.Folder, "texmf-dist", "fonts");
            var after = WithFolders(before, [.. folders, Path.Combine(fonts, "opentype"), Path.Combine(fonts, "truetype")]);
            if (after != before)
            {
                File.WriteAllText(file, after, new UTF8Encoding(false));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Otro documento está compilando: ya lo dejó hecho, o lo hará la próxima vez.
        }
    }

    /// <summary>Lo mismo para LuaLaTeX, que lo lee de <c>OSFONTDIR</c>; <c>null</c> si no hace falta decirle nada.</summary>
    public static string? ForLua(TexDistribution tex) => tex.Kind == TexKind.Own && Folders() is { Count: > 0 } folders
        ? string.Join(Path.PathSeparator, folders.Select(f => f.Replace('\\', '/') + "//"))
        : null;

    /// <summary>Los ajustes con esas carpetas y ninguna otra: las que traen son las del equipo donde se preparó TinyTeX.</summary>
    internal static string WithFolders(string settings, IReadOnlyList<string> folders)
    {
        var kept = Folder().Replace(settings, m => m.Value.StartsWith("<!--", StringComparison.Ordinal) ? m.Value : string.Empty);
        var ours = string.Concat(folders.Select(f => $"<dir>{SecurityElement.Escape(f.Replace('\\', '/'))}</dir>\n"));
        var at = kept.IndexOf("<fontconfig>", StringComparison.Ordinal);
        return at < 0 ? settings : kept.Insert(at + "<fontconfig>".Length, "\n" + ours.TrimEnd('\n'));
    }

    /// <summary>Una carpeta de los ajustes, con su renglón; o un comentario, que puede llevar carpetas de ejemplo.</summary>
    [GeneratedRegex(@"<!--.*?-->|\r?\n?<dir\b[^>]*>[^<]*</dir>", RegexOptions.Singleline)]
    private static partial Regex Folder();
}
