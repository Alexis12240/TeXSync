using System.Collections.Concurrent;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace TeXSync.Rendering;

/// <summary>
/// Las fuentes que Office descarga para sí en Windows, sin instalarlas en el sistema: entre ellas Aptos, la de los
/// documentos nuevos de Word. Hay una carpeta por familia, con su nombre; se cargan al usarlas. Por aquí se piden también las
/// que lleva TeXSync (<see cref="LatinModern"/>).
/// </summary>
public static class OfficeFonts
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "FontCache", "4", "CloudFonts");

    private static readonly ConcurrentDictionary<string, Lazy<bool>> Loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Familias que hay en este equipo.</summary>
    public static IEnumerable<string> Families
    {
        get
        {
            try
            {
                return OperatingSystem.IsWindows() && Directory.Exists(Folder) ? [.. LatinModern.Families, .. Directory.EnumerateDirectories(Folder).Select(d => Path.GetFileName(d))] : LatinModern.Families;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return LatinModern.Families;
            }
        }
    }

    /// <summary>
    /// La primera de esas familias que haya. Toda letra se pide por aquí: Avalonia recuerda la que puso en lugar de una que
    /// no encontró, y cargarla después ya no la cambia.
    /// </summary>
    public static FontFamily Family(params IEnumerable<string> names)
    {
        var all = names.ToList();
        all.ForEach(Load);
        return new FontFamily(string.Join(", ", all));
    }

    /// <summary>Deja la familia disponible como si estuviera instalada, si Office la tiene y el sistema no.</summary>
    /// <remarks>Quien la pide mientras otro hilo la carga espera a que esté entera: con solo la negrita leída, el texto mediría otra cosa.</remarks>
    private static void Load(string family) => _ = Loaded.GetOrAdd(family, static name => new Lazy<bool>(() => Read(name))).Value;

    private static bool Read(string name)
    {
        if (FontManager.Current.SystemFonts is not FontCollectionBase fonts || fonts.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (LatinModern.Load(name, fonts))
        {
            return true;
        }

        if (!OperatingSystem.IsWindows() || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim('.', ' ').Length == 0)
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
    }
}
