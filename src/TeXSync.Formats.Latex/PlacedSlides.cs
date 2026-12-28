using System.Collections.Immutable;
using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>Una diapositiva con sus objetos sueltos, sin grupos, y cada uno con el aspecto de su texto aparte.</summary>
internal sealed record PlacedSlide(SlideSheet? Sheet, ImmutableArray<PlacedObject> Backdrop, ImmutableArray<PlacedObject> Objects, string? Notes);

/// <param name="Shape">En su sitio de la diapositiva (<see cref="Shape.X"/>, <see cref="Shape.Y"/>); su texto solo lleva lo que se aparta de <paramref name="Look"/>.</param>
internal sealed record PlacedObject(Shape Shape, SlideTextLook Look);

/// <summary>El aspecto de casi todo el texto de un objeto: va una vez, en sus opciones.</summary>
internal sealed record SlideTextLook(double Size, string Font, string Color, bool Bold, bool Italic, ParagraphAlignment Alignment, double Pitch, double Gap, double Indent, double Hanging, bool NoWrap)
{
    public IEnumerable<string> Options(LatexWriter writer, bool isTable)
    {
        static string Number(double value) => LatexWriter.Number(value);
        yield return "letra=" + Number(Size);
        yield return "renglon=" + Number(Pitch);
        yield return Color == "000000" ? string.Empty : "color=" + Color;
        yield return Bold ? "negrita" : string.Empty;
        yield return Italic ? "cursiva" : string.Empty;
        yield return writer.SlideFont(Font) is { Length: > 0 } command ? "fuente=" + command : string.Empty;
        if (isTable)
        {
            yield break;
        }

        yield return Alignment switch { ParagraphAlignment.Center => "alinea=centro", ParagraphAlignment.Right => "alinea=derecha", ParagraphAlignment.Justify => "alinea=justificada", _ => string.Empty };
        yield return NoWrap ? "sincorte" : string.Empty;
        yield return Gap > 0 ? "separacion=" + Number(Gap) : string.Empty;
        if (Indent > 0)
        {
            yield return "sangria=" + Number(Indent);
            yield return "colgante=" + Number(Hanging);
        }
    }
}

/// <summary>Prepara una presentación colocada para escribirla: deshace los grupos y saca de cada texto su aspecto común.</summary>
internal sealed class PlacedSlides
{
    private readonly Document _document;
    private readonly ImmutableDictionary<int, ListDefinition>.Builder _lists = ImmutableDictionary.CreateBuilder<int, ListDefinition>();

    public PlacedSlides(Document document)
    {
        _document = document;
        Slides = [.. Enumerable.Range(0, document.Blocks.Length).Where(i => document.Blocks[i] is Paragraph).Select(Slide)];
    }

    /// <summary>La letra del estilo normal de la presentación, y la de un objeto que no dice otra.</summary>
    public const double NormalSize = 18;

    public List<PlacedSlide> Slides { get; }

    public ImmutableDictionary<int, ListDefinition> Lists => _lists.ToImmutable();

    /// <summary>La letra que lleva la mayor parte del texto.</summary>
    public string MainFont => Slides.SelectMany(s => s.Backdrop.Concat(s.Objects)).GroupBy(o => o.Look.Font, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Sum(o => o.Shape.Blocks.Sum(b => b.PlainText.Length))).Select(g => g.Key).FirstOrDefault() ?? Fonts.Default;

    /// <summary>
    /// ¿Tiene un aspecto que se perdería como texto seguido? Fondos, colores, letras, dibujos o recuadros. Una sin diseño, como la
    /// que sale de una de Beamer corriente, se escribe con las órdenes de siempre.
    /// </summary>
    public static bool HasDesign(Document document)
    {
        bool Styled(Shape shape) => shape.Line is not null && shape.Picture is null || (shape.Fill is { } fill && fill != "FFFFFF") || shape.Gradient is not null || shape.FillPicture is not null || shape.Children.Any(Styled) || !shape.Diagram.IsEmpty;
        bool Coloured(Shape shape) => shape.Role is SlideRole.Title or SlideRole.Subtitle or SlideRole.Body && shape.Blocks.OfType<Paragraph>().Any(p => document.Styles.Resolve(p) is { Color: { } color } && color != "000000");
        for (var i = 0; i < document.Blocks.Length; i++)
        {
            var sheet = document.PageOf(i).Slide;
            if (sheet?.Background is { } background && Styled(background) || sheet?.Objects.Any(Styled) == true || document.ObjectsOf(i).Any(o => Styled(o.Shape) || Coloured(o.Shape)))
            {
                return true;
            }
        }

        return false;
    }

    public PlacedSlide Slide(int index)
    {
        var sheet = _document.PageOf(index).Slide;
        var backdrop = sheet is null ? [] : (sheet.Background is { } background ? [background] : Enumerable.Empty<Shape>()).Concat(sheet.Objects).SelectMany(s => Loose(s, s.X, s.Y)).ToImmutableArray();
        var objects = _document.ObjectsOf(index).SelectMany(o => Loose(o.Shape, o.Shape.Floating?.OffsetX ?? o.Shape.X, o.Shape.Floating?.OffsetY ?? o.Shape.Y)).ToImmutableArray();
        return new PlacedSlide(sheet, backdrop, objects, ((Paragraph)_document.Blocks[index]).Notes);
    }

    /// <summary>Las formas de un grupo, cada una en su sitio de la diapositiva y con su giro.</summary>
    private IEnumerable<PlacedObject> Loose(Shape shape, Length x, Length y)
    {
        var children = shape.Children.IsEmpty ? shape.Diagram : shape.Children;
        if (children.IsEmpty || shape.Fill is not null || shape.Line is not null || shape.Blocks.Any(b => b.PlainText.Length > 0))
        {
            yield return Placed(shape with { X = x, Y = y, Floating = null, Children = [], Diagram = [] });
        }

        foreach (var child in children)
        {
            var (left, top) = (x + child.X, y + child.Y);
            var turned = child;
            if (shape.Rotation != 0)
            {
                var angle = shape.Rotation * Math.PI / 180;
                var (dx, dy) = ((left - x).Points + (child.Width.Points / 2) - (shape.Width.Points / 2), (top - y).Points + (child.Height.Points / 2) - (shape.Height.Points / 2));
                left = Length.FromPoints(x.Points + (shape.Width.Points / 2) + (dx * Math.Cos(angle)) - (dy * Math.Sin(angle)) - (child.Width.Points / 2));
                top = Length.FromPoints(y.Points + (shape.Height.Points / 2) + (dx * Math.Sin(angle)) + (dy * Math.Cos(angle)) - (child.Height.Points / 2));
                turned = child with { Rotation = child.Rotation + shape.Rotation };
            }

            foreach (var inner in Loose(turned, left, top))
            {
                yield return inner;
            }
        }
    }

    private static IEnumerable<Paragraph> Paragraphs(IEnumerable<Block> blocks) => blocks.SelectMany(b => b switch
    {
        Paragraph paragraph => [paragraph],
        Table table => Paragraphs(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks)),
        _ => [],
    });

    private ParagraphStyle Style(Paragraph paragraph) => _document.Styles.Resolve(paragraph) is var style && paragraph.Alignment is { } own ? style with { Alignment = own } : style;

    private static bool HasContent(Paragraph paragraph) => paragraph.Inlines.Any(i => i is Equation || i.PlainText.Trim().Length > 0);

    private PlacedObject Placed(Shape shape)
    {
        var texts = Paragraphs(shape.Blocks).Where(HasContent).ToList();
        var runs = texts.SelectMany(p => p.Inlines.Where(i => i is TextRun or PreservedInline { Shape: null } && i.PlainText.Trim().Length > 0).Select(i => (Look: LookOf(shape, p, FormatOf(i)), i.PlainText.Length))).ToList();
        T Prevailing<T>(Func<(double Size, string Font, string Color, bool Bold, bool Italic), T> value, T otherwise) => runs.Count == 0 ? otherwise
            : runs.GroupBy(r => value(r.Look)).OrderByDescending(g => g.Sum(r => r.Length)).First().Key;

        var styles = texts.ConvertAll(Style);
        var size = Prevailing(l => l.Size, NormalSize);
        var font = Prevailing(l => l.Font, Fonts.Default);
        var spacing = styles.Count > 0 ? styles[0] : ParagraphStyle.Default;
        var single = size * Fonts.LineHeight(font);
        var pitch = spacing.ExactLineHeight ?? (single * Math.Max(0.5, spacing.LineSpacing - shape.LineReduction));
        var gaps = Enumerable.Range(1, Math.Max(0, styles.Count - 1)).Select(i => (styles[i - 1].SpaceAfter + styles[i].SpaceBefore) * shape.TextScale).ToList();
        var item = texts.Zip(styles).FirstOrDefault(t => _document.Styles.ListOf(t.First) is { Level: 0 }).Second;
        var look = new SlideTextLook(
            size,
            font,
            Prevailing(l => l.Color, "000000"),
            runs.Count > 0 && runs.TrueForAll(r => r.Look.Bold),
            runs.Count > 0 && runs.TrueForAll(r => r.Look.Italic),
            styles.Count == 0 ? ParagraphAlignment.Left : styles.GroupBy(s => s.Alignment).OrderByDescending(g => g.Count()).First().Key,
            pitch,
            gaps.Count == 0 ? 0 : gaps.GroupBy(g => Math.Round(g, 1)).OrderByDescending(g => g.Count()).First().Key,
            item?.LeftIndent ?? 0,
            item is null ? 0 : Math.Max(0, -item.FirstLineIndent),
            shape.NoWrap && shape.Blocks.Any(b => b is Paragraph));

        var list = 0;
        return new PlacedObject(shape with { Blocks = [.. shape.Blocks.SelectMany(b => Mapped(shape, b, look, look.Size, ref list))] }, look);
    }

    private static RunFormat FormatOf(Inline inline) => inline switch { TextRun run => run.Format, PreservedInline preserved => preserved.Format, _ => default };

    private (double Size, string Font, string Color, bool Bold, bool Italic) LookOf(Shape shape, Paragraph paragraph, RunFormat format)
    {
        var style = Style(paragraph);
        var color = format.Color ?? shape.TextColor ?? style.Color ?? "000000";
        return (Math.Round((format.Size ?? style.FontSize) * shape.TextScale, 1), format.Font ?? style.FontFamily ?? Fonts.Default, color.Length == 6 ? color.ToUpperInvariant() : "000000", format.Bold || style.Bold, format.Italic || style.Italic);
    }

    /// <param name="size">La letra que ya se da por puesta: una tabla mide con la suya.</param>
    private ImmutableArray<Block> Mapped(Shape shape, Block block, SlideTextLook look, double size, ref int list)
    {
        if (block is Table table)
        {
            var inner = 0;
            return
            [
                table with
                {
                    Origin = null,
                    Wrapper = null,
                    StyleId = null,
                    Borders = _document.Styles.BordersOf(table),
                    Rows = [.. table.Rows.Select(r => r with
                    {
                        Origin = null,
                        Wrapper = null,
                        Cells = [.. r.Cells.Select(c => c with { Origin = null, Wrapper = null, Blocks = [.. c.Blocks.SelectMany(b => Mapped(shape, b, look with { Alignment = ParagraphAlignment.Left }, NormalSize, ref inner))] })],
                    })],
                },
            ];
        }

        if (block is not Paragraph paragraph)
        {
            return [new Paragraph(null, [new TextRun(block.PlainText)])];
        }

        var style = Style(paragraph);
        ListItem? item = null;
        if (HasContent(paragraph) && _document.Styles.ListOf(paragraph) is { } own && _document.Styles.Lists.GetValueOrDefault(own.List)?.Level(own.Level) is { Format: not NumberFormat.None } level)
        {
            if (list == 0)
            {
                list = _lists.Count + 1;
                _lists[list] = ListDefinition.Default(numbered: false, list);
            }

            var at = Math.Min(own.Level, 8);
            var shown = level.Format is NumberFormat.Bullet ? ListDefinition.Default(numbered: false, list).Level(at)! : level with { Font = null, Scale = 1 };
            _lists[list] = _lists[list] with { Levels = _lists[list].Levels.SetItem(at, shown) };
            item = new ListItem(list, at);
        }

        var inlines = paragraph.Inlines.Select(i => i is PreservedInline { Kind: Model.Slides.NumberField } number ? new TextRun(SlideObjects.NumberMark, number.Format) : i);
        return
        [
            new Paragraph(null, Model.Slides.PlainInlines(inlines, format =>
            {
                var own = LookOf(shape, paragraph, format);
                return format with
                {
                    Size = Math.Abs(own.Size - size) < 0.25 ? null : own.Size,
                    Font = own.Font.Equals(look.Font, StringComparison.OrdinalIgnoreCase) ? null : own.Font,
                    Color = own.Color == look.Color ? null : own.Color,
                    Bold = own.Bold && !look.Bold,
                    Italic = own.Italic && !look.Italic,
                };
            }))
            {
                List = item,
                Alignment = style.Alignment == look.Alignment ? null : style.Alignment,
            },
        ];
    }
}
