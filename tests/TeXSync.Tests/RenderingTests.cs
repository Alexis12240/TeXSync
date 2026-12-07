using System.Collections.Immutable;
using Avalonia;
using Avalonia.Headless;
using TeXSync.Fidelity;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Maquetación de páginas: tamaño real, márgenes, paginación, tablas e imágenes.</summary>
public sealed class RenderingTests
{
    private static readonly Lazy<bool> Platform = new(() =>
    {
        // Skia real sin ventanas: mide texto y decodifica imágenes igual que la aplicación.
        AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        return true;
    });

    public RenderingTests() => _ = Platform.Value;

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
        // Rejilla de 2 400 twips (160 DIP) por columna en la tabla combinada.
        Assert.Contains(borders, b => b.From.X == 96 + 160 && b.To.X == 96 + 160);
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
}
