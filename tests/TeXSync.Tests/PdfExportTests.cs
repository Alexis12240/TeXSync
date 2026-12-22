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

    [Fact]
    public async Task Several_pages_go_on_one_sheet_and_manual_duplex_alternates_fronts_and_backs()
    {
        var pages = PrintPages.Of(Sample(120));
        Assert.True(pages.Count >= 5);

        // Cuatro por hoja: cada hoja lleva cuatro páginas reducidas, en orden, y el PDF tiene una página por hoja.
        var sheets = pages.Arrange(null, 4);
        Assert.Equal((pages.Count + 3) / 4, sheets.Count);
        Assert.Equal([1, 2, 3, 4], sheets[0].Numbers);
        using var output = new MemoryStream();
        Assert.Equal(sheets.Count, await PdfExport.WriteAsync(sheets, output, "Prueba"));
        Assert.Equal(sheets.Count, PageObject().Count(Encoding.Latin1.GetString(output.ToArray())));

        // Las páginas elegidas se respetan.
        Assert.Equal([[2], [4]], pages.Arrange([1, 3], 1).Select(s => s.Numbers.ToArray()));

        // A doble cara a mano: delante 1, 3, 5 y detrás 2, 4 (la última hoja no necesita dorso); con dos copias, la
        // primera lleva un dorso en blanco para que la segunda no caiga detrás de su última hoja.
        var five = pages.Arrange([0, 1, 2, 3, 4], 1);
        var (fronts, backs) = PrintSheet.ManualDuplex(five, 1);
        Assert.Equal([1, 3, 5], fronts.Select(s => s.Numbers[0]));
        Assert.Equal([2, 4], backs.Select(s => s.Numbers[0]));
        (fronts, backs) = PrintSheet.ManualDuplex(five, 2);
        Assert.Equal(6, fronts.Count);
        Assert.Equal(5, backs.Count);
        Assert.Empty(backs[2].Numbers);
        Assert.Equal(2, backs[3].Numbers[0]);
    }
}
