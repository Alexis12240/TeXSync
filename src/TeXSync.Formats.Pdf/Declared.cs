using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Lo que el propio archivo dice de su contenido: los títulos de sus marcadores y las etiquetas de su estructura (ADR-0045). Manda
/// sobre lo que se deduce de la forma, pero solo si es de fiar: hay programas que etiquetan cualquier cosa como título o cada
/// renglón como un párrafo.
/// </summary>
internal sealed partial class Declared
{
    private readonly Dictionary<PageContent, Dictionary<string, int>> _marks = new(ReferenceEqualityComparer.Instance);

    private Declared()
    {
    }

    /// <summary>Los títulos llevan su etiqueta, y es de fiar: lo que no la lleva no lo es.</summary>
    public bool HasTitles { get; private init; }

    /// <summary>Los párrafos llevan cada uno la suya.</summary>
    public bool HasParagraphs { get; private init; }

    /// <summary>Las listas también: un guion o un número sueltos no empiezan ninguna.</summary>
    public bool HasLists { get; private init; }

    /// <summary>Hay marcadores bastantes para que sean los títulos del documento.</summary>
    public bool HasOutline { get; private init; }

    public static Declared Of(IReadOnlyList<PageContent> pages, IReadOnlyList<(int Level, string Title, int Page)> outline)
    {
        var rows = pages.SelectMany(p => p.Texts).Where(r => r.Tag is not null).ToList();
        var letters = rows.Sum(LengthOf);
        var titles = rows.Where(r => IsTitle(r.Tag!)).GroupBy(r => r.Tag!).ToList();
        var texts = rows.Where(r => r.Tag!.Type is "P").GroupBy(r => r.Tag!).ToList();
        var usual = rows.GroupBy(r => LookOf(r)).MaxBy(g => g.Sum(LengthOf))?.Key;
        var hasTitles = titles.Count > 0 && titles.SelectMany(t => t).Sum(LengthOf) < letters * 0.35 && titles.Count(t => t.Sum(LengthOf) > 200) * 3 < titles.Count
            && titles.Count(t => LookOf(t.First()) != usual || (t.Sum(LengthOf) < 100 && t.Last().Text[^1] is not ('.' or ',' or ';')) || HasOwn(outline, t)) * 3 >= titles.Count * 2;

        // Quien da una etiqueta a cada renglón no dice dónde acaba un párrafo, y quien da la misma a toda la página, tampoco.
        var pairs = pages.SelectMany(p => PageContent.Stretches(p.Rows)).SelectMany(s => s.Zip(s.Skip(1))).Where(p => p.First is { Block: null, Tag.Type: "P" } && p.Second is { Block: null, Tag.Type: "P" } && FollowsOn(p.First, p.Second)).ToList();
        var hasParagraphs = texts.Count > 0 && pairs.Count(p => p.First.Tag != p.Second.Tag) <= pairs.Count * 0.2 && texts.Where(t => t.Sum(LengthOf) > 3000).SelectMany(t => t).Sum(LengthOf) < letters * 0.2;

        // Con un solo marcador de primer nivel, el del título del documento, los capítulos son los del segundo.
        var least = outline.Count(o => o.Level == 1) == 1 && outline.Count > 2 && outline[0].Level == 1 ? 1 : 0;
        var declared = new Declared
        {
            HasTitles = hasTitles,
            HasParagraphs = hasParagraphs,
            HasLists = rows.Count(r => ItemOf(r.Tag) is not null) is > 1 and var items && items < rows.Count * 0.9,
            HasOutline = outline.Count > 2,
        };
        foreach (var (level, title, page) in outline.Where(o => o.Page <= pages.Count))
        {
            var known = declared._marks.TryGetValue(pages[page - 1], out var own) ? own : declared._marks[pages[page - 1]] = new(StringComparer.Ordinal);
            foreach (var key in new[] { KeyOf(title), KeyOf(Bare(title)) }.Where(k => k.Length > 0))
            {
                known.TryAdd(key, Math.Max(level - least, 0));
            }
        }

        return declared;

        static int LengthOf(Row row) => row.Words.Sum(w => w.Letters.Count);
        static (double, bool, bool, string) LookOf(Row row) => row.Words[^1].Main is var main ? (Math.Round(main.Size), main.Font.Bold, main.Font.Italic, main.Color) : default;
        static bool HasOwn(IReadOnlyList<(int Level, string Title, int Page)> outline, IEnumerable<Row> rows) => KeyOf(string.Join(' ', rows.Select(r => r.Text))) is var key && outline.Any(o => KeyOf(o.Title) == key);

        // Una frase que sigue en el renglón de abajo: ni acaba en punto ni la otra empieza en mayúscula.
        static bool FollowsOn(Row row, Row next) => next.Baseline - row.Baseline is > 0 and var step && step < row.Size * 2 && Math.Abs(row.Size - next.Size) < 0.5 && row.Words.Count > 4
            && row.Text[^1] is not ('.' or ':' or ';' or '!' or '?') && char.IsLower(next.Text[0]) && next.Left < row.Left + 1;
    }

    // ---------------------------------------------------------------- Etiquetas

    /// <summary>La etiqueta del párrafo, el título o la celda en la que está un trozo de texto.</summary>
    public static PdfTag? BlockOf(PdfTag? tag) => tag?.Up.FirstOrDefault(t => IsTitle(t) || t.Type is "P" or "LI" or "LBody" or "TD" or "TH" or "Caption" or "TOCI" or "Note" or "FENote" or "Code" or "BlockQuote");

    public static bool IsTitle(PdfTag tag) => tag.Type is ['H'] or ['H', >= '1' and <= '9'] or "Title" || (tag.Type == "P" && tag.Name.Equals("Title", StringComparison.OrdinalIgnoreCase));

    /// <summary>El elemento de lista en el que está; <c>null</c> si en ninguno, o si lo está la tabla que lo contiene.</summary>
    public static PdfTag? ItemOf(PdfTag? tag) => tag?.Up.TakeWhile(t => t.Type is not ("TD" or "TH" or "Table")).FirstOrDefault(t => t.Type == "LI");

    /// <summary>El nivel de un elemento, desde 0: las listas que tiene por encima de la suya.</summary>
    public static int DepthOf(PdfTag item) => item.Up.TakeWhile(t => t.Type is not ("TD" or "TH" or "Table")).Count(t => t.Type == "L") - 1;

    public static PdfTag? TableOf(PdfTag? tag) => tag?.Up.LastOrDefault(t => t.Type == "Table");

    public static PdfTag? FormulaOf(PdfTag? tag) => tag?.Up.FirstOrDefault(t => t.Type == "Formula");

    // ---------------------------------------------------------------- Títulos

    /// <summary>El nivel de un título, desde 1; 0 si es el del documento y <c>null</c> si el archivo no dice que lo sea.</summary>
    public int? LevelOf(PageContent page, TextPiece text) => HasTitles && text.Rows[0].Tag is { } tag && IsTitle(tag) ? tag.Type is ['H', var digit] ? digit - '0' : tag.Type == "H" ? MarkOf(page, text.Text) ?? 1 : 0
        : HasTitles ? null : MarkOf(page, text.Text);

    private int? MarkOf(PageContent page, string text) => _marks.TryGetValue(page, out var own) && (own.TryGetValue(KeyOf(text), out var level) || own.TryGetValue(KeyOf(Bare(text)), out level)) ? level : null;

    /// <summary>Los renglones que forman desde aquí un título; 0 si no empieza ninguno.</summary>
    public int TitleAt(PageContent page, IReadOnlyList<Row> rows, int at)
    {
        const int most = 6;
        if (rows[at] is not { Block: null } first)
        {
            return 0;
        }

        if (HasTitles)
        {
            return first.Tag is { } tag && IsTitle(tag) ? rows.Skip(at).Take(most).TakeWhile(r => r.Block is null && r.Tag == tag).Count() : 0;
        }

        if (!_marks.ContainsKey(page))
        {
            return 0;
        }

        var text = new StringBuilder();
        for (var n = 0; n < most && at + n < rows.Count && rows[at + n].Block is null; n++)
        {
            text.Append(n > 0 ? " " : string.Empty).Append(rows[at + n].Text);
            if (MarkOf(page, text.ToString()) is not null)
            {
                return n + 1;
            }
        }

        return 0;
    }

    /// <summary>Un título sin nada que cambie entre el marcador y la página: ni espacios, ni signos, ni ligaduras.</summary>
    public static string KeyOf(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Where(char.IsLetterOrDigit));

    private static string Bare(string title) => Numbering.Replace(title, string.Empty);

    /// <summary>El número de un título, que muchos marcadores no llevan.</summary>
    [GeneratedRegex(@"^\s*((chapter|section|part|appendix|cap[ií]tulo|secci[oó]n|parte|ap[eé]ndice|anexo|kapitel)\s+)?([\dIVX]+|[A-Z])([.\d]*)[.:)]?\s+(?=\S)", RegexOptions.IgnoreCase)]
    private static partial Regex Numbering { get; }

    // ---------------------------------------------------------------- Párrafos y listas

    /// <summary>¿Sigue un renglón el párrafo del anterior? <c>null</c> si el archivo no lo dice.</summary>
    public bool? Continues(Row last, Row row, double edge)
    {
        if (last.Tag is not { } above || row.Tag is not { } tag || (IsTitle(above) || IsTitle(tag) ? !HasTitles : !HasParagraphs))
        {
            return null;
        }

        if (above != tag)
        {
            return false;
        }

        // Un salto de renglón dentro de un párrafo no lo parte, pero aquí cada renglón se ve donde estaba: eso lo decide la forma.
        return last.Right + (row.Words[0].Right - row.Words[0].Left) + (row.Size * 0.35) < edge - 1 ? null : true;
    }

    /// <summary>La viñeta o el número con el que empieza un renglón, si es el primero de un elemento de lista.</summary>
    /// <param name="previous">El renglón de antes, por si ya es del mismo.</param>
    public Marker? MarkerOf(Row row, Row? previous)
    {
        var read = Marker.Of(row);
        if (!HasLists || row.Tag is null)
        {
            return read;
        }

        if (ItemOf(row.Tag) is not { } item)
        {
            // Lo que un programa escribe a mano, como «a)», no lo etiqueta: solo cuenta si los demás de su tabla tampoco lo están.
            return TableOf(row.Tag) is null && HasParagraphs ? null : read;
        }

        var isLabelled = row.Words.Count > 1 && row.Words[0].Letters[0].Glyph.Tag?.Up.TakeWhile(t => t != item).Any(t => t.Type == "Lbl") == true;
        return previous is not null && ItemOf(previous.Tag) == item && !isLabelled ? null
            : (read ?? (isLabelled ? Marker.Labelled(row.Words[0].Text) : null)) is { } marker ? marker with { Level = DepthOf(item), IsDeclared = isLabelled } : null;
    }
}
