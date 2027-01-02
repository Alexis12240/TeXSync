using System.Collections.Immutable;
using System.Text;

namespace TeXSync.Model;

/// <summary>Clases de contenido que se cuentan para saber si una conversión las conserva.</summary>
public enum ContentKind
{
    Words,
    Headings,
    Lists,
    Tables,
    Pictures,
    Equations,
    Notes,
    Comments,
    Links,
}

/// <summary>Contenido que había antes de una conversión y no después.</summary>
/// <param name="Count">Cuánto falta.</param>
/// <param name="Total">Cuánto había.</param>
/// <param name="Example">Algunas de las palabras que faltan; <c>null</c> en las demás clases.</param>
public sealed record ContentLoss(ContentKind Kind, int Count, int Total, string? Example = null)
{
    /// <summary>La pérdida en palabras de quien usa la app, como «2 de 5 notas».</summary>
    public string Text => $"{Count} de {Total} {Kind switch
    {
        ContentKind.Words => "palabras",
        ContentKind.Headings => "títulos",
        ContentKind.Lists => "elementos de lista",
        ContentKind.Tables => "tablas",
        ContentKind.Pictures => "imágenes y gráficos",
        ContentKind.Equations => "ecuaciones",
        ContentKind.Notes => "notas",
        ContentKind.Comments => "comentarios",
        _ => "vínculos",
    }}";
}

/// <summary>
/// Inventario de un documento: sus palabras y cuántos títulos, tablas, imágenes, ecuaciones... tiene, sin importar de qué
/// formato vino ni dónde está cada cosa. Comparar el de antes y el de después de una conversión dice qué se perdió.
/// </summary>
public sealed class DocumentContents
{
    private readonly Dictionary<string, int> _words = new(StringComparer.Ordinal);
    private readonly int[] _counts = new int[Enum.GetValues<ContentKind>().Length];
    private readonly Document _document;
    private int _mainTitles;

    private DocumentContents(Document document) => _document = document;

    public int this[ContentKind kind] => _counts[(int)kind];

    public static DocumentContents Of(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var contents = new DocumentContents(document);
        contents.Read(document.Blocks);
        return contents;
    }

    /// <summary>Lo que tiene este y no llegó a <paramref name="after"/>, de más a menos importante.</summary>
    public ImmutableArray<ContentLoss> MissingFrom(DocumentContents after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var losses = ImmutableArray.CreateBuilder<ContentLoss>();
        var missing = _words.Select(w => (w.Key, Count: w.Value - after._words.GetValueOrDefault(w.Key))).Where(w => w.Count > 0).ToList();
        if (missing.Count > 0)
        {
            losses.Add(new ContentLoss(ContentKind.Words, missing.Sum(w => w.Count), this[ContentKind.Words], string.Join(", ", missing.Take(8).Select(w => w.Key))));
        }

        foreach (var kind in Enum.GetValues<ContentKind>().Where(k => k != ContentKind.Words && this[k] > after[k]))
        {
            // El título de la primera diapositiva puede ser el del documento, que no abre una sección.
            var missed = this[kind] - after[kind] - (kind == ContentKind.Headings ? after._mainTitles : 0);
            if (missed > 0)
            {
                losses.Add(new ContentLoss(kind, missed, this[kind]));
            }
        }

        return losses.ToImmutable();
    }

    /// <summary>
    /// Da por conservadas las palabras de <paramref name="text"/>: un dibujo escrito en LaTeX lleva su texto en el código, que no se
    /// lee como contenido.
    /// </summary>
    public DocumentContents WithText(string text)
    {
        AddWords(text);
        return this;
    }

    private void Read(ImmutableArray<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph { PlainText: var title } repeated when title == _title && IsTitle(repeated):
                    AddWords(repeated.Notes);
                    break; // Varias diapositivas seguidas con el mismo título son una sola sección en un artículo.
                case { Field: not null }:
                    break; // Un índice o una bibliografía se rehacen: no son contenido propio.
                case Paragraph paragraph:
                    Read(paragraph);
                    break;
                case Table table:
                    _counts[(int)ContentKind.Tables]++;
                    foreach (var cell in table.Rows.SelectMany(r => r.Cells))
                    {
                        ReadInside(cell.Blocks);
                    }

                    break;
                default:
                    AddWords(block.PlainText);
                    break;
            }
        }
    }

    /// <summary>Lo de una celda o un cuadro, donde un estilo de título solo es aspecto: no abre una sección.</summary>
    private void ReadInside(ImmutableArray<Block> blocks)
    {
        var inside = _inside;
        _inside = true;
        Read(blocks);
        _inside = inside;
    }

    private bool _inside;

    /// <summary>El título de la última diapositiva.</summary>
    private string? _title;

    private bool IsTitle(Paragraph paragraph) => _document.Kind == DocumentKind.Presentation && paragraph.StyleId == Slides.TitleStyle;

    private void Read(Paragraph paragraph)
    {
        _title = IsTitle(paragraph) ? paragraph.PlainText : _title;
        var text = new StringBuilder();
        string? link = null;
        foreach (var inline in paragraph.Inlines)
        {
            var target = LinkOf(inline.Wrapper);
            if (target is not null && target != link)
            {
                _counts[(int)ContentKind.Links]++;
            }

            link = target;
            switch (inline)
            {
                case { Wrapper: { } wrapper } when wrapper.Is(Wrapper.Deletion):
                    break; // Está borrado, aunque aún se pueda recuperar.
                case TextRun { Format.Hidden: true }:
                    break;
                case { Field: not null }:
                    text.Append(' '); // Un número de página o de figura se calcula al mostrarlo.
                    break;
                case TextRun run:
                    text.Append(run.Text);
                    break;
                case Equation:
                    _counts[(int)ContentKind.Equations]++;
                    text.Append(' ');
                    break;
                case Image:
                    _counts[(int)ContentKind.Pictures]++;
                    break;
                case Note note:
                    _counts[(int)ContentKind.Notes]++;
                    Read(note.Blocks);
                    break;
                case Comment:
                    _counts[(int)ContentKind.Comments]++;
                    break;
                case PreservedInline { Shape: { } shape }:
                    Read(shape);
                    break;
                case PreservedInline { Kind: not PreservedInline.Citation } preserved:
                    text.Append(preserved.Text);
                    break;
            }
        }

        var written = text.ToString();
        AddWords(written);
        AddWords(paragraph.Notes);
        if (!string.IsNullOrWhiteSpace(written))
        {
            var style = _document.Styles.Resolve(paragraph.StyleId);
            var heading = (style.HeadingLevel ?? style.UnlistedLevel) is not null || paragraph.StyleId == Slides.TitleStyle;
            _mainTitles += paragraph.StyleId == "Title" ? 1 : 0;
            _counts[(int)ContentKind.Headings] += heading && !_inside ? 1 : 0;
            _counts[(int)ContentKind.Lists] += (paragraph.List ?? style.List) is { } item && item != ListItem.None && !heading ? 1 : 0;
        }
    }

    private void Read(Shape shape)
    {
        foreach (var leaf in shape.Leaves())
        {
            _counts[(int)ContentKind.Pictures] += leaf.Picture is not null || leaf.Chart is not null ? 1 : 0;
            if (leaf.Role == SlideRole.Title)
            {
                var title = string.Join('\n', leaf.Blocks.Select(b => b.PlainText)).Trim();
                if (title == _title || title.Length == 0)
                {
                    continue;
                }

                _title = title;
                _counts[(int)ContentKind.Headings]++;
            }

            if (leaf.Role != SlideRole.Footer)
            {
                ReadInside(leaf.Blocks);
            }
        }
    }

    private static string? LinkOf(Wrapper? wrapper) =>
        wrapper is null ? null : wrapper is { Kind: Wrapper.Link, Target: { Length: > 0 } target } ? target : LinkOf(wrapper.Outer);

    /// <summary>Palabras de dos letras o más: los números y signos sueltos cambian de sitio o se recalculan.</summary>
    private void AddWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var start = -1;
        var plain = text.Replace("\u00AD", string.Empty, StringComparison.Ordinal).Normalize(NormalizationForm.FormKC);
        for (var i = 0; i <= plain.Length; i++)
        {
            if (i < plain.Length && (char.IsLetter(plain[i]) || char.IsSurrogate(plain[i])))
            {
                start = start < 0 ? i : start;
                continue;
            }

            if (start >= 0 && i - start > 1)
            {
                var word = plain[start..i].ToUpperInvariant();
                _words[word] = _words.GetValueOrDefault(word) + 1;
                _counts[(int)ContentKind.Words]++;
            }

            start = -1;
        }
    }
}
