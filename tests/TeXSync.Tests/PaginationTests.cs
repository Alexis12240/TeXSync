using System.Collections.Immutable;
using System.Diagnostics;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>
/// Paginación por secciones, contra <c>tests/paginacion/tesis.docx</c> (hecho en Word con <c>crear-tesis.ps1</c>; lo
/// que Word muestra en cada página está en <c>tesis.word.txt</c>). Hay una prueba por brecha con Word y LaTeX: las que
/// llevan <c>Skip</c> dicen en qué etapa se cierran.
/// </summary>
public sealed class PaginationTests
{
    /// <summary>El pie de cada página en Word.</summary>
    private static readonly string[] WordFooters = ["", "i", "1", "2", "3", "4", "5", "Página 6 · hoja de 2", "Página 7 · hoja de 2"];

    private static readonly string[] WordHeaders =
        ["", "Índice general", "Paginación por secciones", "Paginación por secciones", "Paginación por secciones", "Paginación por secciones", "Resultados en horizontal", "Anexo a dos columnas", "Anexo a dos columnas"];

    public PaginationTests() => Headless.Start();

    private static string Sample(string name)
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "TeXSync.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return Path.Combine(folder, "tests", "paginacion", name);
    }

    private static Document Thesis() => DocxFile.Load(Sample("tesis.docx"));

    private static string Tex(Document document) => LatexFile.Export(document).Tex;

    private static string Text(PageStory story) =>
        string.Concat(story.Items.OfType<TextPrimitive>().SelectMany(l => l.Line.TextRuns).Select(r => r.Text.ToString()))
            .Replace("\u00B6", string.Empty, StringComparison.Ordinal).Trim('\r', '\n', ' ', '\u200B');

    [Fact]
    public void Thesis_has_the_sections_and_the_pages_of_Word()
    {
        var pages = PageLayout.Paginate(Thesis());
        Assert.Equal(WordFooters.Length, pages.Length);
        Assert.Equal([1, 2, 3, 3, 3, 3, 4, 5, 5], pages.Select(p => 1 + pages.Select(q => q.Section).Distinct().ToList().IndexOf(p.Section)));
        Assert.True(pages[6].Size.Width > pages[6].Size.Height);
    }

    // ---- Etapas 1 y 2: numeración por sección en el modelo, en Word y en la página.

    /// <summary>Sin errores de esquema para el Word de ahora (el validador de 2007 no admite los atributos de <c>w:tblLook</c> que Word escribe).</summary>
    private static void AssertValid(byte[] package)
    {
        using var word = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(new MemoryStream(package), false);
        Assert.Empty(new DocumentFormat.OpenXml.Validation.OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365)
            .Validate(word, TestContext.Current.CancellationToken).Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}"));
    }

    /// <summary>Los párrafos que cierran las secciones de la tesis; la última es <c>null</c>.</summary>
    private static int?[] Sections(Document document) => [.. document.SectionHeaders().Select(s => s.Section)];

    [Fact]
    public void Page_numbering_is_read_and_written_per_section()
    {
        var document = Thesis();
        var sections = Sections(document);
        Assert.Equal(
            [PageNumbering.Default, new(NumberFormat.LowerRoman, 1), new(NumberFormat.Arabic, 1), PageNumbering.Default, PageNumbering.Default],
            sections.Select(s => document.PageOf(s).Numbering));

        var chapters = new PageNumbering(NumberFormat.UpperLetter, 4, 1, ChapterSeparator.EnDash);
        var edited = document.SetPageNumbering(sections[1], new PageNumbering(NumberFormat.Dashed)).SetPageNumbering(sections[2], PageNumbering.Default).SetPageNumbering(null, chapters);
        var saved = Save(edited);
        AssertValid(saved);
        var xml = DocumentXml(saved);
        Assert.Contains("<w:pgNumType w:fmt=\"numberInDash\"", xml, StringComparison.Ordinal);
        Assert.Equal(2, xml.Split("<w:pgNumType").Length - 1);
        var reloaded = Load(saved);
        Assert.Equal([PageNumbering.Default, new(NumberFormat.Dashed), PageNumbering.Default, PageNumbering.Default, chapters], sections.Select(s => reloaded.PageOf(s).Numbering));
        Assert.Equal("2\u2013D", chapters.Text(4, "2"));
    }

    [Fact]
    public void Unlinking_a_section_gives_it_a_copy_with_its_table_and_logo()
    {
        // La tercera sección se vincula a la del índice (tabla con el logo) y se desvincula: su copia se edita aparte.
        var document = Thesis();
        var sections = Sections(document);
        Assert.All(sections, s => Assert.False(document.IsLinkedToPrevious(s, HeaderSlot.Header)));
        var linked = document.SetLinkedToPrevious(sections[2], HeaderSlot.Header, true);
        Assert.True(linked.IsLinkedToPrevious(sections[2], HeaderSlot.Header));
        Assert.Contains("Índice general", Text(PageLayout.Paginate(linked)[2].Header), StringComparison.Ordinal);
        var reloaded = Load(Save(linked));
        Assert.Null(reloaded.HeadersOf(sections[2]).Header);

        foreach (var from in (Document[])[linked, reloaded])
        {
            var apart = from.SetLinkedToPrevious(sections[2], HeaderSlot.Header, false);
            var own = apart.HeadersOf(sections[2]).Header!;
            var table = Assert.IsType<Table>(own.Blocks[0]);
            var cell = table.Rows[0].Cells[1];
            var changed = table.ReplaceRow(0, table.Rows[0].ReplaceCell(1, cell with { Blocks = [((Paragraph)cell.Blocks[0]) with { Inlines = [new TextRun("Cuerpo")] }] }));
            apart = apart.WithStory(own, apart.StoryDocument(own).ReplaceBlock(0, changed)).Document;

            var saved = Save(apart);
            AssertValid(saved);
            var pages = PageLayout.Paginate(Load(saved));
            Assert.Contains("Índice general", Text(pages[1].Header), StringComparison.Ordinal);
            Assert.Contains("Cuerpo", Text(pages[2].Header), StringComparison.Ordinal);
            Assert.Equal(2, Load(saved).SectionHeaders().Count(s => s.Headers.Header is { } h && h.Blocks.OfType<Table>().Any(t => t.Rows[0].Cells[0].Blocks.OfType<Paragraph>().Any(p => p.Inlines.Any(i => i is Image)))));
        }
    }

    [Fact]
    public void Removing_a_header_does_not_bring_back_the_previous_one()
    {
        var document = Thesis();
        var sections = Sections(document);
        var removed = document.RemoveStory(sections[2], HeaderSlot.Header);
        var saved = Save(removed);
        AssertValid(saved);
        Assert.All((Document[])[removed, Load(saved)], d => Assert.Equal(
            ["", "Índice general", "", "", "", "", "Resultados en horizontal", "Anexo a dos columnas", "Anexo a dos columnas"],
            PageLayout.Paginate(d).Select(p => Text(p.Header).Trim('\n', '\r'))));

        // El de la primera sección desaparece del todo.
        var first = document.RemoveStory(sections[0], HeaderSlot.Footer);
        Assert.Null(Load(Save(first)).HeadersOf(sections[0]).Footer);
    }

    [Fact(Skip = "Etapa 2: PAGE con el formato y el comienzo de cada sección, y SECTIONPAGES de la sección.")]
    public void Footers_show_the_numbers_of_Word() =>
        Assert.Equal(WordFooters, PageLayout.Paginate(Thesis()).Select(p => Text(p.Footer)));

    // ---- Etapa 4: LaTeX de salida.

    [Fact(Skip = "Etapa 4: encabezados y pies por sección.")]
    public void Latex_keeps_the_header_of_every_section()
    {
        var tex = Tex(Thesis());
        Assert.All(WordHeaders.Where(h => h.Length > 0), h => Assert.Contains(h, tex, StringComparison.Ordinal));
        Assert.Contains("\\pagenumbering{roman}", tex, StringComparison.Ordinal);
    }

    [Fact(Skip = "Etapa 4: primera página diferente y pares e impares.")]
    public void Latex_keeps_the_first_page_and_the_even_and_odd_headers()
    {
        static HeaderFooter Story(string text) => new([new Paragraph(null, [new TextRun(text)])]);
        var document = DocxFile.New(PageSetup.Default, "es-MX") with
        {
            Blocks = [new Paragraph(null, [new TextRun("Texto.")])],
            EvenAndOddHeaders = true,
            Headers = new HeaderSet(Story("Impar"), Story("Primera"), Story("Par"), TitlePage: true),
        };
        var tex = Tex(document);
        Assert.Contains("\\thispagestyle", tex, StringComparison.Ordinal);
        Assert.All((string[])["Impar", "Primera", "Par"], t => Assert.Contains(t, tex, StringComparison.Ordinal));
        Assert.Contains("[LO]{Impar}", tex, StringComparison.Ordinal);
        Assert.Contains("[LE]{Par}", tex, StringComparison.Ordinal);
    }

    [Fact(Skip = "Etapa 4: tamaño, orientación y márgenes por sección.")]
    public void Latex_keeps_the_geometry_of_every_section() => Assert.Contains("\\newgeometry", Tex(Thesis()), StringComparison.Ordinal);

    [Fact(Skip = "Etapa 4: columnas.")]
    public void Latex_keeps_the_columns() => Assert.Contains("\\begin{multicols*}{2}", Tex(Thesis()), StringComparison.Ordinal);

    [Fact(Skip = "Etapa 4: el PDF de LaTeX lleva los números y los encabezados de Word.")]
    public void Exported_thesis_compiles_with_the_numbers_of_Word() => AssertLikeWord(Compile(Thesis()));

    // ---- Etapa 5: LaTeX de entrada.

    [Fact(Skip = "Etapa 5: secciones, numeración, encabezados y columnas al abrir un .tex.")]
    public void Handwritten_thesis_opens_with_its_sections()
    {
        var pages = PageLayout.Paginate(LatexFile.Load(Sample("tesis.tex")));
        Assert.Equal(["", "i", "1", "2", "3", "4", "5", "Página 6", "Página 7"], pages.Select(p => Text(p.Footer)));
        Assert.Equal(WordHeaders, pages.Select(p => Text(p.Header)));
    }

    // ---- Etapa 6: espaciado y fuentes.

    [Fact(Skip = "Etapa 6: interlineado.")]
    public void Latex_keeps_the_line_spacing() => Assert.Matches(@"\\(setstretch|linespread|begin\{spacing\})", Tex(Thesis()));

    [Fact(Skip = "Etapa 6: fuente del documento.")]
    public void Latex_keeps_the_font() => Assert.Contains("{Times New Roman}", Tex(Thesis()), StringComparison.Ordinal);

    // ---- Etapa 7: objetos.

    [Fact(Skip = "Etapa 7: imágenes detrás del texto.")]
    public void Latex_puts_the_picture_behind_the_text()
    {
        var export = LatexFile.Export(Thesis());
        Assert.DoesNotContain(export.Warnings, w => w.Contains("imagen suelta", StringComparison.Ordinal));
        Assert.Contains("overlay", export.Tex, StringComparison.Ordinal);
    }

    [Fact(Skip = "Etapa 7: grupos con líneas y flechas.")]
    public void Latex_draws_the_arrow_of_the_group() => Assert.Matches(@"\\draw\[[^\]]*->", Tex(Thesis()));

    [Fact(Skip = "Etapa 7: gráficos como imagen.")]
    public void Latex_shows_the_charts()
    {
        var shape = new Shape(Length.FromInches(4), Length.FromInches(2), []) { Chart = Chart.Sample(ChartKind.Column) };
        var export = LatexFile.Export(DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [new Paragraph(null, [new PreservedInline("gráfico", "") { Shape = shape }])] });
        Assert.Contains("\\includegraphics", export.Tex, StringComparison.Ordinal);
        Assert.Single(export.Figures);
    }

    /// <summary>Compila con LuaLaTeX en una carpeta temporal; se salta la prueba si no está instalado.</summary>
    private static List<(double Width, double Height, string Text)> Compile(Document document)
    {
        var folder = Directory.CreateTempSubdirectory("texsync-pag").FullName;
        try
        {
            LatexFile.Save(document, Path.Combine(folder, "a.tex"));
            for (var pass = 0; pass < 3; pass++)
            {
                Process process;
                try
                {
                    process = Process.Start(new ProcessStartInfo("lualatex", ["-interaction=nonstopmode", "-halt-on-error", "a.tex"]) { WorkingDirectory = folder, RedirectStandardOutput = true, UseShellExecute = false })!;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    Assert.Skip("LuaLaTeX no está instalado.");
                    throw;
                }

                using (process)
                {
                    var output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    Assert.True(process.ExitCode == 0, output);
                }
            }

            return PdfText.Pages(File.ReadAllBytes(Path.Combine(folder, "a.pdf")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void AssertLikeWord(List<(double Width, double Height, string Text)> pages)
    {
        static string Squeeze(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        Assert.Equal(WordFooters.Length, pages.Count);
        for (var i = 0; i < pages.Count; i++)
        {
            Assert.EndsWith(Squeeze(WordFooters[i]), Squeeze(pages[i].Text), StringComparison.Ordinal);
            Assert.Contains(Squeeze(WordHeaders[i]), Squeeze(pages[i].Text), StringComparison.Ordinal);
            Assert.Equal(i == 6, pages[i].Width > pages[i].Height);
        }
    }
}
