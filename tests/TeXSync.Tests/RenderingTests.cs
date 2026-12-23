using System.Collections.Immutable;
using Avalonia;
using TeXSync.Fidelity;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Maquetación de páginas: tamaño real, márgenes, paginación, tablas e imágenes.</summary>
public sealed class RenderingTests
{
    public RenderingTests() => Headless.Start();

    [Fact]
    public void Letter_page_is_816_by_1056_DIP_with_one_inch_margins()
    {
        var page = PageLayout.Paginate(Load(CorpusGenerator.Features()))[0];

        Assert.Equal(new Size(816, 1056), page.Size);
        Assert.Equal(new Rect(96, 96, 624, 864), page.Content);
    }

    [Fact]
    public void Lines_flow_to_the_next_page_when_the_content_box_is_full()
    {
        // Interlineado exacto de 12 pt = 16 DIP; la caja de contenido carta mide 864 DIP: 54 líneas por página.
        var style = ParagraphStyle.Default with { ExactLineHeight = 12 };
        var lines = Enumerable.Range(1, 120).Select(i => (Block)new Paragraph(null, [new TextRun($"Línea {i}")]));
        var document = new Document([.. lines])
        {
            Styles = StyleSheet.Empty with { DefaultParagraph = style },
        };

        var pages = PageLayout.Paginate(document);

        Assert.Equal([54, 54, 12], pages.Select(p => p.Items.OfType<TextPrimitive>().Count()));
        foreach (var page in pages)
        {
            var tops = page.Items.Select(i => i.Bounds.Top).ToList();
            Assert.Equal(page.Content.Top, tops[0], 3);
            Assert.Equal(tops.Order(), tops);
            Assert.All(page.Items, i => Assert.True(i.Bounds.Bottom <= page.Content.Bottom + 0.01, $"{i.Bounds} sale de {page.Content}"));
        }
    }

    [Theory]
    [InlineData(PositionAlignment.Start)]
    [InlineData(PositionAlignment.End)]
    public void Text_flows_beside_a_square_wrapped_image(PositionAlignment side)
    {
        var page = WrapPage(TextWrap.Square, side);
        var image = page.Items.OfType<ImagePrimitive>().Single().Box;
        var lines = page.Items.OfType<TextPrimitive>().ToList();

        var beside = lines.Where(l => l.Bounds.Top < image.Bottom).ToList();
        Assert.True(beside.Count >= 4, $"{beside.Count} líneas al lado");
        Assert.All(beside, l => Assert.True(side == PositionAlignment.Start
            ? l.Bounds.Left >= image.Right + 11.9
            : l.Bounds.Right <= image.Left - 11.9 + 0.5, $"{l.Bounds} frente a {image}"));
        Assert.Contains(lines, l => l.Bounds.Top >= image.Bottom && l.Box.Width == page.Content.Width);
        Assert.Equal((2 * Text.Length) + 1, lines.Sum(l => l.Line.Length));
    }

    [Fact]
    public void Top_and_bottom_wrap_leaves_the_image_band_empty()
    {
        var page = WrapPage(TextWrap.TopAndBottom, PositionAlignment.Start);
        var image = page.Items.OfType<ImagePrimitive>().Single().Box;

        Assert.All(page.Items.OfType<TextPrimitive>(), l => Assert.True(l.Bounds.Bottom <= image.Top || l.Bounds.Top >= image.Bottom, $"{l.Bounds} frente a {image}"));
    }

    [Fact]
    public void Text_in_front_of_an_image_ignores_it()
    {
        var page = WrapPage(TextWrap.InFrontOfText, PositionAlignment.Start);

        Assert.All(page.Items.OfType<TextPrimitive>(), l => Assert.Equal(page.Content.Width, l.Box.Width));
    }

    private const string Text = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. " +
        "Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat. " +
        "Duis aute irure dolor in reprehenderit in voluptate velit esse cillum dolore eu fugiat nulla pariatur. " +
        "Excepteur sint occaecat cupidatat non proident, sunt in culpa qui officia deserunt mollit anim id est laborum.";

    private static LaidOutPage WrapPage(TextWrap wrap, PositionAlignment side)
    {
        var placement = new FloatingPlacement(AnchorFrame.Margin, null, side, AnchorFrame.Paragraph, Length.Zero, PositionAlignment.None, wrap);
        var image = new Image("missing", Length.FromInches(2), Length.FromInches(1), placement);
        var document = new Document([new Paragraph(null, [image, new TextRun(Text + " " + Text)])]);
        return Assert.Single(PageLayout.Paginate(document));
    }

    [Fact]
    public void Inline_images_share_the_line_with_text_like_in_word()
    {
        var logo = new Image("missing", Length.FromInches(1), Length.FromInches(0.5));
        var document = new Document([new Paragraph(null, [new TextRun("ab"), logo, logo, new TextRun("cd")])]);

        var items = Assert.Single(PageLayout.Paginate(document)).Items;
        var line = Assert.Single(items.OfType<TextPrimitive>());
        var images = items.OfType<ImagePrimitive>().ToList();

        // Las dos imágenes van una tras otra en la misma línea, apoyadas en su base y entre el texto.
        Assert.Equal(2, images.Count);
        Assert.Equal(images[0].Box.Top, images[1].Box.Top, 3);
        Assert.Equal(images[0].Box.Right, images[1].Box.Left, 3);
        Assert.True(line.Line.Height >= 48);
        Assert.Equal(line.XOf(2), images[0].Box.Left, 3);
        Assert.True(line.XOf(3) >= images[1].Box.Right - 0.01);

        // Las imágenes no ocupan desplazamientos: el texto del párrafo es "abcd".
        Assert.Equal(4, line.Last);
        Assert.Equal(3, line.OffsetAt(line.XOf(3)));
    }

    [Fact]
    public void Equations_are_laid_out_by_ratex_inline_and_as_centered_display_lines()
    {
        var document = new Document([
            new Paragraph(null, [new TextRun("Sea "), new Equation("\\frac{a}{b}"), new TextRun(" un cociente.")]),
            new Paragraph(null, [new Equation("x = \\frac{-b \\pm \\sqrt{b^2-4ac}}{2a}", Display: true)]),
        ]);

        var page = Assert.Single(PageLayout.Paginate(document));
        var equations = page.Items.OfType<EquationPrimitive>().ToList();

        Assert.Equal(2, equations.Count);
        Assert.All(equations, e => Assert.Null(e.Formula.Error));

        // En línea: entre el texto, con el denominador por debajo de la línea base.
        var inline = equations[0];
        var line = page.Items.OfType<TextPrimitive>().First();
        Assert.Equal(line.XOf(4), inline.Box.Left, 3);
        Assert.True(inline.Box.Bottom > line.Origin.Y + line.Line.Baseline);

        // De bloque: ocupa el ancho de la columna y la fórmula va centrada en él.
        var display = equations[1];
        Assert.True(display.Box.Width > 600);
        Assert.True(display.Indent > display.Box.Width / 4);
    }

    [Fact]
    public void Display_equations_inside_a_justified_paragraph_take_their_own_line()
    {
        var document = new Document([
            new Paragraph(null, [new TextRun("Sea x. Entonces"), new Equation("a = b", Display: true), new TextRun("de donde sale."), new Equation("c = d", Display: true)])
            {
                Alignment = ParagraphAlignment.Justify,
                Format = new ParagraphFormat { FirstLineIndent = 20 },
            },
        ]);

        var lines = Assert.Single(PageLayout.Paginate(document)).Items.OfType<TextPrimitive>().ToList();

        Assert.Equal(4, lines.Count); // Texto, ecuación, texto y ecuación: sin línea vacía al final.
        Assert.True(lines[0].Bounds.Width < lines[0].BoxWidth / 2); // La línea de antes no se estira.
        Assert.Equal((0, 15), (lines[0].First, lines[0].Last));
        Assert.Equal((15, 29), (lines[2].First, lines[2].Last)); // Los cortes no cuentan como texto del documento.
        Assert.Equal(20, lines[2].OffsetAt(lines[2].XOf(20)));
    }

    [Fact]
    public void Formulas_ratex_rejects_are_shown_as_their_latex()
    {
        var page = Assert.Single(PageLayout.Paginate(new Document([new Paragraph(null, [new Equation("\\frac{a")])])));
        var equation = Assert.Single(page.Items.OfType<EquationPrimitive>());
        Assert.NotNull(equation.Formula.Error);
        Assert.True(equation.Box.Width > 0);
    }

    [Fact]
    public void Images_wrap_to_the_next_line_when_they_do_not_fit()
    {
        var wide = new Image("missing", Length.FromInches(4), Length.FromInches(0.5));
        var document = new Document([new Paragraph(null, [wide, wide])]);

        var images = Assert.Single(PageLayout.Paginate(document)).Items.OfType<ImagePrimitive>().ToList();

        Assert.Equal(images[0].Box.Left, images[1].Box.Left, 3);
        Assert.True(images[1].Box.Top >= images[0].Box.Bottom);
    }

    [Fact]
    public void A_page_break_starts_a_new_page()
    {
        var document = new Document([
            new Paragraph(null, [new TextRun("Antes\fDespués")]),
            new Paragraph(null, [new TextRun("Siguiente")]),
        ]);

        var pages = PageLayout.Paginate(document);

        Assert.Equal(2, pages.Length);
        var second = pages[1].Items.OfType<TextPrimitive>().ToList();
        Assert.Equal(pages[1].Content.Top, second[0].Bounds.Top, 0.5);
        Assert.Equal(6, second[0].First);
    }

    [Fact]
    public void Smaller_pages_need_more_pages()
    {
        var document = Load(CorpusGenerator.LongDocument(6));
        var a5 = document.Page! with { Width = Length.FromMillimeters(148), Height = Length.FromMillimeters(210) };

        var letter = PageLayout.Paginate(document);
        var small = PageLayout.Paginate(document with { Page = a5 });

        Assert.True(letter.Length > 3, $"{letter.Length} páginas");
        Assert.True(small.Length > letter.Length, $"{small.Length} en A5 frente a {letter.Length} en carta");
        Assert.All(small.SelectMany(p => p.Items), i => Assert.True(i.Bounds.Bottom <= small[0].Content.Bottom + 0.01));
    }

    [Fact]
    public void Landscape_pages_swap_their_size_and_use_their_own_margins()
    {
        var document = Load(CorpusGenerator.LongDocument(2));
        var margin = Length.FromInches(0.5);
        var landscape = document.Page! with
        {
            Width = Length.FromInches(11),
            Height = Length.FromInches(8.5),
            Orientation = PageOrientation.Landscape,
            Margins = document.Page.Margins with { Top = margin, Bottom = margin, Left = margin },
        };

        var pages = PageLayout.Paginate(document with { Page = landscape });

        Assert.Equal(new Size(1056, 816), pages[0].Size);
        Assert.Equal(new Rect(48, 48, 1056 - 48 - 96, 816 - 96), pages[0].Content);
        Assert.All(pages.SelectMany(p => p.Items.OfType<TextPrimitive>()), i =>
            Assert.True(i.Bounds.Left >= 48 && i.Bounds.Bottom <= 816 - 48 + 0.01, i.Bounds.ToString()));
    }

    [Fact]
    public void Tables_draw_their_borders_and_images_keep_their_size_and_position()
    {
        var page = PageLayout.Paginate(Load(CorpusGenerator.Features()))[0];
        var images = page.Items.OfType<ImagePrimitive>().ToList();

        // Imagen en línea de 1 × 1 in, decodificada.
        Assert.Contains(images, i => i.Box.Size == new Size(96, 96) && i.Box.X == 96 && i.Bitmap is not null);
        // Flotante de 2 × 1 in a 1 905 000 EMU (200 DIP) de la columna.
        Assert.Contains(images, i => i.Box.Size == new Size(192, 96) && i.Box.X == 96 + 200);

        var borders = page.Items.OfType<LinePrimitive>().ToList();
        Assert.Contains(borders, b => b.Border is { Style: BorderStyle.DoubleLine, Color: "C00000" });
        // Rejilla de 2 400 twips (160 DIP) por columna en la tabla combinada; en modo de compatibilidad, su texto se alinea con el margen y el borde queda fuera.
        Assert.Contains(borders, b => Math.Abs(b.From.X - (96 - 7.68 + 160)) < 0.01 && b.To.X == b.From.X);
    }

    [Fact]
    public void Styles_set_the_font_size_of_headings()
    {
        var document = Load(CorpusGenerator.Features());
        var lines = PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>().ToList();

        // Título de 28 pt y texto normal de 10 pt (sin docDefaults): la primera línea es mucho más alta.
        Assert.True(lines[0].Line.Height > 2 * lines[2].Line.Height, $"{lines[0].Line.Height} frente a {lines[2].Line.Height}");
    }

    [Fact]
    public void An_empty_document_still_has_one_blank_page()
    {
        var pages = PageLayout.Paginate(new Document(ImmutableArray<Block>.Empty));

        Assert.Single(pages);
        Assert.Equal(new Size(816, 1056), pages[0].Size);
    }

    [Fact]
    public void Primitives_carry_the_path_of_their_paragraph_or_cell()
    {
        var document = Load(CorpusGenerator.Features());
        var items = PageLayout.Paginate(document)[0].Items;

        Assert.Contains(items.OfType<TextPrimitive>(), t => t.Path.SequenceEqual([0]));
        Assert.Contains(items.OfType<TextPrimitive>(), t => t.Path.SequenceEqual([8, 1, 1, 0]));
        Assert.Contains(items.OfType<TextPrimitive>(), t => t.Path.SequenceEqual([10, 1, 2, 0, 0, 1, 0]));
        var floating = items.OfType<ImagePrimitive>().Single(i => i.Source.Floating is not null);
        Assert.Equal(11, floating.Path.Single());
        Assert.Equal(new Point(96, floating.Frame.Y), floating.Frame);
    }

    [Fact]
    public void Centered_paragraphs_are_centered_in_the_content_box()
    {
        var document = new Document([new Paragraph(null, [new TextRun("Centrado")]) { Alignment = ParagraphAlignment.Center }]);
        var page = PageLayout.Paginate(document)[0];
        var line = page.Items.OfType<TextPrimitive>().Single().Bounds;

        Assert.Equal(page.Content.Center.X, line.Center.X, 1);
    }

    [Fact]
    public void Offsets_and_coordinates_round_trip_on_a_line()
    {
        var document = new Document([new Paragraph(null, [new TextRun("Hola "), new TextRun("mundo", new RunFormat(Bold: true))])]);
        var line = PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>().Single();

        Assert.Equal(0, line.First);
        Assert.Equal(10, line.Last);
        for (var offset = 0; offset <= 10; offset++)
        {
            Assert.Equal(offset, line.OffsetAt(line.XOf(offset)));
        }

        Assert.True(line.XOf(7) > line.XOf(5));
        Assert.Equal(line.XOf(5), line.BoundsOf(5, 10).Single().X, 3);
    }

    [Fact]
    public void Editing_one_paragraph_reuses_the_layout_of_the_others()
    {
        var cache = new LayoutCache();
        var document = Load(CorpusGenerator.LongDocument(3));
        var before = PageLayout.Paginate(document, cache);

        var edited = document.InsertText(new TextPosition(BlockPath.Top(5), 0), "Nuevo ").Document;
        var after = PageLayout.Paginate(edited, cache);

        var linesBefore = before.SelectMany(p => p.Items.OfType<TextPrimitive>()).ToList();
        var linesAfter = after.SelectMany(p => p.Items.OfType<TextPrimitive>()).ToList();
        Assert.Same(linesBefore.First(l => l.Path[0] == 9).Line, linesAfter.First(l => l.Path[0] == 9).Line);
        Assert.NotSame(linesBefore.First(l => l.Path[0] == 5).Line, linesAfter.First(l => l.Path[0] == 5).Line);
    }

    [Fact]
    public void Empty_paragraphs_have_a_line_for_the_caret()
    {
        var page = PageLayout.Paginate(new Document([new Paragraph(null, [])]))[0];
        var line = page.Items.OfType<TextPrimitive>().Single();

        Assert.True(line.Line.Height > 5);
        Assert.Equal(0, line.OffsetAt(500));
    }
}
