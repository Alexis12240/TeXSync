using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>De texto seguido a diapositivas con objetos colocados: Beamer a PowerPoint, y un artículo a presentación.</summary>
public static partial class Slides
{
    /// <summary>
    /// Las diapositivas de <paramref name="content"/> en <paramref name="template"/>, una presentación nueva. Una de Beamer
    /// da una por cada suya, con el texto más pequeño si no cabe. Un artículo da una de título y otra por cada sección o
    /// subsección, y las que hagan falta con el mismo título si su contenido no cabe.
    /// </summary>
    public static Document AsSlides(this Document content, Document template)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(template);
        return content.ArePlaced() ? content : new SlideComposer(content, template).Compose() with { Info = content.Info };
    }

    /// <summary>
    /// Una presentación colocada que no viene de PowerPoint, en <paramref name="template"/>, una nueva de su tamaño: lo que tienen de
    /// fondo pasa a ser lo primero de cada diapositiva, y sus títulos, marcadores de título.
    /// </summary>
    public static Document OnTemplate(this Document content, Document template)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(template);
        var titled = template.SlideLayouts.FirstOrDefault(l => l.Placeholders is [{ Role: SlideRole.Title }]);
        var blank = template.SlideLayouts.FirstOrDefault(l => l.Placeholders.IsEmpty) ?? titled ?? template.SlideLayouts[0];
        var slides = content.SlidesOf().Select((slide, i) =>
        {
            var sheet = slide.Page.Slide;
            var behind = (sheet?.Background is { } back && !IsFill(back) ? [back] : Enumerable.Empty<Shape>()).Concat(sheet?.Objects ?? []).ToList();
            var title = titled is null ? null : slide.Anchor.Inlines.Select(AsShape).FirstOrDefault(s => s?.Role == SlideRole.Title);
            var layout = title is null ? blank : titled!;
            var objects = behind.Select((s, at) => Place(s with { Floating = At(s.X, s.Y, at + 1), X = default, Y = default }))
                .Concat(slide.Anchor.Inlines.Select(inline => inline switch
                {
                    PreservedInline { Shape: { Floating: { } floating } shape } own => own with { Shape = shape with { Floating = floating with { Order = floating.Order + behind.Count }, Source = ReferenceEquals(shape, title) ? titled!.Placeholders[0].Source : null } },
                    Image { Floating: { } floating } image => image with { Floating = floating with { Order = floating.Order + behind.Count } },
                    _ => inline,
                }));
            return (Anchor(objects, null) with { Notes = slide.Anchor.Notes }, Page(slide.Page.Width, slide.Page.Height, layout.Sheet with
            {
                Hidden = sheet?.Hidden == true,
                Background = sheet?.Background is { } own && IsFill(own) && (own.Gradient is not null || own.Fill != layout.Sheet.Background?.Fill) ? own : layout.Sheet.Background,
            }));
        }).ToList();
        return (template with
        {
            Styles = template.Styles with { Paragraphs = template.Styles.Paragraphs.SetItems(content.Styles.Paragraphs), Lists = template.Styles.Lists.SetItems(content.Styles.Lists) },
            Resources = content.Resources,
            Info = content.Info,
        }).WithSlides(slides);

        static bool IsFill(Shape shape) => shape is { Picture: null } and ({ Fill: not null } or { Gradient: not null });
    }

    private sealed class SlideComposer
    {
        /// <summary>El texto de un artículo no baja de aquí: antes pasa a otra diapositiva.</summary>
        private const double Readable = 0.7;

        private const double Smallest = 0.4;

        /// <summary>El de una diapositiva de Beamer, que ya se pensó para una sola, puede bajar más.</summary>
        private const double Crowded = 0.5;

        /// <summary>Espacio entre dos piezas, en puntos.</summary>
        private const double Gap = 10;

        private readonly Document _document;
        private readonly Document _template;
        private readonly bool _article;
        private readonly double _textWidth;
        private readonly SlideLayout _layout;
        private readonly Shape _body;
        private readonly string? _bodyStyle;
        private readonly double _bodySize;
        private readonly double _tableSize;
        private readonly List<(Paragraph Anchor, PageSetup Page)> _slides = [];
        private readonly Dictionary<int, int> _lists = [];
        private readonly Dictionary<string, string> _images = new(StringComparer.Ordinal);
        private readonly HashSet<Paragraph> _captions = new(ReferenceEqualityComparer.Instance);
        private StyleSheet _styles;
        private ResourceSet _resources;

        public SlideComposer(Document content, Document template)
        {
            (_document, _template) = (content, template);
            (_styles, _resources) = (template.Styles, template.Resources);
            _article = content.Kind == DocumentKind.Article;
            var page = content.Page ?? PageSetup.Default;
            _textWidth = Math.Max(72, (page.Width - page.Margins.Left - page.Margins.Right).Points);
            _layout = template.SlideLayouts.First(l => l.Placeholders.Any(p => p.Role == SlideRole.Title) && l.Placeholders.Count(p => p.Role == SlideRole.Body) == 1
                && l.Placeholders.All(p => p.Role != SlideRole.Subtitle));
            _body = _layout.Placeholders.First(p => p.Role == SlideRole.Body);
            _bodyStyle = _body.Blocks.OfType<Paragraph>().First().StyleId;
            _bodySize = template.Styles.Resolve(_bodyStyle).FontSize;
            _tableSize = template.Styles.DefaultParagraph.FontSize;
        }

        /// <summary>Lo que va en una diapositiva: un texto seguido, una tabla o un dibujo.</summary>
        private abstract record Item
        {
            public SlideColumn? Column { get; init; }
        }

        private sealed record Text(List<Paragraph> Paragraphs) : Item;

        private sealed record Grid(Table Table) : Item;

        private sealed record Drawing(Inline Inline, Length Width, Length Height) : Item;

        public Document Compose()
        {
            var title = ImmutableArray<Inline>.Empty;
            var opening = new List<(bool Main, ImmutableArray<Inline> Inlines)>();
            var items = new List<Item>();
            var started = false;
            string? notes = null;

            void Close()
            {
                var first = _slides.Count;
                if (opening.Count > 0)
                {
                    AddOpening(opening);
                }

                if (items.Count > 0 || (started && opening.Count == 0))
                {
                    AddContent(title, items);
                }

                if (notes is not null && first < _slides.Count)
                {
                    _slides[first] = _slides[first] with { Anchor = _slides[first].Anchor with { Notes = notes } };
                }

                (items, opening, started, notes) = ([], [], false, null);
            }

            foreach (var block in _document.Blocks)
            {
                if (FieldCode.Parse(block.Field) is { Name: FieldCode.Contents })
                {
                    continue; // El índice lleva los números de página de otro papel.
                }

                if (block is Paragraph paragraph)
                {
                    var style = _document.Styles.Resolve(paragraph);
                    var blank = paragraph.PlainText.Trim().Length == 0;
                    if (style.Id == NotesStyle)
                    {
                        // Las notas del orador de una presentación que pasó por Word.
                        notes = blank ? notes : notes is null ? paragraph.PlainText : notes + "\n" + paragraph.PlainText;
                        continue;
                    }

                    if (items.Count == 0 && (style.Id == "Title" || (style.Id == "Subtitle" && opening.Count > 0)))
                    {
                        if (!blank)
                        {
                            opening.Add((style.Id == "Title", PlainInlines(paragraph.Inlines, f => f with { Size = null, Font = null })));
                        }

                        continue;
                    }

                    if (_article ? !blank && (style.HeadingLevel ?? style.UnlistedLevel) is 1 or 2 : StartsSlide(paragraph))
                    {
                        Close();
                        started = true;
                        title = [];
                        notes = paragraph.Notes;
                        if (_article || paragraph.StyleId == TitleStyle)
                        {
                            title = PlainInlines(paragraph.Inlines, f => f with { Size = null, Font = null, Bold = false, Color = _article ? null : f.Color ?? style.Color });
                            foreach (var drawing in paragraph.Inlines)
                            {
                                if (AsShape(drawing) is { } shape)
                                {
                                    AddDrawing(drawing, shape, items); // Un cuadro o una imagen anclados en el título.
                                }
                            }

                            continue;
                        }
                    }
                    else if (_article && opening.Count > 0)
                    {
                        if (blank)
                        {
                            continue;
                        }

                        Close();
                    }
                }

                Collect(block, items);
            }

            Close();
            if (_slides.Count == 0)
            {
                _slides.Add(_template.Create(_template.SlideLayouts[0]));
            }

            return (_template with { Styles = _styles, Resources = _resources }).WithSlides(_slides);
        }

        // ---------------------------------------------------------------- Del contenido a piezas

        private void Collect(Block block, List<Item> items)
        {
            if (block.Column is { } column)
            {
                var own = new List<Item>();
                Collect(block with { Column = null }, own);
                foreach (var item in own)
                {
                    if (item is Text { Paragraphs: var added } && items.LastOrDefault() is Text { Paragraphs: var last } text && text.Column == column)
                    {
                        last.AddRange(added);
                    }
                    else
                    {
                        items.Add(item with { Column = column });
                    }
                }

                return;
            }

            switch (block)
            {
                case Paragraph paragraph:
                    var style = _document.Styles.Resolve(paragraph);
                    var text = new List<Inline>();
                    void Flush()
                    {
                        if (text.Exists(i => i is Equation || i.PlainText.Trim().Length > 0))
                        {
                            AddText(Mapped(paragraph, style, text), items);
                        }

                        text = [];
                    }

                    foreach (var inline in paragraph.Inlines)
                    {
                        if (AsShape(inline) is { } shape)
                        {
                            Flush();
                            AddDrawing(inline, shape, items);
                        }
                        else
                        {
                            text.Add(inline);
                        }
                    }

                    Flush();
                    break;
                case Table { Rows: [{ Cells: [var only] }] } frame when HasObjects([frame]):
                    foreach (var inner in only.Blocks)
                    {
                        Collect(inner, items); // Una tabla de una celda con otras cosas dentro solo es un marco.
                    }

                    break;
                case Table table:
                    items.Add(new Grid(Mapped(table)));
                    AddObjects(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks), items);
                    break;
                default:
                    if (block.PlainText.Trim('\r', '\n') is { Length: > 0 } kept)
                    {
                        // Código y lo que TeXSync no interpreta: sus líneas, tal cual.
                        var lines = new TextRun(kept.Replace("\r\n", "\n", StringComparison.Ordinal), new RunFormat(Font: "Courier New", Size: HalfPoint(_bodySize * 0.65)));
                        AddText(new Paragraph(_bodyStyle, [lines]) { List = ListItem.None, Format = Unmarked }, items);
                    }

                    break;
            }
        }

        private static bool HasObjects(IEnumerable<Block> blocks) =>
            Drawings(blocks).Any() || blocks.OfType<Table>().SelectMany(t => t.Rows).SelectMany(r => r.Cells).SelectMany(c => c.Blocks).Any(b => b is Table);

        private void AddDrawing(Inline inline, Shape shape, List<Item> items)
        {
            items.Add(DrawingOf(inline, shape));
            foreach (var leaf in shape.Leaves())
            {
                AddObjects(leaf.Blocks, items);
            }
        }

        /// <summary>
        /// Las imágenes y tablas que hay dentro de una celda o de un cuadro, detrás de él: en una diapositiva ahí solo cabe texto.
        /// </summary>
        private void AddObjects(IEnumerable<Block> blocks, List<Item> items)
        {
            foreach (var block in blocks)
            {
                switch (block)
                {
                    case Paragraph paragraph:
                        foreach (var inline in paragraph.Inlines)
                        {
                            if (AsShape(inline) is { } shape)
                            {
                                AddDrawing(inline, shape, items);
                            }
                        }

                        break;
                    case Table table when IsGrid(table):
                        Collect(table, items);
                        break;
                    case Table table:
                        AddObjects(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks), items);
                        break;
                }
            }
        }

        /// <summary>Tiene filas y columnas; una de una sola fila o columna dentro de otra solo reparte el espacio.</summary>
        private static bool IsGrid(Table table) => table.Rows.Length > 1 && table.Rows.Any(r => r.Cells.Length > 1);

        /// <summary>El texto de una celda o de un cuadro: sus párrafos con sus listas, y cada fila de una tabla interior en el suyo.</summary>
        private ImmutableArray<Block> TextOf(IEnumerable<Block> blocks, Func<RunFormat, RunFormat> format)
        {
            var text = ImmutableArray.CreateBuilder<Block>();
            Add(blocks);
            return text.Count == 0 ? [new Paragraph(null, [])] : text.ToImmutable();

            void Add(IEnumerable<Block> from)
            {
                foreach (var block in from)
                {
                    switch (block)
                    {
                        case Paragraph paragraph:
                            text.Add(new Paragraph(null, PlainInlines(paragraph.Inlines, format))
                            {
                                Alignment = paragraph.Alignment is ParagraphAlignment.Justify ? null : paragraph.Alignment,
                                List = _document.Styles.ListOf(paragraph) is { } listed ? new ListItem(List(listed.List), Math.Min(listed.Level, 8)) : null,
                            });
                            break;
                        case Table table when IsGrid(table):
                            break; // Va detrás, como tabla.
                        case Table table:
                            Add(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks));
                            break;
                        default:
                            text.Add(new Paragraph(null, [new TextRun(block.PlainText)]));
                            break;
                    }
                }
            }
        }

        /// <summary>Un párrafo del marcador sin la viñeta ni la sangría que este pone.</summary>
        private static ParagraphFormat Unmarked { get; } = ParagraphFormat.None with { LeftIndent = 0, FirstLineIndent = 0 };

        private static void AddText(Paragraph paragraph, List<Item> items)
        {
            if (items.LastOrDefault() is Text { Column: null } text)
            {
                text.Paragraphs.Add(paragraph);
            }
            else
            {
                items.Add(new Text([paragraph]));
            }
        }

        /// <summary>Un dibujo con el mismo ancho respecto al texto que tenía en su página.</summary>
        private Drawing DrawingOf(Inline inline, Shape shape)
        {
            var width = _body.Width * Math.Clamp(shape.Width.Points / _textWidth, 0.05, 1);
            var height = shape.Width.Emu > 0 ? shape.Height * (width.Emu / (double)shape.Width.Emu) : shape.Height;
            return new Drawing(inline is Image image ? new Image(Picture(image.ResourceId), width, height, Crop: image.Crop) { Frame = image.Frame } : Place(Mapped(shape)), width, height);
        }

        private Shape Mapped(Shape shape) => shape with
        {
            Source = null,
            Floating = null,
            Picture = shape.Picture is { Length: > 0 } picture ? Picture(picture) : shape.Picture,
            FillPicture = shape.FillPicture is { Length: > 0 } fill ? Picture(fill) : shape.FillPicture,
            Children = [.. shape.Children.Select(Mapped)],
            Blocks = shape.Blocks.IsEmpty ? [] : TextOf(shape.Blocks, f => f),
        };

        private string Picture(string id)
        {
            if (_images.TryGetValue(id, out var known))
            {
                return known;
            }

            if (_document.Resources.Find(id) is not { } resource)
            {
                return id;
            }

            (_resources, var added) = _resources.Add(resource, resource.ContentType switch
            {
                "image/jpeg" => "jpg",
                "image/svg+xml" => "svg",
                "image/x-emf" => "emf",
                "image/x-wmf" => "wmf",
                var type => type.Split('/')[^1],
            });
            return _images[id] = added;
        }

        /// <summary>Un párrafo del contenido con el estilo del marcador; su viñeta y su nivel, los que tenía.</summary>
        private Paragraph Mapped(Paragraph paragraph, ParagraphStyle style, IEnumerable<Inline> inlines)
        {
            var normal = _document.Styles.DefaultParagraph.FontSize;
            var heading = style.HeadingLevel is not null || style.UnlistedLevel is not null || style.Id == BlockTitleStyle;
            var plain = PlainInlines(inlines, format =>
            {
                var ratio = style.Id == "Caption" ? 0.6 : (format.Size ?? (heading ? normal : style.FontSize)) / normal;
                return format with
                {
                    Bold = format.Bold || heading || style.Bold,
                    Italic = format.Italic || style.Italic,
                    Font = format.Font == "Courier New" ? format.Font : null,
                    Color = format.Color ?? (style.Id is SubtitleStyle or BlockTitleStyle ? style.Color : null),
                    Size = Math.Abs(ratio - 1) > 0.05 ? HalfPoint(_bodySize * Math.Clamp(ratio, 0.5, 2)) : null,
                };
            });
            var item = heading ? null : _document.Styles.ListOf(paragraph);
            var alignment = paragraph.Alignment ?? style.Alignment;
            var mapped = new Paragraph(_bodyStyle, plain)
            {
                List = item is { } listed ? new ListItem(List(listed.List), Math.Min(listed.Level, 8)) : ListItem.None,
                Format = item is null ? Unmarked : ParagraphFormat.None,
                Alignment = alignment is ParagraphAlignment.Center or ParagraphAlignment.Right ? alignment : null,
            };
            if (style.Id == "Caption")
            {
                _captions.Add(mapped);
            }

            return mapped;
        }

        /// <summary>La lista del marcador, o una igual con los números de la del contenido en los niveles que los llevan.</summary>
        private int List(int id)
        {
            if (_lists.TryGetValue(id, out var known))
            {
                return known;
            }

            var own = _styles.ListOf(new Paragraph(_bodyStyle, []))?.List ?? 0;
            if (_styles.Lists.GetValueOrDefault(own) is not { } bullets || _document.Styles.Lists.GetValueOrDefault(id) is not { } definition
                || !Enumerable.Range(0, 9).Any(definition.IsNumbered))
            {
                return _lists[id] = own;
            }

            var created = _styles.Lists.Keys.Max() + 1;
            _styles = _styles with
            {
                Lists = _styles.Lists.SetItem(created, new ListDefinition(created, [.. bullets.Levels.Select((level, i) => definition.IsNumbered(i) && definition.Level(i) is { } number
                    ? level with { Format = number.Format, Text = number.Text, Start = number.Start, Font = null, LeftIndent = level.LeftIndent + 18, FirstLineIndent = -36 }
                    : level)])),
            };
            return _lists[id] = created;
        }

        private Table Mapped(Table table)
        {
            var natural = Sum(table.Grid);
            var columns = Math.Max(1, table.Rows.Select(r => r.Cells.Sum(c => Math.Max(1, c.GridSpan))).DefaultIfEmpty(1).Max());
            var width = _body.Width * (natural.Emu > 0 ? Math.Clamp(natural.Points / _textWidth, 0.3, 1) : 1);
            return Bare(table) with
            {
                StyleId = null,
                Borders = _document.Styles.BordersOf(table),
                Grid = natural.Emu > 0 && table.Grid.Length == columns
                    ? [.. table.Grid.Select(w => w * (width.Emu / (double)natural.Emu))]
                    : [.. Enumerable.Repeat(new Length(width.Emu / columns), columns)],
                Rows = [.. table.Rows.Select(r => Bare(r) with { MinHeight = default, Cells = [.. r.Cells.Select(c => Bare(c) with { Padding = null, Blocks = TextOf(c.Blocks, f => f with { Size = null, Font = null }) })] })],
            };
        }

        // ---------------------------------------------------------------- De las piezas a diapositivas

        private void AddOpening(List<(bool Main, ImmutableArray<Inline> Inlines)> lines)
        {
            var (anchor, page) = _template.Create(_template.SlideLayouts.First(l => l.Placeholders.Any(p => p.Role == SlideRole.Subtitle)));
            _slides.Add((anchor with
            {
                Inlines = Filled(anchor, shape => shape.Role is SlideRole.Title or SlideRole.Subtitle
                    && lines.Where(l => l.Main == (shape.Role == SlideRole.Title)).Select(l => (Block)Prototype(shape, l.Inlines)).ToImmutableArray() is { IsEmpty: false } blocks
                        ? Fitted(shape with { Blocks = blocks })
                        : null),
            }, page));
        }

        /// <summary>Un título o un subtítulo con la letra reducida si no cabe en su marcador.</summary>
        private Shape Fitted(Shape shape)
        {
            var size = _template.Styles.Resolve((Paragraph)shape.Blocks[0]).FontSize;
            var scale = 1d;
            while (scale > Smallest && Needed(scale) > shape.Height.Points - 7)
            {
                scale -= 0.05;
            }

            return shape with { TextScale = Math.Round(scale, 2) };

            double Needed(double scale) => shape.Blocks.Sum(b => b.PlainText.Split('\n').Sum(l => Math.Max(1, Math.Ceiling(l.Length * size * scale * 0.5 / (shape.Width.Points - 15))))) * size * scale * 1.1;
        }

        private static Paragraph Prototype(Shape shape, ImmutableArray<Inline> inlines) => new(shape.Blocks.OfType<Paragraph>().First().StyleId, inlines);

        /// <summary>Los marcadores de una diapositiva nueva con su contenido; los que quedan vacíos se quitan.</summary>
        private static ImmutableArray<Inline> Filled(Paragraph anchor, Func<Shape, Shape?> fill) =>
            [.. anchor.Inlines.Select(i => fill(AsShape(i)!)).OfType<Shape>().Select(Place)];

        private void AddContent(ImmutableArray<Inline> title, List<Item> items)
        {
            // Una de Beamer cabe en su diapositiva; si no hay forma, se reparte antes que quedar cortada.
            if (!_article && (Scale(items) >= Crowded || items.Exists(i => i.Column is not null)))
            {
                Add(title, items);
                return;
            }

            // Cada diapositiva se llena mientras el texto siga siendo legible; lo demás pasa a otra con el mismo título.
            var waiting = new Queue<Item>(items.SelectMany(i => i switch
            {
                Text text => text.Paragraphs.SelectMany(Portions).Select(p => (Item)new Text([p])),
                Grid grid => Portions(grid),
                _ => [i],
            }));
            var current = new List<Item>();
            while (waiting.TryDequeue(out var item))
            {
                List<Item> next = [.. current];
                if (item is Text { Paragraphs: [var added] } && next.LastOrDefault() is Text last)
                {
                    next[^1] = new Text([.. last.Paragraphs, added]);
                }
                else
                {
                    next.Add(item);
                }

                // La leyenda no se separa de su figura, vaya encima o debajo.
                var below = item is Text { Paragraphs: [var last1] } && _captions.Contains(last1) && current.LastOrDefault() is Grid or Drawing;
                if (current.Count > 0 && !below && Scale(next) < Readable)
                {
                    next = [item];
                    if (item is not Text && current[^1] is Text { Paragraphs: [.. var before, var caption] }
                        && (_captions.Contains(caption)
                            ? !(before.Count == 0 && current.Count > 1 && current[^2] is Grid or Drawing) // Esa es la leyenda de lo que tiene encima.
                            : caption.PlainText.TrimEnd().EndsWith(':'))) // «Como se ve en el diagrama:» tampoco se separa de él.
                    {
                        next.Insert(0, new Text([caption]));
                        current.RemoveAt(current.Count - 1);
                        if (before.Count > 0)
                        {
                            current.Add(new Text(before));
                        }
                    }

                    if (current.Count > 0)
                    {
                        Add(title, current);
                    }
                }

                current = next;
            }

            Add(title, current);
        }

        /// <summary>Un párrafo que no cabe en una diapositiva, partido por frases.</summary>
        private static IEnumerable<Paragraph> Portions(Paragraph paragraph)
        {
            const int limit = 600;
            while (paragraph.PlainText is { Length: > limit } text)
            {
                var cut = text.LastIndexOf(". ", limit, StringComparison.Ordinal);
                cut = cut > limit / 3 ? cut + 1 : text.LastIndexOf(' ', limit);
                if (cut <= 0)
                {
                    break;
                }

                var (first, rest) = (new List<Inline>(), new List<Inline>());
                var at = 0;
                foreach (var inline in paragraph.Inlines)
                {
                    var length = inline.PlainText.Length;
                    if (at + length <= cut)
                    {
                        first.Add(inline);
                    }
                    else if (at >= cut || inline is not TextRun run)
                    {
                        rest.Add(inline);
                    }
                    else
                    {
                        first.Add(run with { Text = run.Text[..(cut - at)] });
                        rest.Add(run with { Text = run.Text[(cut - at)..].TrimStart() });
                    }

                    at += length;
                }

                yield return paragraph with { Inlines = [.. first] };
                paragraph = paragraph with { Inlines = [.. rest] };
            }

            yield return paragraph;
        }

        /// <summary>Una tabla que no cabe en una diapositiva, partida entre filas y con su cabecera en cada parte.</summary>
        private IEnumerable<Grid> Portions(Grid grid)
        {
            var table = grid.Table;
            var header = table.Rows.TakeWhile(r => r.RepeatHeader).ToImmutableArray();
            header = header.IsEmpty && table.Rows.Length > 2 ? [table.Rows[0]] : header;
            var top = header.Sum(r => HeightOf(r, table, Readable));
            var rows = new List<TableRow>();
            var height = top;
            foreach (var row in table.Rows.Skip(header.Length))
            {
                var own = HeightOf(row, table, Readable);
                if (rows.Count > 0 && height + own > _body.Height.Points && !row.Cells.Any(c => c.Merge == VerticalMerge.Continue))
                {
                    yield return new Grid(table with { Rows = [.. header, .. rows] });
                    (rows, height) = ([], top);
                }

                rows.Add(row);
                height += own;
            }

            yield return rows.Count == table.Rows.Length ? grid : new Grid(table with { Rows = [.. header, .. rows] });
        }

        private Length Half => _body.Width * 0.49;

        /// <summary>Un texto y un solo dibujo que no es muy apaisado van uno al lado del otro.</summary>
        private bool SideBySide(List<Item> items) => _body.Width > _body.Height && items.TrueForAll(i => i.Column is null) && items is [Text, Drawing] or [Drawing, Text]
            && items.OfType<Text>().First().Paragraphs.Exists(p => !_captions.Contains(p)) // Una leyenda sola va debajo.
            && items.OfType<Drawing>().First() is var drawing && drawing.Width.Emu < drawing.Height.Emu * 1.6;

        /// <summary>La mayor escala con la que caben las piezas en el sitio del contenido.</summary>
        private double Scale(List<Item> items)
        {
            var beside = SideBySide(items);
            for (var step = 20; step > Smallest * 20; step--)
            {
                var scale = step / 20d;
                var needed = beside
                    ? items.OfType<Text>().Sum(t => HeightOf(t, scale, Half.Points))
                    : HeightOf(items, scale);
                if (needed <= _body.Height.Points)
                {
                    return scale;
                }
            }

            return Smallest;
        }

        /// <summary>Lo que ocupan las piezas una debajo de otra; de las columnas cuenta la más larga.</summary>
        private double HeightOf(List<Item> items, double scale)
        {
            var (bottom, top, last) = (0d, 0d, 0d);
            SlideColumn? column = null;
            foreach (var item in items)
            {
                if (item.Column != column)
                {
                    (top, last) = item.Column is { } next && next.Group == column?.Group ? (top, top) : (bottom, bottom);
                    column = item.Column;
                }

                last += HeightOf(item, scale, _body.Width.Points * (column?.Width ?? 1)) + Gap;
                bottom = Math.Max(bottom, last);
            }

            return bottom - Gap;
        }

        /// <summary>Alto aproximado de una pieza, en puntos: el modelo no mide letras.</summary>
        private double HeightOf(Item item, double scale, double width) => item switch
        {
            Text text => 8 + text.Paragraphs.Sum(p => HeightOf(p, scale, width - 15)),
            Grid grid => grid.Table.Rows.Sum(r => HeightOf(r, grid.Table, scale)),
            Drawing drawing => drawing.Height.Points * scale,
            _ => 0,
        };

        private double HeightOf(Paragraph paragraph, double scale, double width)
        {
            var size = scale * paragraph.Inlines.Select(i => (i as TextRun)?.Format.Size ?? SizeOf(paragraph)).DefaultIfEmpty(_bodySize).Max();
            var room = Math.Max(size * 4, width - (paragraph.List is { List: > 0 } item ? 36 * (item.Level + 1) : 0));
            var lines = paragraph.PlainText.Split('\n').Sum(l => Math.Max(1, Math.Ceiling(l.Length * size * 0.5 / room)));
            var formulas = paragraph.Inlines.OfType<Equation>().Count(e => e.Display) * size * 1.6;
            return (lines * size * 1.1) + formulas + (10 * scale);
        }

        private double HeightOf(TableRow row, Table table, double scale)
        {
            var at = 0;
            var lines = 1d;
            foreach (var cell in row.Cells)
            {
                var span = Math.Max(1, cell.GridSpan);
                var width = Math.Max(20, Sum(table.Grid.Skip(at).Take(span)).Points - 14.4);
                lines = Math.Max(lines, cell.Blocks.Sum(b => Math.Max(1, Math.Ceiling(b.PlainText.Length * _tableSize * scale * 0.52 / width))));
                at += span;
            }

            return (lines * _tableSize * scale * 1.2) + 7.2;
        }

        /// <summary>Tamaño del texto de un párrafo según su nivel de lista, como en la maqueta de PowerPoint.</summary>
        private double SizeOf(Paragraph paragraph) => paragraph.List is { List: > 0, Level: > 0 and var level }
            ? _bodySize * (level switch { 1 => 24, 2 => 20, _ => 18 }) / 28
            : _bodySize;

        private void Add(ImmutableArray<Inline> title, List<Item> items)
        {
            var (anchor, page) = _template.Create((items.Count == 0 ? _template.SlideLayouts.FirstOrDefault(l => l.Placeholders is [{ Role: SlideRole.Title }]) : null) ?? _layout);
            var scale = Scale(items);
            var beside = SideBySide(items);
            var (x, y, width, height) = (_body.X, _body.Y, beside ? Half : _body.Width, _body.Height);
            var order = 2L;
            var placed = false;
            var objects = new List<Inline>();
            var (columnTop, lowest) = (y, y);
            SlideColumn? column = null;
            foreach (var item in items)
            {
                if (item.Column != column)
                {
                    y = item.Column is { } next && next.Group == column?.Group ? columnTop : lowest;
                    columnTop = y;
                    column = item.Column;
                    (x, width) = (_body.X + (_body.Width * (column?.Left ?? 0)), _body.Width * (column?.Width ?? 1));
                }

                var room = beside ? height : Length.FromPoints(HeightOf(item, scale, width.Points));
                switch (item)
                {
                    case Text text:
                        // El primer texto va en el marcador de la maqueta y los demás, en cuadros de texto. Se reducen como en
                        // PowerPoint, con una escala de la forma, y cada letra conserva su tamaño.
                        var box = placed ? new Shape(width, room, []) { Line = null } : _body with { X = default, Y = default };
                        placed = true;
                        objects.Add(Place(box with
                        {
                            Blocks = [.. text.Paragraphs],
                            TextScale = scale,
                            Width = width,
                            Height = items.Count == 1 ? height : room,
                            Floating = At(x, y, ++order),
                        }));
                        break;
                    case Grid grid:
                        var wide = Sum(grid.Table.Grid);
                        objects.Add(Place(new Shape(wide, room, [Scaled(grid.Table, scale)]) { Line = null, Floating = At(x + ((width - wide) * 0.5), y, ++order) }));
                        break;
                    case Drawing drawing:
                        var fit = Math.Min(beside ? 1 : scale, Math.Min(width.Emu / (double)Math.Max(1, drawing.Width.Emu), height.Emu / (double)Math.Max(1, drawing.Height.Emu)));
                        var (w, h) = (drawing.Width * fit, drawing.Height * fit);
                        var at = At(x + ((width - w) * 0.5), beside ? y + ((height - h) * 0.5) : y, ++order);
                        objects.Add(drawing.Inline is Image image
                            ? image with { Width = w, Height = h, Floating = at }
                            : Place(AsShape(drawing.Inline)! with { Width = w, Height = h, Floating = at }));
                        break;
                }

                if (beside)
                {
                    x += _body.Width - Half;
                }
                else
                {
                    y += room + Length.FromPoints(Gap);
                    lowest = y > lowest ? y : lowest;
                }
            }

            var filled = Filled(anchor, shape => shape.Role == SlideRole.Title && !title.IsEmpty ? Fitted(shape with { Blocks = [Prototype(shape, title)] }) : null);
            _slides.Add((anchor with { Inlines = [.. filled, .. objects] }, page));
        }

        private Table Scaled(Table table, double scale)
        {
            return table with
            {
                Rows = [.. table.Rows.Select(r => r with { MinHeight = Length.FromPoints(Math.Min(HeightOf(r, table, scale), _body.Height.Points)), Cells = [.. r.Cells.Select(c => c with { Blocks = [.. c.Blocks.Select(b => b is Paragraph p ? Smaller(p) : b)] })] })],
            };

            Paragraph Smaller(Paragraph paragraph) => scale >= 1 ? paragraph : paragraph with
            {
                Inlines = [.. paragraph.Inlines.Select(i => i is TextRun run ? run with { Format = run.Format with { Size = HalfPoint((run.Format.Size ?? _tableSize) * scale) } } : i)],
            };
        }
    }
}
