using System.Collections.Immutable;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Exportar a LaTeX: cualquier documento del modelo sale como un <c>.tex</c> legible y compilable.</summary>
public sealed class LatexExportTests
{
    private static Document Blank(params Block[] blocks) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [.. blocks] };

    private static Paragraph Text(string text, RunFormat format = default, string? style = null) =>
        new(style, [new TextRun(text, format)]);

    private static string Body(LatexExport export)
    {
        var start = export.Tex.IndexOf("\\begin{document}", StringComparison.Ordinal);
        return export.Tex[(start + "\\begin{document}".Length)..export.Tex.IndexOf("\\end{document}", StringComparison.Ordinal)].Trim();
    }

    [Fact]
    public void Special_characters_are_escaped_and_direct_formatting_kept()
    {
        var export = LatexFile.Export(Blank(new Paragraph(null,
        [
            new TextRun("50% de $3 & {x} #1 a_b ~ ^ \\ [n] -- "),
            new TextRun("negrita", new RunFormat(Bold: true)),
            new TextRun(" y ", default),
            new TextRun("azul", new RunFormat(Italic: true, Color: "1F4E79")),
        ])));

        Assert.Equal(
            "50\\% de \\$3 \\& \\{x\\} \\#1 a\\_b \\textasciitilde{} \\textasciicircum{} \\textbackslash{} {[}n{]} -{}- \\textbf{negrita} y \\textit{\\textcolor[HTML]{1F4E79}{azul}}",
            Body(export));
        Assert.Contains("\\usepackage{xcolor}", export.Tex, StringComparison.Ordinal);
        Assert.Empty(export.Warnings);
    }

    [Fact]
    public void Preamble_follows_the_page_language_and_paragraph_spacing_of_the_document()
    {
        var tex = LatexFile.Export(Blank(Text("Hola"))).Tex;

        Assert.Contains("\\documentclass[11pt]{article}", tex, StringComparison.Ordinal);
        Assert.Contains("\\IfFileExists{spanish.ldf}{\\usepackage[spanish,es-noshorthands,es-lcroman,es-nolayout]{babel}}{}", tex, StringComparison.Ordinal);
        Assert.Contains("paperwidth=215.9mm,paperheight=279.4mm", tex, StringComparison.Ordinal);
        Assert.Contains("\\setlength{\\parindent}{0bp}", tex, StringComparison.Ordinal);
        Assert.Contains("\\pagestyle{empty}", tex, StringComparison.Ordinal); // Word no numera las páginas si no hay pie.
        Assert.DoesNotContain("graphicx", tex, StringComparison.Ordinal); // Solo los paquetes que se usan.
    }

    [Fact]
    public void Headings_become_sections_and_the_title_keeps_its_look()
    {
        var export = LatexFile.Export(Blank(
            Text("Informe", style: "Title"),
            Text("Introducción", new RunFormat(Bold: true), "Heading1"),
            Text("Detalle", style: "Heading2"),
            Text("Texto.")));

        Assert.Equal(
            "{\\fontsize{28bp}{32.09bp}\\selectfont\\fuenteCalibriLight Informe\\par}\n\n\\vspace{2.68bp}\n\\section{\\textbf{Introducción}}\n\n\\vspace{1.37bp}\n\\subsection{Detalle}\n\nTexto.",
            Body(export));
    }

    [Fact]
    public void Lists_nest_and_numbering_resumes_like_in_Word()
    {
        var document = Blank(
            new Paragraph(null, [new TextRun("uno")]) { List = new ListItem(1, 0) },
            new Paragraph(null, [new TextRun("sub")]) { List = new ListItem(2, 1) },
            new Paragraph(null, [new TextRun("dos")]) { List = new ListItem(1, 0) },
            Text("Pausa."),
            new Paragraph(null, [new TextRun("tres")]) { List = new ListItem(1, 0) });
        document = document with
        {
            Styles = document.Styles with
            {
                Lists = ImmutableDictionary<int, ListDefinition>.Empty
                    .Add(1, ListDefinition.Default(numbered: true, sequence: 1))
                    .Add(2, ListDefinition.Default(numbered: false, sequence: 2)),
            },
        };

        var body = Body(LatexFile.Export(document));

        Assert.Equal(
            "\\begin{enumerate}\n\\item{} uno\n\\begin{itemize}[label={\\textopenbullet}]\n\\item{} sub\n\\end{itemize}\n\\item{} dos\n\\end{enumerate}\n\n"
            + "Pausa.\n\n\\begin{enumerate}[start=3]\n\\item{} tres\n\\end{enumerate}",
            body);
    }

    [Fact]
    public void Tables_keep_merged_cells_and_their_borders()
    {
        var single = new Border(BorderStyle.Solid);
        Paragraph[] P(string text) => [Text(text)];
        var table = new Table(null, [Length.FromPoints(100), Length.FromPoints(100)],
            new BorderSet(single, single, single, single, single, single),
            [
                new TableRow([new TableCell([.. P("título")], GridSpan: 2)]),
                new TableRow([new TableCell([.. P("a")], Merge: VerticalMerge.Restart), new TableCell([.. P("b")])]),
                new TableRow([new TableCell([.. P(string.Empty)], Merge: VerticalMerge.Continue), new TableCell([.. P("c")])]),
            ]);

        var body = Body(LatexFile.Export(Blank(table)));

        Assert.Equal(
            "\\begin{longtable}[l]{|>{\\raggedright\\arraybackslash}p{88.7bp}|>{\\raggedright\\arraybackslash}p{88.7bp}|}\n\\hline\n\\multicolumn{2}{|>{\\raggedright\\arraybackslash}p{188.7bp}|}{título} \\\\\n\\hline\na & b \\\\\n\\cline{2-2}\n & c \\\\\n\\hline\n\\end{longtable}",
            body[body.IndexOf("\\begin", StringComparison.Ordinal)..]);

        // El aire de las celdas y el alto de las filas van delante, una sola vez.
        Assert.StartsWith("\\setlength{\\tabcolsep}{5.4bp}\\setlength{\\extrarowheight}", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Equations_are_written_as_the_LaTeX_the_model_already_keeps()
    {
        var export = LatexFile.Export(Blank(
            new Paragraph(null, [new TextRun("Sea "), new Equation("x^2 \\in \\mathbb{R}"), new TextRun(".")]),
            new Paragraph(null, [new Equation("\\frac{a}{b}", Display: true)]),
            new Paragraph(null, [new Equation("\\ce{H2O}")])));

        Assert.Equal("Sea $x^2 \\in \\mathbb{R}$.\n\n\\vspace{-14.48bp}\n\\[\n\\frac{a}{b}\n\\]\n\n$\\ce{H2O}$", Body(export));
        Assert.Contains("\\usepackage{amsmath}", export.Tex, StringComparison.Ordinal);
        Assert.Contains("\\usepackage{amssymb}", export.Tex, StringComparison.Ordinal);
        Assert.Contains("\\usepackage[version=4]{mhchem}", export.Tex, StringComparison.Ordinal);
    }

    [Fact]
    public void Images_are_saved_next_to_the_tex_and_unsupported_formats_are_reported()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var document = Blank(new Paragraph(null,
        [
            new Image("img1", Length.FromPoints(100), Length.FromPoints(50)),
            new Image("img1", Length.FromPoints(1000), Length.FromPoints(500)),
            new Image("img2", Length.FromPoints(10), Length.FromPoints(10)),
        ]));
        document = document with
        {
            Resources = new ResourceSet(ImmutableDictionary<string, Resource>.Empty
                .Add("img1", new Resource("image/png", png))
                .Add("img2", new Resource("image/x-emf", png))),
        };

        var export = LatexFile.Export(document, "fig");

        Assert.Equal(
            "\\includegraphics[width=100bp,height=50bp]{fig/imagen1.png}\\includegraphics[width=\\linewidth]{fig/imagen1.png}\\fbox{fig/imagen2.emf}",
            Body(export));
        Assert.Equal(["fig/imagen1.png", "fig/imagen2.emf"], export.Figures.Select(f => f.Path));
        Assert.Single(export.Warnings);
    }

    [Fact]
    public void Line_page_breaks_and_tabs_are_kept_without_breaking_LaTeX()
    {
        var body = Body(LatexFile.Export(Blank(Text("a\n\nb\tc\fd"))));

        Assert.Equal("a\\newline{}\\mbox{}\\newline{}b\\quad{}c\n\\newpage\nd", body);
    }

    [Fact]
    public void Content_without_equivalent_is_written_as_text_and_reported()
    {
        var export = LatexFile.Export(Blank(new PreservedBlock("sdt", "Índice 1")));

        Assert.Equal("% TeXSync: bloque sin equivalente en LaTeX (sdt)\nÍndice 1", Body(export));
        Assert.Equal(["bloque sin equivalente en LaTeX (sdt): se escribe su texto"], export.Warnings);
    }

    [Fact]
    public void Headers_and_footers_become_fancyhdr_with_page_fields()
    {
        var footer = new HeaderFooter([new Paragraph(null, [new TextRun("Página "), new TextRun("1") { Field = "PAGE" }]) { Alignment = ParagraphAlignment.Center }]);
        var document = Blank(Text("Hola")) with { Headers = new HeaderSet(Footer: footer) };

        var tex = LatexFile.Export(document).Tex;

        Assert.Contains("\\pagestyle{fancy}", tex, StringComparison.Ordinal);
        Assert.Contains("\\fancyfoot[C]{Página \\thepage{}}", tex, StringComparison.Ordinal);
    }
}
