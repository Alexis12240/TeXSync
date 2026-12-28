using System.Collections.Immutable;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Los documentos largos se maquetan en varios hilos, y sus páginas son las mismas que párrafo a párrafo.</summary>
public class LongDocumentTests
{
    public LongDocumentTests() => Headless.Start();

    [Fact]
    public void A_long_document_has_the_same_pages_as_laid_out_in_order()
    {
        Block Numbered(int i) => i % 10 == 9
            ? new Table(null, [Length.FromPoints(200)], default, [new TableRow([new TableCell([new Paragraph(null, [new TextRun("celda " + i)])])])])
            : new Paragraph(null, [new TextRun(string.Join(' ', Enumerable.Repeat("palabras del párrafo " + i, 5 + (i % 23)))), new Equation("x_{" + i + "}^2", false)]);
        var document = Document.Empty with { Blocks = [.. Enumerable.Range(0, 300).Select(Numbered)] };

        // Con lo primero ya hecho en la caché quedan pocos bloques cada vez, y se maquetan en orden.
        var inOrder = new LayoutCache();
        for (var count = 50; count < 300; count += 50)
        {
            PageLayout.Paginate(document with { Blocks = document.Blocks[..count] }, inOrder);
        }

        Assert.Equal(Lines(PageLayout.Paginate(document, inOrder)), Lines(PageLayout.Paginate(document, new LayoutCache())));

        static List<string> Lines(ImmutableArray<LaidOutPage> pages) =>
            [.. pages.SelectMany((p, n) => p.Items.OfType<TextPrimitive>().Select(t => $"{n} {string.Join('.', t.Path)} {t.First}-{t.Last} {t.Bounds}"))];
    }

    [Theory]
    [InlineData("\\usepackage{caption}", true)]
    [InlineData("\\usepackage[spanish]{babel, caption}", true)]
    [InlineData("texto \\RequirePackage {caption}", true)]
    [InlineData("% \\usepackage{caption}", false)]
    [InlineData("\\usepackage{subcaption}", false)]
    [InlineData("\\usepackage{babel}\n\\caption{caption}", false)]
    public void Packages_are_found_wherever_they_are_loaded(string preamble, bool isLoaded) => Assert.Equal(isLoaded, LatexWriter.IsLoaded(preamble, "caption"));
}
