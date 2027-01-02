using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Microsoft.Win32;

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

    private static readonly ConcurrentDictionary<string, Lazy<string?>> Loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Las familias del sistema. Se leen una vez y antes de pedir ninguna letra: Avalonia apunta entre ellas también las que buscó
    /// y no encontró.
    /// </summary>
    private static readonly Lazy<HashSet<string>> SystemFamilies = new(() => FontManager.Current.SystemFonts.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));

    private static int _collections;

    /// <summary>
    /// La fuente de los emoji. Sin decirla, Avalonia toma la primera ya cargada que los tenga: tras abrir un documento con
    /// Segoe UI Symbol, todos los emoji salían en blanco y negro.
    /// </summary>
    public static AppBuilder WithEmojiFont(this AppBuilder builder) => builder.With(new FontManagerOptions
    {
        FontFallbacks =
        [
            new FontFallback
            {
                FontFamily = new FontFamily(OperatingSystem.IsWindows() ? "Segoe UI Emoji" : OperatingSystem.IsMacOS() ? "Apple Color Emoji" : "Noto Color Emoji"),
                UnicodeRange = UnicodeRange.Parse("U+1F300-1FAFF"),
            },
        ],
    });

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

    /// <summary>¿Está en este equipo?</summary>
    public static bool IsInstalled(string name) => SystemFamilies.Value.Contains(name);

    /// <summary>Todas las familias con las que se puede escribir: las del sistema, las de Office y las de TeXSync.</summary>
    public static IReadOnlyCollection<string> All => [.. SystemFamilies.Value, .. Families];

    /// <summary>
    /// Lo que un renglón sencillo de una letra sube y baja de su línea base, y el ancho de cada signo, respecto a su tamaño; <c>null</c>
    /// si el equipo no tiene ni esa ni otra que mida lo mismo.
    /// </summary>
    public static (double Above, double Below, Func<string, double?> Advance)? Measure(string family, bool bold, bool italic)
    {
        var names = Model.Fonts.WithSubstitutes(family).ToList();
        if (!names.Exists(n => Load(n) is not null || SystemFamilies.Value.Contains(n)))
        {
            return null;
        }

        var glyphs = new Typeface(Family(names), italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal).GlyphTypeface;
        var (above, below, _) = FontAscent.Of(glyphs);
        double em = glyphs.Metrics.DesignEmHeight;
        return (above, below, text => glyphs.CharacterToGlyphMap.TryGetGlyph(char.ConvertToUtf32(text, 0), out var glyph) && glyph != 0 && glyphs.TryGetHorizontalGlyphAdvance(glyph, out var advance) ? advance / em : null);
    }

    /// <summary>
    /// La primera de esas familias que haya. Toda letra se pide por aquí: Avalonia recuerda la que puso en lugar de una que
    /// no encontró, y cargarla después ya no la cambia.
    /// </summary>
    public static FontFamily Family(params IEnumerable<string> names) => Known.GetOrAdd(string.Join(", ", names), static (_, names) => new FontFamily(string.Join(", ", names.Select(name => Load(name) ?? name))), names);

    /// <summary>Cada párrafo pide la suya, y Avalonia las crea de una en una aunque se maquete en varios hilos.</summary>
    private static readonly ConcurrentDictionary<string, FontFamily> Known = new(StringComparer.Ordinal);

    /// <summary>Carga la familia si Office la tiene y el sistema no.</summary>
    /// <returns>Cómo pedírsela a Avalonia, o <c>null</c> si basta con su nombre.</returns>
    /// <remarks>Quien la pide mientras otro hilo la carga espera a que esté entera: con solo la negrita leída, el texto mediría otra cosa.</remarks>
    private static string? Load(string family) => Loaded.GetOrAdd(family, static name => new Lazy<string?>(() => Read(name))).Value;

    private static string? Read(string name)
    {
        if (SystemFamilies.Value.Contains(name))
        {
            return null;
        }

        if (LatinModern.Families.Contains(name))
        {
            var ours = NewCollection();
            _ = LatinModern.Load(name, ours);
            FontManager.Current.AddFontCollection(ours);
            return $"{ours.Key}#{name}";
        }

        if (!OperatingSystem.IsWindows() || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim('.', ' ').Length == 0)
        {
            return null;
        }

        try
        {
            var fonts = NewCollection();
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

            if (read.Count == 0)
            {
                return null;
            }

            // Office descarga cada variante por separado, y de una familia puede tener solo la mediana o la negrita, que dentro del
            // archivo se llama de otro modo: entonces se usa la más cercana a la normal.
            var own = read.Find(t => t.FamilyName.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? read.MinBy(t => (t.Style != FontStyle.Normal, Math.Abs((int)t.Weight - (int)FontWeight.Normal)))!;
            FontManager.Current.AddFontCollection(fonts);
            return $"{fonts.Key}#{own.FamilyName}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Collection NewCollection() => new(new Uri($"fonts:texsync{Interlocked.Increment(ref _collections)}"));

    /// <summary>
    /// Una familia, aparte de las del sistema: allí, los archivos de Aptos Display también dan nombre a Aptos, y la que se
    /// cargara después se quedaría con esas letras; y una variante que no está se cambia por otra familia y no por la más parecida.
    /// </summary>
    private sealed class Collection(Uri key) : FontCollectionBase
    {
        public override Uri Key => key;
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
