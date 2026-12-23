using System.Collections.Concurrent;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace TeXSync.Rendering;

/// <summary>
/// Las fuentes que Office descarga para sí en Windows, sin instalarlas en el sistema: entre ellas Aptos, la de los
/// documentos nuevos de Word. Hay una carpeta por familia, con su nombre; se cargan al usarlas.
/// </summary>
public static class OfficeFonts
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "FontCache", "4", "CloudFonts");

    private static readonly ConcurrentDictionary<string, bool> Loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Familias que hay en este equipo.</summary>
    public static IEnumerable<string> Families
    {
        get
        {
            try
            {
                return OperatingSystem.IsWindows() && Directory.Exists(Folder) ? [.. Directory.EnumerateDirectories(Folder).Select(d => Path.GetFileName(d))] : [];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }

    /// <summary>Deja la familia disponible como si estuviera instalada, si Office la tiene y el sistema no.</summary>
    internal static void Load(string family) => Loaded.GetOrAdd(family, static name =>
    {
        if (!OperatingSystem.IsWindows() || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim('.', ' ').Length == 0
            || FontManager.Current.SystemFonts is not FontCollectionBase fonts
            || fonts.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        try
        {
            var folder = Path.Combine(Folder, name);
            foreach (var file in Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.ttf") : [])
            {
                // La letra sigue leyendo de aquí mientras se usa: en memoria, para no retener el archivo de Office.
                fonts.TryAddGlyphTypeface(new MemoryStream(File.ReadAllBytes(file)), out _);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    });
}
