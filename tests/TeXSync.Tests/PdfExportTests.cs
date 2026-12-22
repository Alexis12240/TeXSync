using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Exportar a PDF: las mismas páginas que se ven, con el texto como texto y las fuentes incrustadas.</summary>
public sealed partial class PdfExportTests
{
    public PdfExportTests() => Headless.Start();

    private static Document Sample(int paragraphs) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with
        {
            Blocks = [.. Enumerable.Range(1, paragraphs).Select(i => (Block)new Paragraph(i == 1 ? "Heading1" : null,
                [new TextRun($"Párrafo {i}: el veloz murciélago hindú comía feliz cardillo y kiwi. "), new TextRun("H", default), new TextRun("2", new RunFormat(Script: ScriptPosition.Subscript)), new TextRun("O")]))],
        };

    private static async Task<byte[]> Export(Document document, IReadOnlyCollection<int>? pages = null)
    {
        using var output = new MemoryStream();
        await PdfExport.WriteAsync(document, output, "Prueba", pages);
        return output.ToArray();
    }

    /// <summary>Flujos de contenido del PDF, descomprimidos.</summary>
    private static List<string> Contents(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var streams = new List<string>();
        for (var at = text.IndexOf("stream\n", StringComparison.Ordinal); at >= 0; at = text.IndexOf("stream\n", at + 1, StringComparison.Ordinal))
        {
            if (at > 0 && text[at - 1] == 'd')
            {
                continue; // El final de otro flujo.
            }

            var end = text.IndexOf("endstream", at, StringComparison.Ordinal);
            try
            {
                using var inflated = new ZLibStream(new MemoryStream(pdf, at + 7, end - at - 7), CompressionMode.Decompress);
                streams.Add(new StreamReader(inflated, Encoding.Latin1).ReadToEnd());
            }
            catch (InvalidDataException)
            {
                // Un flujo que no está comprimido con Flate (imágenes, por ejemplo).
            }

            at = end;
        }

        return streams;
    }

    [GeneratedRegex(@"/Type\s*/Page\b")]
    private static partial Regex PageObject();

    [Fact]
    public async Task The_pdf_has_one_page_per_page_with_the_page_size_and_embedded_fonts()
    {
        var document = Sample(120);
        var pages = PageLayout.Paginate(document).Length;
        Assert.True(pages > 1);

        var pdf = await Export(document);
        var text = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-", text, StringComparison.Ordinal);
        Assert.Equal(pages, PageObject().Count(text));

        // Carta: 612 × 792 puntos.
        Assert.Contains("/MediaBox [0 0 612 792]", text, StringComparison.Ordinal);

        // Fuentes incrustadas y texto que se puede buscar y copiar.
        Assert.Contains("/FontFile", text, StringComparison.Ordinal);
        Assert.Contains("/ToUnicode", text, StringComparison.Ordinal);
        Assert.Contains("TeXSync", text, StringComparison.Ordinal);

        // Cada unidad de página (1/96 in) se dibuja a su tamaño: tres cuartos de punto.
        Assert.Contains(Contents(pdf), c => c.StartsWith(".75 0 0 -.75 0 792 cm", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_page_range_exports_only_those_pages_and_pdfium_can_draw_them()
    {
        var pdf = await Export(Sample(120), [1]);
        Assert.Equal(1, PageObject().Count(Encoding.Latin1.GetString(pdf)));

        // El PDF se puede volver a abrir: PDFium dibuja la página con tinta (texto) en ella.
        using var bitmap = PdfPicture.Draw(pdf);
        Assert.NotNull(bitmap);
    }

    [Fact]
    public void Page_ranges_are_read_like_in_the_print_dialog()
    {
        Assert.Equal([0, 1, 2, 4], PdfExport.ParsePages("1-3, 5", 10));
        Assert.Equal([7, 8, 9], PdfExport.ParsePages("8-", 10));
        Assert.Equal([0, 1], PdfExport.ParsePages("-2; 2", 10));
        Assert.Equal([9], PdfExport.ParsePages("10-40", 10));
        Assert.Null(PdfExport.ParsePages("0", 10));
        Assert.Null(PdfExport.ParsePages("3-1", 10));
        Assert.Null(PdfExport.ParsePages("uno", 10));
        Assert.Null(PdfExport.ParsePages("12", 10));
    }
}
