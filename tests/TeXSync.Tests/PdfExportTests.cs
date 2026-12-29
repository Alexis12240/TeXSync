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
        // En el hilo de interfaz, como la app: el subrayado de Avalonia es de un solo hilo.
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => PdfExport.WriteAsync(document, output, "Prueba", pages));
        return output.ToArray();
    }

    /// <summary>Una fórmula que se guarda en PDF y se vuelve a abrir es la misma, o su imagen: nunca otra.</summary>
    [Fact]
    public async Task Formulas_come_back_from_a_pdf()
    {
        string[] formulas =
        [
            @"x=\frac{-b\pm \sqrt{b^{2}-4ac}}{2a}", @"\sum_{i=1}^{n} (x_{i}-\bar{x})^{2}=\left(\frac{a}{b}\right)^{2}",
            @"\begin{aligned} a & =b+c \\ d & =e-f \end{aligned}", @"\begin{bmatrix} a & b \\ c & d \end{bmatrix}=\int _{0}^{\infty}e^{-x^{2}}dx", @"\sqrt{\frac{a}{b}}",
        ];
        var drawn = @"A=\begin{pmatrix} 1 & 0 & 0 \\ 0 & 1 & 0 \\ 0 & 0 & 1 \end{pmatrix}"; // Sus paréntesis son un dibujo, no letras.
        var document = Sample(1) with { Blocks = [.. formulas.Append(drawn).SelectMany(f => new Block[] { new Paragraph(null, [new TextRun("Un renglón de texto entre dos fórmulas.")]), new Paragraph(null, [new Equation(f, Display: true)]) })] };
        var read = Formats.Pdf.PdfImport.Load(await Export(document)).Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Equation>().Select(e => e.Latex).ToList();
        Assert.Equal(formulas, read);
    }

    [Fact]
    public async Task A_formula_in_a_paragraph_comes_back_from_a_pdf_with_its_spaces()
    {
        // Muchas fórmulas seguidas: alguna acaba un renglón y alguna lo empieza.
        var document = Sample(1) with
        {
            Blocks = [new Paragraph(null, [.. Enumerable.Range(0, 60).SelectMany(i => new Inline[] { new TextRun(i % 3 == 0 ? "Aquí va " : "y sigue "), new Equation(i % 2 == 0 ? "n=13" : "x_{i}"), new TextRun(" ") }), new TextRun("y nada más.")]) { Alignment = ParagraphAlignment.Justify }],
        };
        var read = Formats.Pdf.PdfImport.Load(await Export(document)).Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).ToList();
        Assert.Equal(60, read.OfType<Equation>().Count(e => e.Latex is "n=13" or "x_{i}"));
        var text = string.Concat(read.Select(i => i switch { TextRun run => run.Text, Equation => "$", _ => string.Empty }));
        Assert.DoesNotContain(text.Split(' '), w => w.Contains('$', StringComparison.Ordinal) && w != "$");
    }

    [Fact]
    public async Task Plain_text_is_printed_as_outlines_not_as_an_image()
    {
        using var file = Pdfium.PdfFile.Open(await Export(Sample(3)), out _)!;
        using var page = file.Page(1)!;
        Assert.False(page.Blends());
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

    [Fact]
    public async Task Links_can_be_clicked_in_the_pdf_and_bookmarks_are_destinations()
    {
        var link = new Wrapper(Wrapper.Link) { Target = "https://example.com/texsync" };
        var inside = new Wrapper(Wrapper.Link) { Target = "#Destino" };
        var document = Sample(60);
        document = document with
        {
            Blocks = document.Blocks
                .Insert(0, new Paragraph(null, [new TextRun("Lea "), new TextRun("la página", default) { Wrapper = link }, new TextRun(" o vaya al "), new TextRun("final", default) { Wrapper = inside }, new TextRun(".")]))
                .Add(new Paragraph(null, [new Bookmark("Destino"), new TextRun("Aquí termina."), new Bookmark("Destino", IsEnd: true)])),
        };

        var pdf = await Export(document);
        var text = Encoding.Latin1.GetString(pdf);
        Assert.Contains("(https://example.com/texsync)", text, StringComparison.Ordinal);
        Assert.Matches(@"/S\s*/URI", text);

        // El vínculo interno lleva a un destino con nombre que está en la última página.
        Assert.Contains("Destino", text, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(text, @"/Subtype\s*/Link"));
        var rects = Regex.Matches(text, @"/Rect\s*\[\s*([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)\s*\]");
        Assert.Equal(2, rects.Count);
        foreach (Match rect in rects)
        {
            // En puntos, dentro de una carta (612 x 792) y del ancho de unas palabras.
            var values = rect.Groups.Values.Skip(1).Select(g => double.Parse(g.Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            Assert.All(values, v => Assert.InRange(v, 0, 792));
            Assert.InRange(Math.Abs(values[2] - values[0]), 10, 120);
            Assert.InRange(Math.Abs(values[3] - values[1]), 5, 30);
        }
    }

    [Fact]
    public async Task Headings_become_the_bookmarks_of_the_pdf()
    {
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX");
        var filler = string.Concat(Enumerable.Repeat("Texto de relleno para ocupar la página. ", 60));
        document = document with
        {
            Blocks =
            [
                new Paragraph("Heading1", [new TextRun("Introducción")]),
                new Paragraph(null, [new TextRun(filler)]),
                new Paragraph("Heading2", [new TextRun("Antecedentes")]),
                new Paragraph(null, [new TextRun(filler)]),
                new Paragraph(null, [new TextRun("Salto"), new TextRun("\f")]),
                new Paragraph("Heading1", [new TextRun("Métodos y más")]),
            ],
        };

        var pdf = await Export(document);
        var pages = PageObject().Count(Encoding.Latin1.GetString(pdf));
        Assert.True(pages >= 2);
        Assert.NotNull(PdfPicture.Draw(pdf, pages));

        // El último título va tras el salto de página: en la última.
        var outline = Bookmarks(pdf);
        Assert.Equal([("Introducción", 0, 0), ("Antecedentes", 1, 0), ("Métodos y más", 0, pages - 1)], outline);
    }

    /// <summary>Los marcadores del PDF leídos con PDFium: título, profundidad y página (desde 0), en orden.</summary>
    private static unsafe List<(string Title, int Depth, int Page)> Bookmarks(byte[] pdf)
    {
        _ = PdfPicture.Draw(pdf); // Arranca PDFium.
        var result = new List<(string, int, int)>();
        fixed (byte* data = pdf)
        {
            var document = FPDF_LoadMemDocument64(data, (nuint)pdf.Length, 0);
            Assert.NotEqual(0, document);
            try
            {
                void Walk(nint parent, int depth)
                {
                    for (var item = FPDFBookmark_GetFirstChild(document, parent); item != 0; item = FPDFBookmark_GetNextSibling(document, item))
                    {
                        var buffer = new byte[512];
                        ulong length;
                        fixed (byte* text = buffer)
                        {
                            length = FPDFBookmark_GetTitle(item, text, (ulong)buffer.Length);
                        }

                        var title = Encoding.Unicode.GetString(buffer, 0, (int)Math.Max(0, (long)length - 2));
                        result.Add((title, depth, FPDFDest_GetDestPageIndex(document, FPDFBookmark_GetDest(document, item))));
                        Walk(item, depth + 1);
                    }
                }

                Walk(0, 0);
            }
            finally
            {
                FPDF_CloseDocument(document);
            }
        }

        return result;
    }

    [System.Runtime.InteropServices.LibraryImport("pdfium")]
    private static unsafe partial nint FPDF_LoadMemDocument64(byte* data, nuint size, nint password);

    [System.Runtime.InteropServices.LibraryImport("pdfium")]
    private static partial void FPDF_CloseDocument(nint document);

    [System.Runtime.InteropServices.LibraryImport("pdfium")]
    private static partial nint FPDFBookmark_GetFirstChild(nint document, nint bookmark);

    [System.Runtime.InteropServices.LibraryImport("pdfium")]
    private static partial nint FPDFBookmark_GetNextSibling(nint document, nint bookmark);

    [System.Runtime.InteropServices.LibraryImport("pdfium")]
    private static unsafe partial ulong FPDFBookmark_GetTitle(nint bookmark, byte* buffer, ulong length);

    [System.Runtime.InteropServices.LibraryImport("pdfium")]
    private static partial nint FPDFBookmark_GetDest(nint document, nint bookmark);

    [System.Runtime.InteropServices.LibraryImport("pdfium")]
    private static partial int FPDFDest_GetDestPageIndex(nint document, nint destination);
}
