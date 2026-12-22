using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>Convierte las piezas de las páginas en un documento con estilos, listas y tablas.</summary>
internal sealed partial class DocumentBuilder
{
    private const double Tolerance = 0.08; // Dos tamaños de letra que se diferencian en menos son el mismo.

    private readonly PdfFile _file;
    private readonly IReadOnlyList<PageContent> _pages;
    private readonly DocumentKind _kind;
    private readonly PageSetup _page;
    private readonly double _scale;
    private readonly double _textWidth;
    private readonly double _size;
    private readonly double _pitch;
    private readonly PdfFont _font;
    private readonly string _color;
    private readonly ImmutableArray<Block>.Builder _blocks = ImmutableArray.CreateBuilder<Block>();
    private readonly ImmutableDictionary<int, ListDefinition>.Builder _lists = ImmutableDictionary.CreateBuilder<int, ListDefinition>();
    private readonly Dictionary<string, ParagraphStyle> _headings = new(StringComparer.Ordinal);
    private readonly List<double> _headingSizes = [];
    private TextPiece? _title;
    private ResourceSet _resources = ResourceSet.Empty;

    // La lista abierta: su número, las sangrías de sus niveles y el último número de cada uno.
    private int _list;
    private readonly List<(double Left, int Last)> _levels = [];

    /// <summary>El último párrafo de texto normal, por si sigue en la columna o la página siguiente.</summary>
    private TextPiece? _open;

    public DocumentBuilder(PdfFile file, IReadOnlyList<PageContent> pages, DocumentKind kind)
    {
        (_file, _pages, _kind) = (file, pages, kind);
        var letters = pages.SelectMany(p => p.Rows).SelectMany(r => r.Block is TablePiece table ? table.Rows.SelectMany(c => c).SelectMany(c => c) : [r]).SelectMany(r => r.Words).SelectMany(w => w.Letters).Select(l => l.Glyph).ToList();
        _size = Most(letters.Select(g => Math.Round(g.Size * 2) / 2), 11);
        var body = letters.Where(g => Math.Abs(g.Size - _size) < 0.5).ToList();
        _font = Most(body.Select(g => g.Font), new PdfFont(string.Empty, false, false, false, true));
        _color = Most(body.Select(g => g.Color), "000000");
        _pitch = Math.Clamp(Most(pages.SelectMany(p => p.Rows.Zip(p.Rows.Skip(1))).Where(r => r.First.Block is null && r.Second.Block is null && r.Second.Size > _size * 0.9)
            .Select(r => Math.Round((r.Second.Baseline - r.First.Baseline) / r.Second.Size * 20) / 20).Where(p => p is > 0.9 and < 2.6), 1.2), 1, 2.5);

        var shape = pages.GroupBy(p => (Math.Round(p.Width), Math.Round(p.Height))).MaxBy(g => g.Count())!.First();

        // Una presentación se lleva al tamaño de las de Beamer, con el que trabaja el texto seguido.
        _scale = kind == DocumentKind.Presentation ? Length.FromMillimeters(shape.Width >= shape.Height * 1.5 ? 90 : 96).Points / shape.Height : 1;
        var text = pages.Where(p => p.Rows.Count > 0).Select(p => (Left: p.Rows.Min(r => r.Left), Right: p.Width - p.Rows.Max(r => r.Right), Top: p.Rows.Min(r => r.Top), Bottom: p.Height - p.Rows.Max(r => r.Baseline))).ToList();
        Length Margin(Func<(double Left, double Right, double Top, double Bottom), double> side, double least, double most) =>
            Length.FromPoints(Math.Clamp(text.Count == 0 ? most : text.Select(side).Order().ElementAt(text.Count / 4), least, most) * _scale);
        var margins = kind == DocumentKind.Presentation
            ? new PageMargins(Length.FromMillimeters(4), Length.FromMillimeters(10), Length.FromMillimeters(5), Length.FromMillimeters(10), default, default, default)
            : PageSetup.Default.Margins with { Left = Margin(t => t.Left, 28, 130), Right = Margin(t => t.Right, 28, 130), Top = Margin(t => t.Top, 28, 110), Bottom = Margin(t => t.Bottom, 28, 110) };
        _page = new PageSetup(Length.FromPoints(shape.Width * _scale), Length.FromPoints(shape.Height * _scale), shape.Width > shape.Height ? PageOrientation.Landscape : PageOrientation.Portrait, margins);
        _textWidth = (_page.Width - margins.Left - margins.Right).Points;
    }

    private static T Most<T>(IEnumerable<T> values, T none)
        where T : notnull => values.GroupBy(v => v).MaxBy(g => g.Count()) is { } most ? most.Key : none;

    public Document Build()
    {
        // Los bordes del texto en casi todas las páginas: en una portada, ningún renglón llega a ellos.
        var lefts = _pages.Where(p => p.Rows.Count > 0).Select(p => p.Rows.Min(r => r.Left)).Order().ToList();
        var rights = _pages.Where(p => p.Rows.Count > 0).Select(p => p.Rows.Max(r => r.Right)).Order().ToList();
        var pages = _pages.Select((page, i) => (Number: i + 1, page.IsPicture, Page: page, Pieces: PageReader.Columns(page.Rows,
                page.Rows.Select(r => r.Left).Append(lefts.ElementAtOrDefault(lefts.Count / 2)).Min(), page.Rows.Select(r => r.Right).Append(rights.ElementAtOrDefault(rights.Count / 2)).Max())
            .SelectMany(new ParagraphReader(_pitch, box => _file.Extract(i + 1, box)).Read).ToList())).ToList();
        FindHeadings(pages.SelectMany(p => p.Pieces).OfType<TextPiece>());
        for (var i = 0; i < pages.Count; i++)
        {
            var (number, isPicture, page, pieces) = pages[i];
            if (_kind == DocumentKind.Presentation)
            {
                // Cada paso de una diapositiva por capas es una página: basta con la última, que lo tiene todo.
                if (i + 1 < pages.Count && !isPicture && IsStepOf(page, pages[i + 1].Page))
                {
                    continue;
                }

                pieces = OpenSlide(pieces);
            }

            if (isPicture)
            {
                AddPicture(number, page);
                continue;
            }

            foreach (var piece in pieces)
            {
                Add(piece, number == 1);
            }
        }

        Close();
        var normal = Normal();
        var styles = _kind == DocumentKind.Presentation ? Slides.FlowStyles(normal) : StyleSheet.Headings.SetItems(_headings);
        return new Document(_blocks.Count > 0 ? _blocks.ToImmutable() : [new Paragraph(null, [])])
        {
            Kind = _kind,
            Page = _page,
            Resources = _resources,
            Styles = new StyleSheet(styles.ToImmutableDictionary(s => s.Key, s => s.Value with { Language = normal.Language }, StringComparer.Ordinal), ImmutableDictionary<string, BorderSet>.Empty, normal) { Lists = _lists.ToImmutable() },
        };
    }

    private ParagraphStyle Normal() => ParagraphStyle.Default with
    {
        FontFamily = Family(_font),
        FontSize = Points(_size),
        Color = _color == "000000" ? null : _color,
        SpaceAfter = _kind == DocumentKind.Presentation ? 4 : 6,
        LineSpacing = _kind == DocumentKind.Presentation ? 1 : Math.Round(Math.Clamp(_pitch / 1.17, 1, 2) * 20) / 20,
        Language = Language(),
        Quick = true,
        Priority = 1,
    };

    private static readonly string[] Spanish = ["de", "la", "el", "que", "y", "en", "los", "las", "un", "una", "del", "por", "con", "es"];
    private static readonly string[] English = ["the", "of", "and", "to", "in", "is", "that", "for", "with", "are", "on", "by", "this", "was"];

    /// <summary>El idioma, por sus palabras más corrientes: el PDF casi nunca lo dice. <c>null</c> si no es español ni inglés, los que se revisan.</summary>
    private string? Language()
    {
        var words = _pages.SelectMany(p => p.Rows).SelectMany(r => r.Block is TablePiece table ? table.Rows.SelectMany(c => c).SelectMany(c => c) : [r]).SelectMany(r => r.Words).Select(w => w.Text.ToLowerInvariant()).ToList();
        var (spanish, english) = (words.Count(Spanish.Contains), words.Count(English.Contains));
        return spanish > english * 1.5 && spanish > 1 ? "es-ES" : english > spanish * 1.5 && english > 1 ? "en-US" : null;
    }

    private double Points(double size) => Math.Round(size * _scale * 2) / 2;

    // ---------------------------------------------------------------- Presentaciones

    private static bool IsStepOf(PageContent page, PageContent next)
    {
        var lines = page.Rows.Where(r => r.Block is null).Select(r => r.Text).ToList();
        var after = next.Rows.Where(r => r.Block is null).Select(r => r.Text).ToHashSet();
        return lines.Count > 1 && after.Count > lines.Count && lines.TrueForAll(after.Contains);
    }

    /// <summary>Empieza una diapositiva con su título: el texto más grande de la parte de arriba. Devuelve lo demás.</summary>
    private List<Piece> OpenSlide(List<Piece> pieces)
    {
        Close();
        var height = _page.Height.Points / _scale;
        var title = pieces.OfType<TextPiece>().Where(p => p.Marker is null && p.Rows[^1].Baseline < height * 0.5).MaxBy(p => p.Size);
        if (title is not null && title.Size < _size * 1.1 && !title.IsBold)
        {
            title = null;
        }

        _blocks.Add(new Paragraph(Slides.TitleStyle, title is null ? [] : Inlines(title.Rows, plain: true)));
        return [.. pieces.Where(p => !ReferenceEquals(p, title))];
    }

    // ---------------------------------------------------------------- Títulos

    [GeneratedRegex(@"^(\d{1,2}(\.\d{1,2})*)\.?$")]
    private static partial Regex SectionNumber { get; }

    /// <summary>Los tamaños de letra de los títulos, de mayor a menor: el orden es su nivel.</summary>
    private void FindHeadings(IEnumerable<TextPiece> pieces)
    {
        var headings = pieces.Where(IsHeading).ToList();
        var largest = headings.Count == 0 ? 0 : headings.Max(p => p.Size);

        // El título del documento va centrado o es el único de su tamaño; si no, es un apartado como los demás.
        var first = headings.Where(p => p.Size >= largest * (1 - Tolerance)).ToList();
        _title = first.Count > 0 && (first[0].IsCentered || (first.Count == 1 && headings.Count > 1)) ? first[0] : null;
        foreach (var size in headings.Select(p => p.Size).OrderDescending())
        {
            if (_headingSizes.Count == 0 || size < _headingSizes[^1] * (1 - Tolerance))
            {
                _headingSizes.Add(size);
            }
        }
    }

    /// <summary>Un texto corto con letra mayor que la normal, o en negrita y sin punto final.</summary>
    private bool IsHeading(TextPiece piece)
    {
        if (piece.Rows.Count > 3 || piece.Text is not { Length: < 200 } text || !text.Any(char.IsLetter) || (piece.Marker is not null && !piece.IsBold))
        {
            return false;
        }

        return piece.Size > _size * 1.12 || (piece.IsBold && !_font.Bold && piece.Size > _size * 0.95 && text[^1] is not ('.' or ',' or ';' or ':') && !piece.IsCentered);
    }

    /// <summary>Autores, centro y fecha: van centrados bajo el título, antes del primer apartado.</summary>
    private bool IsFrontMatter(TextPiece piece, bool firstPage) =>
        _kind == DocumentKind.Article && firstPage && piece.IsCentered && _blocks.Any(b => b is Paragraph { StyleId: "Title" }) && _blocks.All(b => b is Paragraph { StyleId: null or "Title" });

    private string HeadingStyle(TextPiece piece, bool firstPage)
    {
        var rank = _headingSizes.FindIndex(s => piece.Size >= s * (1 - Tolerance));
        var hasTitle = _blocks.Any(b => b is Paragraph { StyleId: "Title" });
        var numbered = SectionNumber.Match(piece.Rows[0].Words[0].Text) is { Success: true } match ? match.Groups[1].Value.Count(c => c == '.') + 1 : 0;
        if (ReferenceEquals(piece, _title) && numbered == 0 && firstPage && !_blocks.Any(b => b is Paragraph { StyleId: not null }))
        {
            return "Title";
        }

        // El tamaño del título del documento no cuenta como nivel.
        return "Heading" + Math.Clamp(numbered > 0 ? numbered : rank + (hasTitle ? 0 : 1), 1, 6);
    }

    // ---------------------------------------------------------------- Bloques

    private void Close()
    {
        _open = null;
        _list = 0;
        _levels.Clear();
    }

    private void Add(Piece piece, bool firstPage)
    {
        switch (piece)
        {
            case FigurePiece { Figure: var figure }:
                Close();
                (_resources, var id) = _resources.Add(new Resource(figure.ContentType, figure.Bytes), figure.ContentType == "image/jpeg" ? "jpg" : "pdf");
                var fit = Math.Min(1, _textWidth / (figure.Box.Width * _scale)) * _scale;
                _blocks.Add(new Paragraph(null, [new Image(id, Length.FromPoints(figure.Box.Width * fit), Length.FromPoints(figure.Box.Height * fit))]) { Alignment = ParagraphAlignment.Center });
                break;
            case TablePiece table:
                Close();
                _blocks.Add(TableOf(table));
                break;
            case TextPiece text:
                Add(text, firstPage);
                break;
        }
    }

    private void Add(TextPiece text, bool firstPage)
    {
        if (IsHeading(text) && !IsFrontMatter(text, firstPage))
        {
            Close();
            var style = _kind == DocumentKind.Presentation ? Slides.BlockTitleStyle : HeadingStyle(text, firstPage);
            if (_kind == DocumentKind.Article && !_headings.ContainsKey(style))
            {
                var look = text.Rows[0].Words[^1].Main;
                _headings[style] = StyleSheet.Headings[style] with
                {
                    FontFamily = Family(look.Font),
                    FontSize = Points(text.Size),
                    Bold = text.IsBold,
                    Italic = look.Font.Italic,
                    Color = look.Color == "000000" ? null : look.Color,
                    Alignment = text.IsCentered ? ParagraphAlignment.Center : ParagraphAlignment.Left,
                    SpaceBefore = style == "Title" ? 0 : 12,
                    SpaceAfter = style == "Title" ? 12 : 6,
                };
            }

            _blocks.Add(new Paragraph(style, Inlines(text.Rows, plain: true)));
            return;
        }

        if (text.Marker is { } marker && ItemOf(marker, text) is { } item)
        {
            _open = text;
            var first = text.Rows[0];
            _blocks.Add(new Paragraph(null, Inlines([new Row(first.Words.Skip(1)), .. text.Rows.Skip(1)])) { List = item });
            return;
        }

        // Un párrafo cortado por el final de la columna o de la página sigue en lo primero de la siguiente.
        if (_open is { } open && text.Gap < 0 && _blocks[^1] is Paragraph previous && Math.Abs(open.Size - text.Size) < 0.6 && open.Rows.Count > 0
            && open.Right - open.Rows[^1].Right < open.Size * 4 && open.Text[^1] is not ('.' or ':' or '!' or '?') && (char.IsLower(text.Text[0]) || open.Text[^1] is '-' or ','))
        {
            _blocks[^1] = previous with { Inlines = Join(previous.Inlines, Inlines(text.Rows)) };
            _open = text;
            return;
        }

        if (_list == 0 || text.Rows[0].Left <= _levels[0].Left + 1)
        {
            Close();
        }

        _open = text;
        var indent = text.Rows.Count > 1 && !text.IsCentered ? text.Rows[0].Left - text.Rows[1].Left : 0;
        _blocks.Add(new Paragraph(null, Inlines(text.Rows))
        {
            Alignment = text.IsCentered ? ParagraphAlignment.Center : text.IsRight ? ParagraphAlignment.Right : text.IsJustified ? ParagraphAlignment.Justify : null,
            Format = Math.Abs(indent) > text.Size * 0.6 && Math.Abs(indent) < 60
                ? ParagraphFormat.None with { FirstLineIndent = Math.Round(indent * _scale), LeftIndent = indent < 0 ? Math.Round(-indent * _scale) : null }
                : ParagraphFormat.None,
        });
    }

    /// <summary>El nivel de un elemento según su sangría; <c>null</c> si su número no sigue a ninguno: entonces es texto.</summary>
    private ListItem? ItemOf(Marker marker, TextPiece text)
    {
        var left = text.Rows[0].Left;
        var level = _list == 0 ? 0 : _levels.FindIndex(l => Math.Abs(l.Left - left) < text.Size * 0.6);

        // En otra columna o página la misma sangría queda en otro sitio.
        if (level < 0 && text.Gap < 0)
        {
            level = Enumerable.Range(0, _levels.Count).Where(l => Look(l) is var look && look.Format == marker.Format && look.Text == TextOf(marker, l)).DefaultIfEmpty(-1).First();
        }

        if (level < 0)
        {
            level = left > _levels[^1].Left ? _levels.Count : _levels.FindLastIndex(l => l.Left <= left + 1);
        }

        level = Math.Clamp(level, 0, 8);
        var isKnown = _list != 0 && level < _levels.Count;
        var changes = isKnown && (Look(level).Format != marker.Format || (marker.Number > 0 && Look(level).Text != TextOf(marker, level)));
        if (marker.Number > 0 && marker.Number != (isKnown && !changes ? _levels[level].Last + 1 : 1))
        {
            return null;
        }

        if (_list == 0 || (changes && level == 0))
        {
            _levels.Clear();
            level = 0;
            _list = _lists.Count + 1;
            _lists[_list] = ListDefinition.Default(numbered: false, _list);
            isKnown = false;
        }

        if (!isKnown || changes)
        {
            var definition = _lists[_list];
            var own = marker.Number > 0 ? new ListLevel(marker.Format, TextOf(marker, level)) : definition.Level(level)!;
            var step = 22 * Math.Min(_scale * _size / 11, 1.2);
            _lists[_list] = definition with { Levels = definition.Levels.SetItem(level, own with { LeftIndent = step * (level + 1), FirstLineIndent = -step * 0.7 }) };
        }

        _levels.RemoveRange(Math.Min(level, _levels.Count), Math.Max(0, _levels.Count - level));
        _levels.Add((left, marker.Number));
        return new ListItem(_list, level);

        ListLevel Look(int at) => _lists[_list].Level(at)!;
        static string TextOf(Marker marker, int level) => marker.Pattern.Replace("#", "%" + (char)('1' + level), StringComparison.Ordinal);
    }

    private Table TableOf(TablePiece table)
    {
        // El hueco entre dos columnas se reparte entre ellas.
        var edges = new List<double> { table.Columns[0].Left - 7 };
        edges.AddRange(table.Columns.Zip(table.Columns.Skip(1), (a, b) => (a.Right + b.Left) / 2));
        edges.Add(table.Columns[^1].Right + 7);
        var fit = Math.Min(1, _textWidth / ((edges[^1] - edges[0]) * _scale)) * _scale;
        var line = new Border(BorderStyle.Solid);
        return new Table(null, [.. edges.Zip(edges.Skip(1), (a, b) => Length.FromPoints(((b - a) * fit) + (Math.Min(4, Math.Max(0, _textWidth - ((edges[^1] - edges[0]) * fit)) / (edges.Count - 1)))))], new BorderSet(line, line, line, line, line, line),
        [
            .. table.Rows.Select(row => new TableRow([.. row.Select((cell, i) => new TableCell([new Paragraph(null, Inlines(cell))
            {
                Alignment = AlignmentOf(i),
                Format = ParagraphFormat.None with { SpaceAfter = 0 },
            }]))])),
        ]) { Alignment = ParagraphAlignment.Center };

        // Las celdas de una columna comparten el borde izquierdo, el derecho o el centro.
        ParagraphAlignment? AlignmentOf(int column)
        {
            var cells = table.Rows.SelectMany(r => r[column]).ToList();
            double Spread(Func<Row, double> side) => cells.Count < 2 ? 0 : cells.Max(side) - cells.Min(side);
            var (left, right, middle) = (Spread(r => r.Left), Spread(r => r.Right), Spread(r => (r.Left + r.Right) / 2));
            return left <= Math.Min(right, middle) + 1 ? null : right <= middle + 1 ? ParagraphAlignment.Right : ParagraphAlignment.Center;
        }
    }

    /// <summary>Una página que no se puede leer, como imagen a todo el ancho del texto.</summary>
    private void AddPicture(int number, PageContent page)
    {
        if (_file.Extract(number) is not { } bytes)
        {
            return;
        }

        (_resources, var id) = _resources.Add(new Resource("application/pdf", bytes), "pdf");
        var height = (_page.Height - _page.Margins.Top - _page.Margins.Bottom).Points * 0.93;
        var fit = Math.Min(_textWidth / page.Width, height / page.Height);
        var starts = _kind == DocumentKind.Article && _blocks.Count > 0;
        Close();
        _blocks.Add(new Paragraph(null, [new Image(id, Length.FromPoints(page.Width * fit), Length.FromPoints(page.Height * fit))])
        {
            Alignment = ParagraphAlignment.Center,
            Format = starts ? ParagraphFormat.None with { PageBreakBefore = true } : ParagraphFormat.None,
        });
    }

    // ---------------------------------------------------------------- Texto

    /// <param name="plain">Sin el tamaño, la negrita ni el color, que ya da el estilo.</param>
    private ImmutableArray<Inline> Inlines(IEnumerable<Row> rows, bool plain = false)
    {
        var inlines = ImmutableArray<Inline>.Empty;
        foreach (var row in rows)
        {
            var line = ImmutableArray.CreateBuilder<Inline>();
            var text = new StringBuilder();
            (RunFormat Format, string? Link) current = default;
            Word? previous = null;
            void Flush()
            {
                if (text.Length > 0)
                {
                    line.Add(new TextRun(text.ToString(), current.Format) { Wrapper = current.Link is { } link ? new Wrapper(Wrapper.Link) { Target = link } : null });
                    text.Clear();
                }
            }

            foreach (var word in row.Words)
            {
                var space = previous is not null;
                foreach (var letter in word.Letters)
                {
                    var next = (FormatOf(letter.Glyph, row, plain), letter.Link);
                    if (next != current)
                    {
                        if (space && text.Length > 0 && current.Format.Script == ScriptPosition.Normal && !current.Format.Underline)
                        {
                            text.Append(' ');
                            space = false;
                        }

                        Flush();
                        current = next;
                    }

                    text.Append(space ? " " : string.Empty).Append(letter.Glyph.Text);
                    space = false;
                }

                previous = word;
            }

            Flush();
            inlines = Join(inlines, line.ToImmutable());
        }

        return inlines;
    }

    /// <summary>Junta dos renglones: con un espacio o, si el primero acaba en una palabra partida, sin el guion.</summary>
    private static ImmutableArray<Inline> Join(ImmutableArray<Inline> first, ImmutableArray<Inline> second)
    {
        if (first.IsEmpty || second.IsEmpty)
        {
            return first.AddRange(second);
        }

        var (last, next) = ((TextRun)first[^1], (TextRun)second[0]);
        var split = last.Text is [.., var letter, '-' or '\u00AD'] && char.IsLetter(letter) && char.IsLower(next.Text[0]);
        last = last with { Text = split ? last.Text[..^1] : last.Text + " " };
        return last.Format == next.Format && last.Wrapper?.Target == next.Wrapper?.Target
            ? [.. first.RemoveAt(first.Length - 1), last with { Text = last.Text + next.Text }, .. second.RemoveAt(0)]
            : [.. first.RemoveAt(first.Length - 1), last, .. second];
    }

    private RunFormat FormatOf(PdfGlyph glyph, Row row, bool plain)
    {
        var offset = row.Baseline - glyph.Baseline;
        var script = glyph.Size < row.Size * 0.85 && Math.Abs(offset) > row.Size * 0.08 ? offset > 0 ? ScriptPosition.Superscript : ScriptPosition.Subscript : ScriptPosition.Normal;
        return new RunFormat(
            Bold: !plain && glyph.Font.Bold,
            Italic: glyph.Font.Italic && !plain,
            Font: glyph.Font.Monospaced && !_font.Monospaced ? "Courier New" : null,
            Size: !plain && script == ScriptPosition.Normal && Math.Abs(glyph.Size - _size) > _size * Tolerance ? Points(glyph.Size) : null,
            Color: !plain && glyph.Color != _color ? glyph.Color : null,
            Script: script);
    }

    /// <summary>Letras de Windows y de Office, que se quedan como están; el nombre en el PDF no lleva espacios.</summary>
    private static readonly string[] Families =
    [
        "Aptos", "Arial", "Bahnschrift", "Book Antiqua", "Bookman Old Style", "Calibri", "Cambria", "Candara", "Century Gothic", "Century", "Comic Sans MS", "Consolas", "Constantia", "Corbel",
        "Courier New", "Franklin Gothic Book", "Garamond", "Georgia", "Gill Sans MT", "Impact", "Lucida Console", "Palatino Linotype", "Rockwell", "Segoe UI", "Tahoma", "Times New Roman", "Trebuchet MS", "Verdana",
    ];

    /// <summary>El tipo de letra de Office que es o que más se parece al del PDF, que casi nunca lleva la suya completa.</summary>
    private static string? Family(PdfFont font)
    {
        var name = font.Name.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (Families.FirstOrDefault(f => name.StartsWith(f.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase)) is { } family)
        {
            return family;
        }

        return name.StartsWith("Carlito", StringComparison.OrdinalIgnoreCase) ? "Calibri"
            : name.StartsWith("Caladea", StringComparison.OrdinalIgnoreCase) ? "Cambria"
            : font.Monospaced ? "Courier New"
            : font.Serif || TeXRoman.IsMatch(name) ? "Times New Roman" : "Arial";
    }

    [GeneratedRegex("^(CM(?!SS|TT)|LMR|SFR|SFB|KaTeX|NimbusRom)", RegexOptions.IgnoreCase)]
    private static partial Regex TeXRoman { get; }
}
