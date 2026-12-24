using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Microsoft.Win32;

namespace TeXSync.Rendering;

/// <summary>
/// Las fuentes que Office descarga para sí en Windows, sin instalarlas en el sistema: entre ellas Aptos, la de los
/// documentos nuevos de Word. Hay una carpeta por familia, con su nombre; se cargan al usarlas.
/// </summary>
public static class OfficeFonts
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "FontCache", "4", "CloudFonts");

    private static readonly ConcurrentDictionary<string, Lazy<string?>> Loaded = new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>
    /// La primera de esas familias que haya. Toda letra se pide por aquí: Avalonia recuerda la que puso en lugar de una que
    /// no encontró, y cargarla después ya no la cambia.
    /// </summary>
    public static FontFamily Family(params IEnumerable<string> names)
    {
        return new FontFamily(string.Join(", ", names.SelectMany(name => Load(name) is { } own ? new[] { name, own } : [name]).ToList()));
    }

    /// <summary>Deja la familia disponible como si estuviera instalada, si Office la tiene y el sistema no.</summary>
    /// <returns>
    /// El nombre con el que queda si no es el suyo: Office descarga cada variante por separado, y de una familia puede tener solo
    /// la mediana o la negrita, que dentro del archivo se llama de otro modo. Entonces se usa la más cercana a la normal.
    /// </returns>
    /// <remarks>Quien la pide mientras otro hilo la carga espera a que esté entera: con solo la negrita leída, el texto mediría otra cosa.</remarks>
    private static string? Load(string family) => Loaded.GetOrAdd(family, static name => new Lazy<string?>(() => Read(name))).Value;

    private static string? Read(string name)
    {
        if (!OperatingSystem.IsWindows() || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim('.', ' ').Length == 0
            || FontManager.Current.SystemFonts is not FontCollectionBase fonts
            || fonts.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        try
        {
            var read = new List<GlyphTypeface>();
            var folder = Path.Combine(Folder, name);
            foreach (var file in Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.ttf") : Installed(name))
            {
                // La letra sigue leyendo de aquí mientras se usa: en memoria, para no retener el archivo de Office.
                if (fonts.TryAddGlyphTypeface(new MemoryStream(File.ReadAllBytes(file)), out var typeface) && typeface is not null)
                {
                    read.Add(typeface);
                }
            }

            return read.Exists(t => t.FamilyName.Equals(name, StringComparison.OrdinalIgnoreCase)) ? null
                : read.MinBy(t => (t.Style != FontStyle.Normal, Math.Abs((int)t.Weight - (int)FontWeight.Normal)))?.FamilyName;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Archivos de una familia que el sistema tiene pero agrupa dentro de otra, y Avalonia no encuentra por su nombre: Arial Black
    /// es para él una variante de Arial, y Word la pide como familia.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> Installed(string name)
    {
        var files = new List<string>();
        foreach (var root in (RegistryKey[])[Registry.LocalMachine, Registry.CurrentUser])
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            foreach (var variant in (string[])["", " Bold", " Italic", " Bold Italic"])
            {
                if (key?.GetValue($"{name}{variant} (TrueType)") is string file)
                {
                    files.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file));
                }
            }
        }

        return files.Where(File.Exists);
    }
}
