using System.Globalization;
using System.Text;

namespace TeXSync.Model;

/// <summary>El índice alfabético: los términos marcados en el documento, en orden, con sus páginas.</summary>
public static partial class Fields
{
    /// <summary>Un término y los que van debajo.</summary>
    private sealed class IndexTerm(string text)
    {
        public string Text { get; } = text;

        public List<IndexTerm> Children { get; } = [];

        /// <summary>Páginas sin repetir, en orden, y los envíos a otros términos.</summary>
        public List<(string Text, bool IsPage, RunFormat Format)> Places { get; } = [];

        public IndexTerm Child(string name)
        {
            if (Children.Find(c => c.Text == name) is not { } child)
            {
                Children.Add(child = new IndexTerm(name));
            }

            return child;
        }
    }

    /// <summary>
    /// Entradas del índice alfabético que pide el campo; si no cambia nada, los mismos objetos de antes. Conserva las
    /// secciones que Word pone alrededor para darle columnas.
    /// </summary>
    private static List<Block> IndexEntries(Document document, FieldCode code, string field, List<Block> old, Func<int, string?>? pageOf)
    {
        // Lo que no se sabe componer (varios índices, intervalos, una letra a otra) se queda como lo dejó Word.
        if (old.Count > 0 && ("bdfgoprs".Any(code.Has) || !old.TrueForAll(b => b is Paragraph)))
        {
            return old;
        }

        var before = old.Cast<Paragraph>().ToList();
        var opens = before.Count > 1 && before[0] is { Section: not null } && before[0].PlainText.Length == 0;
        var trails = before.Count > 1 && before[^1] is { Section: null } && before[^1].PlainText.Length == 0 && before[^2].Section is not null;
        var last = before.Count > 0 ? before[trails ? ^2 : ^1].Section : null;
        if (before.Count(p => p.Section is not null) > (opens ? 1 : 0) + (last is null ? 0 : 1))
        {
            return old;
        }

        var root = new IndexTerm(string.Empty);
        for (var b = 0; b < document.Blocks.Length; b++)
        {
            Collect(document.Blocks[b], b, root, pageOf);
        }

        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(document.Styles.DefaultParagraph.Language ?? string.Empty);
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.InvariantCulture;
        }

        var entries = new List<Paragraph>();
        var separator = (code.Value('e') ?? ", ").Replace("\\t", "\t", StringComparison.Ordinal);
        var between = code.Value('l') ?? ", ";
        var beforeSee = code.Value('k') ?? ". ";
        var initial = string.Empty;
        Write(root, 0);
        if (entries.Count == 0)
        {
            entries.Add(new Paragraph(null, [new TextRun("No se encontraron entradas de índice.")]) { Field = field });
        }

        var body = before.Skip(opens ? 1 : 0).SkipLast(trails ? 1 : 0).ToList();
        var same = body.Count == entries.Count && body.Zip(entries).All(p => p.First.StyleId == p.Second.StyleId
            && (pageOf is null ? p.First.PlainText.StartsWith(p.Second.PlainText, StringComparison.Ordinal) : p.First.PlainText == p.Second.PlainText));
        if (same)
        {
            return old;
        }

        if (last is not null)
        {
            entries[^1] = entries[^1] with { Section = last };
        }

        // Todos nuevos: el campo se abre en el primero y se cierra en el último.
        List<Block> result = [.. entries];
        if (opens)
        {
            result.Insert(0, new Paragraph(null, []) { Section = before[0].Section, Field = field });
        }

        if (trails)
        {
            result.Add(new Paragraph(null, []) { Field = field });
        }

        return result;

        void Write(IndexTerm parent, int level)
        {
            foreach (var term in parent.Children.OrderBy(c => c.Text, StringComparer.Create(culture, ignoreCase: true)).ThenBy(c => c.Text, StringComparer.Ordinal))
            {
                if (level == 0 && code.Value('h') is { } heading && !string.Equals(Initial(term.Text), initial, StringComparison.Ordinal))
                {
                    initial = Initial(term.Text);
                    entries.Add(new Paragraph(BuiltIn(document.Styles, "index heading", "IndexHeading"),
                        [new TextRun(heading.Replace("A", initial, StringComparison.OrdinalIgnoreCase), new RunFormat(Bold: true))]) { Field = field });
                }

                var depth = Math.Min(level + 1, 9).ToString(CultureInfo.InvariantCulture);
                var style = BuiltIn(document.Styles, "index " + depth, "Index" + depth);
                var inlines = new List<Inline> { new TextRun(term.Text) };
                for (var i = 0; i < term.Places.Count; i++)
                {
                    inlines.Add(new TextRun(!term.Places[i].IsPage ? beforeSee : i == 0 ? separator : between));
                    inlines.Add(new TextRun(term.Places[i].Text, term.Places[i].Format));
                }

                entries.Add(new Paragraph(style, [.. inlines])
                {
                    Field = field,
                    Format = document.Styles.Paragraphs.ContainsKey(style) ? ParagraphFormat.None : new ParagraphFormat(SpaceAfter: 0, LeftIndent: 11 * (level + 1), FirstLineIndent: -11),
                });
                Write(term, level + 1);
            }
        }
    }

    private static void Collect(Block block, int top, IndexTerm root, Func<int, string?>? pageOf)
    {
        if (block is Table table)
        {
            foreach (var inner in table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks))
            {
                Collect(inner, top, root, pageOf);
            }
        }
        else if (block is Paragraph paragraph)
        {
            foreach (var entry in paragraph.Inlines.OfType<IndexEntry>().Where(e => !e.Levels.IsEmpty && e.Wrapper?.Is(Wrapper.Deletion) != true))
            {
                var term = entry.Levels.Aggregate(root, (parent, name) => parent.Child(name));
                var place = entry.See ?? pageOf?.Invoke(top);
                if (!string.IsNullOrEmpty(place) && !term.Places.Exists(p => p.Text == place))
                {
                    term.Places.Add((place, entry.See is null, new RunFormat(entry.BoldPage, entry.ItalicPage)));
                }
            }
        }
    }

    /// <summary>La letra bajo la que va un término: sin acento, y en mayúscula.</summary>
    private static string Initial(string term)
    {
        var letter = term.Normalize(NormalizationForm.FormD).FirstOrDefault(char.IsLetterOrDigit);
        return letter == default ? "#" : char.ToUpperInvariant(letter).ToString();
    }
}
