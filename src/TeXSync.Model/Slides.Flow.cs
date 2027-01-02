using System.Collections.Immutable;
using System.Globalization;

namespace TeXSync.Model;

/// <summary>
/// Presentaciones como texto seguido (Beamer): cada diapositiva empieza en un párrafo con el estilo
/// <see cref="TitleStyle"/>, que salta de página y está vacío si no tiene título. A esta forma se pasa una presentación de
/// PowerPoint para guardarla en LaTeX o convertirla en artículo.
/// </summary>
public static partial class Slides
{
    /// <summary>Título de la diapositiva; empieza una nueva.</summary>
    public const string TitleStyle = "SlideTitle";

    public const string SubtitleStyle = "SlideSubtitle";

    /// <summary>Título de un recuadro dentro de la diapositiva.</summary>
    public const string BlockTitleStyle = "BlockTitle";

    /// <summary>
    /// Notas del orador dentro de un artículo, tras el contenido de su diapositiva: un artículo no tiene otro sitio para ellas. Al
    /// volver a presentación son otra vez las notas.
    /// </summary>
    public const string NotesStyle = "SpeakerNotes";

    /// <summary>Tamaño del texto de una diapositiva de Beamer, en puntos.</summary>
    private const double FlowSize = 11;

    /// <summary>El azul del tema por defecto de Beamer.</summary>
    private const string BeamerBlue = "3333B2";

    /// <summary>¿Empieza una diapositiva en este bloque de una presentación en texto seguido?</summary>
    public static bool StartsSlide(Block block) => block is Paragraph { StyleId: TitleStyle } or Paragraph { Format.PageBreakBefore: true };

    /// <summary>
    /// Empieza una diapositiva en el cursor de una presentación en texto seguido: pone su título, vacío, y lo que venía
    /// detrás queda en ella. Dentro de una tabla no hace nada.
    /// </summary>
    public static (Document Document, TextPosition Caret) InsertSlide(this Document document, TextPosition at)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (at.Paragraph.Steps.Length != 1)
        {
            return (document, at);
        }

        var index = at.Paragraph.Index;
        if (at.Offset > 0)
        {
            var length = document.ParagraphAt(at.Paragraph).PlainText.Length;
            document = at.Offset < length ? document.SplitParagraph(at).Document : document;
            index++;
        }

        return (document with { Blocks = document.Blocks.Insert(index, new Paragraph(TitleStyle, [])) }, new TextPosition(new BlockPath([index]), 0));
    }

    /// <summary>Los estilos propios de una presentación en texto seguido, a partir del de su texto.</summary>
    public static ImmutableDictionary<string, ParagraphStyle> FlowStyles(ParagraphStyle normal)
    {
        ArgumentNullException.ThrowIfNull(normal);
        ParagraphStyle Heading(string id, string name, double scale, int priority) => normal with
        {
            Id = id,
            Name = name,
            FontSize = HalfPoint(normal.FontSize * scale),
            Color = BeamerBlue,
            Alignment = ParagraphAlignment.Left,
            FirstLineIndent = 0,
            SpaceBefore = 0,
            SpaceAfter = 6,
            KeepWithNext = true,
            Quick = true,
            Priority = priority,
        };
        var centered = normal with { Alignment = ParagraphAlignment.Center, FirstLineIndent = 0, Quick = true };
        return new Dictionary<string, ParagraphStyle>
        {
            ["Normal"] = normal,
            [TitleStyle] = Heading(TitleStyle, "Título de diapositiva", 1.31, 2) with { PageBreakBefore = true, HeadingLevel = 1 },
            [SubtitleStyle] = Heading(SubtitleStyle, "Subtítulo de diapositiva", 1, 3),
            [BlockTitleStyle] = Heading(BlockTitleStyle, "Título de recuadro", 1.09, 4) with { SpaceBefore = 6, SpaceAfter = 3 },
            ["Title"] = centered with { Id = "Title", Name = "Title", FontSize = HalfPoint(normal.FontSize * 1.31), Color = BeamerBlue, SpaceBefore = normal.FontSize * 3, SpaceAfter = normal.FontSize, Priority = 20 },
            ["Subtitle"] = centered with { Id = "Subtitle", Name = "Subtitle", SpaceAfter = normal.FontSize * 0.7, Priority = 21 },
        }.ToImmutableDictionary();
    }

    /// <summary>
    /// Una presentación de objetos colocados, como texto seguido: de cada diapositiva, el título y luego lo demás de arriba
    /// abajo y de izquierda a derecha. Se pierden la posición, el fondo y las formas sin texto. Una que ya es texto seguido
    /// no cambia.
    /// </summary>
    public static Document AsFlow(this Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!document.ArePlaced())
        {
            return document;
        }

        // Beamer trabaja con hojas de unos 9 cm de alto: la misma proporción, a la altura de su 4:3 o de su 16:9.
        var source = document.Page!;
        var height = Length.FromMillimeters(source.Width.Emu >= source.Height.Emu * 1.5 ? 90 : 96);
        var scale = height.Emu / (double)source.Height.Emu;
        var side = Length.FromMillimeters(10);
        var page = new PageSetup(source.Width * scale, height, source.Orientation, new PageMargins(Length.FromMillimeters(4), side, Length.FromMillimeters(5), side, default, default, default));
        var normal = ParagraphStyle.Default with { FontSize = FlowSize, SpaceAfter = 4, Language = document.Styles.DefaultParagraph.Language, Quick = true, Priority = 1 };
        var reader = new FlowReader(document, scale, page.Width - side - side, page.Height);
        for (var slide = 0; slide < document.Blocks.Length; slide++)
        {
            reader.Read(slide);
        }

        return new Document(reader.Blocks.ToImmutable())
        {
            Kind = DocumentKind.Presentation,
            Page = page,
            Resources = document.Resources,
            Styles = new StyleSheet(FlowStyles(normal), ImmutableDictionary<string, BorderSet>.Empty, normal) { Lists = reader.Lists.ToImmutable(), AddsParagraphSpacing = true },
        };
    }

    /// <summary>
    /// Una presentación como artículo en una página de este tamaño: los títulos de diapositiva son títulos de sección, y las
    /// diapositivas seguidas con el mismo título, una sola sección.
    /// </summary>
    public static Document AsArticle(this Document document, PageSetup page)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(page);
        if (document.Kind == DocumentKind.Article)
        {
            return document;
        }

        var flow = document.AsFlow();
        var normal = ParagraphStyle.Default with { FontSize = FlowSize, SpaceAfter = 8, LineSpacing = 1.08, Language = flow.Styles.DefaultParagraph.Language };

        // El tamaño directo se dio para una diapositiva: en el artículo guarda la proporción con el texto.
        var ratio = normal.FontSize / flow.Styles.DefaultParagraph.FontSize;
        ImmutableArray<Inline> Resized(Paragraph paragraph, bool heading) =>
            [.. paragraph.Inlines.Select(i => i is TextRun { Format.Size: { } size } run ? run with { Format = run.Format with { Size = heading ? null : HalfPoint(size * ratio) } } : i)];
        Paragraph Heading(Paragraph paragraph, string style) => new(style, Resized(paragraph, heading: true));

        var blocks = ImmutableArray.CreateBuilder<Block>();
        var last = string.Empty;
        string? notes = null;
        void AddNotes()
        {
            blocks.AddRange((notes ?? string.Empty).Split('\n').Where(l => l.Trim().Length > 0).Select(l => new Paragraph(NotesStyle, [new TextRun(l)])));
            notes = null;
        }

        foreach (var block in flow.Blocks)
        {
            switch (block)
            {
                case Paragraph { StyleId: TitleStyle } title:
                    AddNotes();
                    notes = title.Notes;
                    var text = title.PlainText.Trim();
                    if (text.Length > 0 && text != last)
                    {
                        blocks.Add(Heading(title, "Heading1"));
                        last = text;
                    }

                    break;
                case Paragraph { StyleId: SubtitleStyle or BlockTitleStyle } heading:
                    blocks.Add(Heading(heading, "Heading2"));
                    break;
                case Paragraph paragraph:
                    blocks.Add(paragraph with { Format = paragraph.Format with { PageBreakBefore = null }, Inlines = Resized(paragraph, heading: false) });
                    break;
                default:
                    blocks.Add(block);
                    break;
            }
        }

        AddNotes();
        return flow with
        {
            Kind = DocumentKind.Article,
            Page = page,
            Headers = HeaderSet.Empty,
            Info = document.Info,
            Blocks = [.. blocks.Select(b => b.Column is null ? b : b with { Column = null })],
            Styles = flow.Styles with
            {
                AddsParagraphSpacing = false,
                Paragraphs = StyleSheet.Headings.ToImmutableDictionary(s => s.Key, s => s.Value with { Language = normal.Language, SpaceAfter = 4 })
                    .SetItem("Caption", normal with { Id = "Caption", Name = "caption", Italic = true, Alignment = ParagraphAlignment.Center })
                    .SetItem(NotesStyle, normal with { Id = NotesStyle, Name = "Notas del orador", FontSize = HalfPoint(FlowSize * 0.9), Color = "595959", LeftIndent = 18, SpaceAfter = 4, Quick = true, Priority = 30 }),
                DefaultParagraph = normal,
            },
        };
    }

    private static double HalfPoint(double size) => Math.Round(size * 2) / 2;

    /// <summary>Pasa los objetos de las diapositivas a párrafos, tablas e imágenes.</summary>
    private sealed class FlowReader(Document document, double scale, Length width, Length height)
    {
        public ImmutableArray<Block>.Builder Blocks { get; } = ImmutableArray.CreateBuilder<Block>();

        public ImmutableDictionary<int, ListDefinition>.Builder Lists { get; } = ImmutableDictionary.CreateBuilder<int, ListDefinition>();

        public void Read(int slide)
        {
            var objects = document.ObjectsOf(slide).Select(o => o.Shape).Where(s => s.Role != SlideRole.Footer)
                .OrderBy(s => s.Role == SlideRole.Title ? 0 : 1).ThenBy(s => s.Floating?.OffsetY?.Emu ?? 0).ThenBy(s => s.Floating?.OffsetX?.Emu ?? 0).ToList();
            var opening = objects.Exists(s => s.Role == SlideRole.Subtitle);
            var title = objects.Find(s => s.Role == SlideRole.Title);
            Blocks.Add(new Paragraph(TitleStyle, !opening && title is not null ? Joined(title) : []) { Notes = (document.Blocks[slide] as Paragraph)?.Notes });
            foreach (var (shape, column) in Arranged([.. objects.Where(s => opening || !ReferenceEquals(s, title))], opening))
            {
                _column = column;
                if (opening && shape.Role is SlideRole.Title or SlideRole.Subtitle)
                {
                    var style = shape.Role == SlideRole.Title ? "Title" : "Subtitle";
                    Blocks.AddRange(shape.Blocks.OfType<Paragraph>().Where(HasContent).Select(p => new Paragraph(style, Inlines(p))));
                    continue;
                }

                Add(shape);
            }
        }

        /// <summary>La columna de los objetos que se están pasando.</summary>
        private SlideColumn? _column;

        private int _groups;

        private Length Room => width * (_column?.Width ?? 1);

        private void Put(Block block) => Blocks.Add(_column is null ? block : block with { Column = _column });

        /// <summary>
        /// Los objetos en el orden en que se leen. Los que están unos al lado de otros van en dos o tres columnas; si son más,
        /// son piezas sueltas de un dibujo y se quedan de arriba abajo.
        /// </summary>
        private List<(Shape Shape, SlideColumn? Column)> Arranged(List<Shape> shapes, bool opening)
        {
            shapes = [.. shapes.Where(Shows)];
            var all = shapes.ConvertAll(s => (s, (SlideColumn?)null));
            if (opening || shapes.Count < 2 || shapes.Exists(s => s.Floating is null))
            {
                return all;
            }

            var arranged = new List<(Shape, SlideColumn?)>();
            for (var at = 0; at < shapes.Count;)
            {
                // Una franja: lo que se solapa en altura con lo anterior.
                var (end, bottom) = (at + 1, Bottom(shapes[at]));
                while (end < shapes.Count && Top(shapes[end]) < bottom - (Math.Min(shapes[end].Height.Emu, shapes[end - 1].Height.Emu) * 0.3))
                {
                    bottom = Math.Max(bottom, Bottom(shapes[end++]));
                }

                var columns = new List<List<Shape>>();
                var right = long.MinValue;
                foreach (var shape in shapes[at..end].OrderBy(Left))
                {
                    if (columns.Count == 0 || Left(shape) < right - (document.Page!.Width.Emu * 0.03))
                    {
                        if (columns.Count == 0)
                        {
                            columns.Add([]);
                        }
                    }
                    else
                    {
                        columns.Add([]);
                    }

                    columns[^1].Add(shape);
                    right = Math.Max(right, Left(shape) + shape.Width.Emu);
                }

                var page = (double)document.Page!.Width.Emu;
                var widths = columns.ConvertAll(c => (c.Max(s => Left(s) + s.Width.Emu) - c.Min(Left)) / page);
                if (columns.Count is 2 or 3 && widths.TrueForAll(w => w > 0.15))
                {
                    _groups++;
                    var fit = Math.Min(1, (1 - (0.02 * (columns.Count - 1))) / widths.Sum());
                    var (left, gap) = (0d, (1 - (widths.Sum() * fit)) / (columns.Count - 1));
                    for (var i = 0; i < columns.Count; i++)
                    {
                        var column = new SlideColumn(_groups, i, left, widths[i] * fit);
                        arranged.AddRange(columns[i].OrderBy(Top).Select(s => (s, (SlideColumn?)column)));
                        left += column.Width + gap;
                    }
                }
                else
                {
                    arranged.AddRange(all[at..end]);
                }

                at = end;
            }

            return arranged;

            static long Left(Shape shape) => shape.Floating?.OffsetX?.Emu ?? 0;
            static long Top(Shape shape) => shape.Floating?.OffsetY?.Emu ?? 0;
            static long Bottom(Shape shape) => Top(shape) + shape.Height.Emu;
            static bool Shows(Shape shape) => shape.Picture is { Length: > 0 } || shape.IsDrawnWhole || !shape.Children.IsEmpty || shape.Blocks.Any(b => b is not Paragraph paragraph || HasContent(paragraph));
        }

        private static bool HasContent(Paragraph paragraph) => paragraph.Inlines.Any(i => i is Equation || i.PlainText.Trim().Length > 0);

        /// <summary>Un título de varios párrafos es uno con saltos de línea.</summary>
        private ImmutableArray<Inline> Joined(Shape title)
        {
            var inlines = ImmutableArray.CreateBuilder<Inline>();
            foreach (var paragraph in title.Blocks.OfType<Paragraph>().Where(HasContent))
            {
                if (inlines.Count > 0)
                {
                    inlines.Add(new TextRun("\n"));
                }

                inlines.AddRange(Inlines(paragraph));
            }

            // El color de los títulos ya lo pone el estilo.
            return [.. inlines.Select(i => i is TextRun { Format.Color: BeamerBlue } run ? run with { Format = run.Format with { Color = null } } : i)];
        }

        private void Add(Shape shape)
        {
            if (shape.Picture is { Length: > 0 } picture)
            {
                var fit = Fit(shape.Width * scale, shape.Height * scale);
                Put(Centered(new Image(picture, fit.Width, fit.Height, Crop: shape.Crop) { Frame = shape.IsPlainPicture ? null : shape }));
            }
            else if (shape.IsDrawnWhole)
            {
                var fit = Fit(shape.Width * scale, shape.Height * scale);
                Put(Centered(Place(shape with { Width = fit.Width, Height = fit.Height, Floating = null, Source = null })));
            }
            else
            {
                foreach (var child in shape.Children.OrderBy(c => c.Y.Emu).ThenBy(c => c.X.Emu))
                {
                    Add(child);
                }
            }

            var list = 0;
            _fill = shape.Fill;
            foreach (var block in shape.Blocks)
            {
                switch (block)
                {
                    case Table table:
                        Put(Mapped(table));
                        break;
                    case Paragraph paragraph when HasContent(paragraph):
                        Put(Mapped(paragraph, ref list));
                        break;
                }
            }
        }

        private static Paragraph Centered(Inline inline) => new(null, [inline]) { Alignment = ParagraphAlignment.Center };

        private (Length Width, Length Height) Fit(Length w, Length h)
        {
            var fit = Math.Min(1, Math.Min(Room.Emu / (double)Math.Max(1, w.Emu), height.Emu * 0.65 / Math.Max(1, h.Emu)));
            return (w * fit, h * fit);
        }

        /// <param name="list">Lista de los párrafos de este texto; 0 hasta que alguno lleva viñeta o número.</param>
        private Paragraph Mapped(Paragraph paragraph, ref int list)
        {
            var style = document.Styles.Resolve(paragraph);
            ListItem? item = null;
            if (document.Styles.ListOf(paragraph) is { } own && document.Styles.Lists.GetValueOrDefault(own.List)?.Level(own.Level) is { Format: not NumberFormat.None } level)
            {
                if (list == 0)
                {
                    list = Lists.Count + 1;
                    Lists[list] = ListDefinition.Default(numbered: false, list);
                }

                var at = Math.Min(own.Level, 8);
                var shown = level.Format is NumberFormat.Bullet ? ListDefinition.Default(numbered: false, list).Level(at)! : level with { Font = null, Scale = 1 };
                Lists[list] = Lists[list] with { Levels = Lists[list].Levels.SetItem(at, shown with { LeftIndent = 20 * (at + 1), FirstLineIndent = -14 }) };
                item = new ListItem(list, at);
            }

            return new Paragraph(null, Inlines(paragraph))
            {
                List = item,
                Alignment = (paragraph.Alignment ?? style.Alignment) is ParagraphAlignment.Center or ParagraphAlignment.Right ? paragraph.Alignment ?? style.Alignment : null,
            };
        }

        /// <summary>Los tramos sin origen, con su tamaño en proporción al del texto que los rodea y sin el tipo de letra del tema.</summary>
        private ImmutableArray<Inline> Inlines(Paragraph paragraph)
        {
            var basis = document.Styles.Resolve(paragraph).FontSize;
            return PlainInlines(paragraph.Inlines, format => format with
            {
                Color = _fill is { } fill && IsLight(format.Color) && !IsLight(fill) ? fill : format.Color, // Sin su recuadro, el texto blanco no se vería: toma su color.
                Font = format.Font is "Courier New" or "Consolas" ? "Courier New" : null, // El código sigue siendo código.
                Size = format.Size is { } size && Math.Abs((size / basis) - 1) > 0.05 ? HalfPoint(FlowSize * Math.Clamp(size / basis, 0.6, 2)) : null,
            });
        }

        /// <summary>El relleno de la forma de la que sale el texto.</summary>
        private string? _fill;

        private static bool IsLight(string? color) =>
            color is { Length: 6 } && int.TryParse(color, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb) && (0.299 * (rgb >> 16)) + (0.587 * ((rgb >> 8) & 255)) + (0.114 * (rgb & 255)) > 200;

        private Table Mapped(Table table)
        {
            _fill = null; // En una tabla cada celda conserva su fondo.
            var natural = Sum(table.Grid) * scale;
            var fit = natural.Emu > Room.Emu ? scale * Room.Emu / natural.Emu : scale;
            var list = 0;
            return Bare(table) with
            {
                Borders = document.Styles.BordersOf(table),
                Alignment = ParagraphAlignment.Center,
                Grid = [.. table.Grid.Select(w => w * fit)],
                Rows = [.. table.Rows.Select(r => Bare(r) with
                {
                    MinHeight = r.MinHeight * scale,
                    Cells = [.. r.Cells.Select(c => Bare(c) with { Padding = null, Blocks = [.. c.Blocks.Select(b => b is Paragraph p ? Mapped(p, ref list) : b)] })],
                })],
            };
        }
    }

    private static Length Sum(IEnumerable<Length> widths) => widths.Aggregate(default(Length), (sum, w) => sum + w);

    /// <summary>El nodo sin su sitio en el archivo de donde vino.</summary>
    private static T Bare<T>(T node)
        where T : Node => (T)((Node)node with { Origin = null, Wrapper = null });

    /// <summary>
    /// Contenido en línea para otro formato: texto (con sus vínculos a la web) y ecuaciones. Una nota va entre paréntesis y lo
    /// que solo entiende el formato de origen queda en su texto.
    /// </summary>
    public static ImmutableArray<Inline> PlainInlines(IEnumerable<Inline> inlines, Func<RunFormat, RunFormat> format)
    {
        ArgumentNullException.ThrowIfNull(inlines);
        ArgumentNullException.ThrowIfNull(format);
        var plain = ImmutableArray.CreateBuilder<Inline>();
        foreach (var inline in inlines)
        {
            Wrapper? link = null;
            for (var wrapper = inline.Wrapper; wrapper is not null && link is null; wrapper = wrapper.Outer)
            {
                link = wrapper is { Kind: Wrapper.Link, Target: { Length: > 0 } target } && target[0] != '#' ? new Wrapper(Wrapper.Link) { Target = target } : null;
            }

            switch (inline)
            {
                case { Wrapper: { } wrapped } when wrapped.Is(Wrapper.Deletion):
                    break;
                case Equation equation:
                    plain.Add(new Equation(equation.Latex, equation.Display));
                    break;
                case TextRun run when run.Text.Length > 0:
                    plain.Add(new TextRun(run.Text, format(run.Format)) { Wrapper = link });
                    break;
                case Note note when string.Join(' ', note.Blocks.Select(b => b.PlainText.Trim())) is { Length: > 0 } text:
                    plain.Add(new TextRun(" (" + text + ")", format(default)));
                    break;
                case PreservedInline { Shape: null, Text.Length: > 0 } preserved:
                    plain.Add(new TextRun(preserved.Text, format(preserved.Format)) { Wrapper = link });
                    break;
            }
        }

        return plain.ToImmutable();
    }
}
