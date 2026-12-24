using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Reflection;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Latin Modern, la letra de LaTeX, que va dentro de TeXSync (carpeta <c>LatinModern</c>, con su licencia). Cada tamaño óptico
/// es una familia con el nombre que le dan Windows y Word: <c>LM Roman 10</c> para un texto de 10 u 11 puntos, <c>LM Roman 12</c>
/// para uno de 12 o un título, <c>LM Roman 8</c> para una nota.
/// </summary>
internal static class LatinModern
{
    /// <summary>Los archivos de cada familia, sin extensión.</summary>
    private static readonly FrozenDictionary<string, string[]> Files = new Dictionary<string, string[]>
    {
        ["LM Roman 5"] = ["lmroman5-regular", "lmroman5-bold"],
        ["LM Roman 6"] = ["lmroman6-regular", "lmroman6-bold"],
        ["LM Roman 7"] = ["lmroman7-regular", "lmroman7-bold", "lmroman7-italic"],
        ["LM Roman 8"] = ["lmroman8-regular", "lmroman8-bold", "lmroman8-italic"],
        ["LM Roman 9"] = ["lmroman9-regular", "lmroman9-bold", "lmroman9-italic"],
        ["LM Roman 10"] = ["lmroman10-regular", "lmroman10-bold", "lmroman10-italic", "lmroman10-bolditalic"],
        ["LM Roman 12"] = ["lmroman12-regular", "lmroman12-bold", "lmroman12-italic"],
        ["LM Roman 17"] = ["lmroman17-regular"],
        ["LM Roman Slanted 8"] = ["lmromanslant8-regular"],
        ["LM Roman Slanted 9"] = ["lmromanslant9-regular"],
        ["LM Roman Slanted 10"] = ["lmromanslant10-regular", "lmromanslant10-bold"],
        ["LM Roman Slanted 12"] = ["lmromanslant12-regular"],
        ["LM Roman Slanted 17"] = ["lmromanslant17-regular"],
        ["LM Roman Caps 10"] = ["lmromancaps10-regular", "lmromancaps10-oblique"],
        ["LM Mono 8"] = ["lmmono8-regular"],
        ["LM Mono 9"] = ["lmmono9-regular"],
        ["LM Mono 10"] = ["lmmono10-regular", "lmmono10-italic"],
        ["LM Mono 12"] = ["lmmono12-regular"],
        ["LM Mono Slanted 10"] = ["lmmonoslant10-regular"],
        ["LM Sans 8"] = ["lmsans8-regular", "lmsans8-oblique"],
        ["LM Sans 9"] = ["lmsans9-regular", "lmsans9-oblique"],
        ["LM Sans 10"] = ["lmsans10-regular", "lmsans10-bold", "lmsans10-oblique", "lmsans10-boldoblique"],
        ["LM Sans 12"] = ["lmsans12-regular", "lmsans12-oblique"],
        ["LM Sans 17"] = ["lmsans17-regular", "lmsans17-oblique"],
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<string> Families => Files.Keys;

    /// <summary>Añade la familia a las del sistema; falso si no es de estas.</summary>
    public static bool Load(string family, FontCollectionBase fonts)
    {
        if (!Files.TryGetValue(family, out var files))
        {
            return false;
        }

        var faces = new Dictionary<(bool Bold, bool Italic), GlyphTypeface>();
        foreach (var file in files)
        {
            if (fonts.TryAddGlyphTypeface(new MemoryStream(Read(file)), out var face))
            {
                faces[(IsBold(file), IsItalic(file))] = face;
            }
        }

        // La negrita o la cursiva que no existe se saca de la que hay, como en Word: si no, Avalonia pondría otra letra.
        foreach (var (bold, italic) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            if (faces.ContainsKey((bold, italic)))
            {
                AddAs(faces[(bold, italic)]);
            }
            else if (faces.TryGetValue((bold, false), out var near) || faces.TryGetValue((false, italic), out near) || faces.TryGetValue((false, false), out near))
            {
                var simulated = (bold && near.Weight < FontWeight.Bold ? FontSimulations.Bold : 0) | (italic ? FontSimulations.Oblique : 0);
                AddAs(new GlyphTypeface(near.PlatformTypeface, simulated));
            }

            void AddAs(GlyphTypeface face) =>
                fonts.TryAddGlyphTypeface(face, new FontCollectionKey(italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal, FontStretch.Normal));
        }

        return true;
    }

    /// <summary>
    /// Un documento con las letras de LaTeX que usa entre sus recursos, para que al guardarlo en Word vayan dentro: así se ve igual
    /// en un equipo que no las tiene.
    /// </summary>
    public static Document Embed(Document document)
    {
        var styles = document.Styles;
        var used = new HashSet<(string Family, bool Bold, bool Italic)>();
        void Use(string? family, bool bold, bool italic)
        {
            if (family is not null && Files.ContainsKey(family))
            {
                used.Add((family, bold, italic));
            }
        }

        void Visit(IEnumerable<Block> blocks)
        {
            foreach (var block in blocks)
            {
                if (block is Table table)
                {
                    Visit(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks));
                }
                else if (block is Paragraph paragraph)
                {
                    var style = styles.Resolve(paragraph);
                    Use(style.FontFamily, style.Bold, style.Italic);
                    foreach (var format in paragraph.Inlines.OfType<TextRun>().Select(r => r.Format))
                    {
                        Use(format.Font ?? style.FontFamily, style.Bold || format.Bold, style.Italic || format.Italic);
                    }

                    Visit(paragraph.Inlines.OfType<Note>().SelectMany(n => n.Blocks));
                }
            }
        }

        Visit(document.Blocks);
        foreach (var story in new[] { document.Headers.Header, document.Headers.Footer }.OfType<HeaderFooter>())
        {
            Visit(story.Blocks);
        }

        // La cara que no existe la saca Word de la normal, como aquí.
        var files = used.Select(u => (u.Family, u.Bold, u.Italic, File: Files[u.Family].FirstOrDefault(f => IsBold(f) == u.Bold && IsItalic(f) == u.Italic)))
            .Where(u => u.File is not null).Concat(used.Select(u => u.Family).Distinct().Select(f => (Family: f, Bold: false, Italic: false, File: (string?)Files[f][0]))).Distinct().ToList();
        return files.Count == 0 ? document : document with
        {
            Resources = new ResourceSet(document.Resources.Ids.ToImmutableDictionary(id => id, id => document.Resources.Find(id)!)
                .SetItems(files.Select(f => KeyValuePair.Create(EmbeddedFont.IdOf(f.Family, f.Bold, f.Italic), new Resource(EmbeddedFont.ContentType, Read(f.File!)))))),
        };
    }

    private static bool IsBold(string file) => file.Contains("bold", StringComparison.Ordinal);

    /// <summary>La inclinada no es la cursiva: es la letra normal de su familia.</summary>
    private static bool IsItalic(string file) => file.EndsWith("italic", StringComparison.Ordinal) || file.EndsWith("oblique", StringComparison.Ordinal);

    /// <summary>El archivo de la letra, con los trazos que se pueden incrustar en un PDF y en Word.</summary>
    private static byte[] Read(string file) => Converted.GetOrAdd(file, Convert);

    private static readonly ConcurrentDictionary<string, byte[]> Converted = new(StringComparer.Ordinal);

    private static byte[] Convert(string file)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"LatinModern.{file}.otf") ?? throw new InvalidOperationException(file);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return TrueTypeFont.From(bytes);
    }
}
