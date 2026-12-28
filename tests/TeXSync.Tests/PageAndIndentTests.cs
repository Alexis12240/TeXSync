using Avalonia;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Papel, márgenes, encuadernación y sangrías: lo que se pone en una vista llega igual a la otra.</summary>
public sealed class PageAndIndentTests
{
    private static readonly string Long = string.Join(' ', Enumerable.Repeat("Texto de una tesis que ocupa varias líneas.", 12));

    public PageAndIndentTests() => Headless.Start();

    private static Document Read(string body, string preamble = "", string options = "") =>
        LatexFile.Load(Encoding.UTF8.GetBytes($"\\documentclass{options}{{article}}\n{preamble}\n\\begin{{document}}\n{body}\n\\end{{document}}\n"));

    private static Document Latex(Document document) => LatexFile.Load(Encoding.UTF8.GetBytes(LatexFile.Export(document).Tex));

    private static Document Word(Document document)
    {
        var bytes = Save(document);
        Assert.Equal(0, SchemaErrors(bytes));
        return Load(bytes);
    }

    private static Document New(params Paragraph[] paragraphs) => DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [.. paragraphs] };

    /// <summary>Las medidas como las guarda Word, en veinteavos de punto.</summary>
    private static long[] Twips(PageSetup page) =>
        [.. new[] { page.Width, page.Height, page.Margins.Top, page.Margins.Right, page.Margins.Bottom, page.Margins.Left, page.Margins.Gutter }.Select(l => (long)Math.Round(l.Points * 20))];

    // ---------------------------------------------------------------- Papel

    [Fact]
    public void Every_paper_keeps_its_size_and_orientation_in_word_and_latex()
    {
        foreach (var paper in PaperSize.Offered)
        {
            foreach (var orientation in Enum.GetValues<PageOrientation>())
            {
                var page = PageSetup.Default.WithPaper(Length.FromMillimeters(paper.Width), Length.FromMillimeters(paper.Height));
                page = orientation == PageOrientation.Landscape ? page with { Width = page.Height, Height = page.Width, Orientation = orientation } : page;
                page = page with { Margins = page.Margins with { Left = Length.FromMillimeters(12), Right = Length.FromMillimeters(9) } };
                foreach (var read in new[] { Word(New(new Paragraph(null, [new TextRun("a")])) with { Page = page }), Latex(New(new Paragraph(null, [new TextRun("a")])) with { Page = page }) })
                {
                    Assert.Equal(Twips(page), Twips(read.Page!));
                    Assert.Equal((orientation, paper.Name), (read.Page!.Orientation, PaperSize.Of(read.Page)?.Name));
                }
            }
        }
    }

    [Theory]
    [InlineData("[b5paper,margin=2cm]", 176, 250)]
    [InlineData("[paper=a3paper,landscape,margin=2cm]", 420, 297)]
    [InlineData("[papersize={17cm,24cm},margin=2cm]", 170, 240)]
    [InlineData("[b5j,margin=2cm]", 182, 257)]
    public void Paper_options_of_geometry_are_read(string options, double width, double height)
    {
        var page = Read("a", $"\\usepackage{options}{{geometry}}").Page!;

        Assert.Equal((width, height), (Math.Round(page.Width.Inches * 25.4, 1), Math.Round(page.Height.Inches * 25.4, 1)));
    }

    // Lo que da geometry de verdad (sus \showthe), en milímetros: izquierdo, derecho, superior, inferior y encuadernación.
    [Theory]
    [InlineData("a4paper", 31.5, 31.5, 35.64, 53.46, 0)]
    [InlineData("a4paper,left=4cm", 40, 31.5, 35.64, 53.46, 0)]
    [InlineData("a4paper,twoside,left=4cm,top=3cm", 40, 25.2, 30, 35.64, 0)]
    [InlineData("a4paper,margin={3cm,2cm},bindingoffset=1cm", 30, 30, 20, 20, 10)]
    [InlineData("a4paper,total={15cm,24cm},centering", 30, 30, 28.5, 28.5, 0)]
    [InlineData("a4paper,hdivide={3cm,*,2cm},vscale=0.8,vmarginratio=1:1", 30, 20, 29.7, 29.7, 0)]
    public void Margins_of_geometry_are_completed_like_geometry_does(string options, double left, double right, double top, double bottom, double gutter)
    {
        var m = Read("a", $"\\usepackage[{options}]{{geometry}}").Page!.Margins;

        Assert.Equal([left, right, top, bottom, gutter], new[] { m.Left, m.Right, m.Top, m.Bottom, m.Gutter }.Select(l => Math.Round(l.Inches * 25.4, 2)));
    }

    // ---------------------------------------------------------------- Encuadernación

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Binding_survives_word_and_latex(bool mirrored, bool atTop)
    {
        var page = PageSetup.Default with { Margins = PageSetup.Default.Margins with { Left = Length.FromMillimeters(30), Right = Length.FromMillimeters(20), Gutter = Length.FromMillimeters(10) } };
        var document = New(new Paragraph(null, [new TextRun("a")])) with { Page = page, Binding = new PageBinding(mirrored, atTop) };

        foreach (var read in new[] { Word(document), Latex(document), Word(Latex(document)), Latex(Word(document)) })
        {
            Assert.Equal(document.Binding, read.Binding);
            Assert.Equal(Twips(page), Twips(read.Page!));
        }

        // Y al cambiarlos en un .tex abierto, aunque ya diga otra cosa.
        foreach (var tex in new[] { Read("a", "\\usepackage[landscape,margin=1cm]{geometry}", "[twoside,a4paper]"), Read("a") })
        {
            var edited = Latex(tex with { Page = page, Binding = document.Binding });
            Assert.Equal(document.Binding, edited.Binding);
            Assert.Equal(Twips(page), Twips(edited.Page!));
        }
    }

    [Fact]
    public void Mirrored_margins_swap_on_even_pages()
    {
        var page = PageSetup.Default with { Margins = PageSetup.Default.Margins with { Left = Length.FromInches(1.5), Right = Length.FromInches(0.5), Gutter = Length.FromInches(0.25) } };
        var text = new Paragraph(null, [new TextRun(string.Concat(Enumerable.Repeat(Long, 14)))]);

        var pages = PageLayout.Paginate(New(text) with { Page = page, Binding = new PageBinding(Mirrored: true) });

        Assert.True(pages.Length > 1);
        Assert.Equal((1.75, 6.25), (pages[0].Content.Left / Units.DipPerInch, pages[0].Content.Width / Units.DipPerInch));
        Assert.Equal((0.5, 6.25), (pages[1].Content.Left / Units.DipPerInch, pages[1].Content.Width / Units.DipPerInch));
        Assert.All(pages.Take(2), p => Assert.Equal(p.Content.Left, p.Items.OfType<TextPrimitive>().Min(t => t.Origin.X), 3));
    }

    // ---------------------------------------------------------------- Sangrías

    public static TheoryData<ParagraphAlignment, double, double, double> Indents()
    {
        var data = new TheoryData<ParagraphAlignment, double, double, double>();
        foreach (var alignment in Enum.GetValues<ParagraphAlignment>())
        {
            data.Add(alignment, 36, 0, -36); // Francesa.
            data.Add(alignment, 0, 0, 35.45);
            data.Add(alignment, 28.35, 56.7, 0);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Indents))]
    public void Indents_survive_latex_and_word(ParagraphAlignment alignment, double left, double right, double first)
    {
        var format = new ParagraphFormat(LeftIndent: left, RightIndent: right, FirstLineIndent: first);
        Paragraph[] blocks = [new Paragraph(null, [new TextRun(Long)]), new Paragraph(null, [new TextRun(Long)]) { Alignment = alignment, Format = format }, new Paragraph(null, [new TextRun("Fin.")])];
        var document = New(blocks);

        foreach (var read in new[] { Word(document), Latex(document), Word(Latex(document)), Latex(Latex(document)), Latex(Read("Uno.\n\nDos.\n\nTres.") is var tex ? tex.ReplaceBlock(1, ((Paragraph)tex.Blocks[1]) with { Alignment = alignment, Format = format }) : tex) })
        {
            var style = read.Styles.Resolve((Paragraph)read.Blocks[1]);
            Assert.Equal(left, style.LeftIndent, 0.05);
            Assert.Equal(right, style.RightIndent, 0.05);
            Assert.Equal(first, style.FirstLineIndent, 0.05);
            Assert.Equal(alignment, ((Paragraph)read.Blocks[1]).Alignment ?? style.Alignment);
        }
    }

    [Theory]
    [InlineData("\\hangindent=1cm \\hangafter=1 Autora.", 28.35, 15 - 28.35, 0)]
    [InlineData("\\noindent\\hangindent 1cm Autora.", 28.35, -28.35, 0)]
    [InlineData("\\hangpara{1cm}{1}Autora.", 28.35, -28.35, 0)]
    [InlineData("\\begin{hangparas}{1cm}{1}\nAutora.\n\\end{hangparas}", 28.35, -28.35, 0)]
    [InlineData("\\begin{adjustwidth}{1cm}{2cm}\nAutora.\n\\end{adjustwidth}", 28.35, 15, 56.7)]
    [InlineData("\\begin{addmargin}[1cm]{2cm}\nAutora.\n\\end{addmargin}", 28.35, 15, 56.7)]
    [InlineData("{\\leftskip=1cm\\parindent=-1cm Autora.\\par}", 28.35, -28.35, 0)]
    public void Indents_written_by_hand_in_latex_reach_word_and_stay_as_written(string body, double left, double first, double right)
    {
        var document = Read("Antes.\n\n" + body + "\n\nDespués.");

        var style = Word(document) is var word ? word.Styles.Resolve((Paragraph)word.Blocks[1]) : null!;
        Assert.Equal("Autora.", word.Blocks[1].PlainText.Trim());
        Assert.Equal(left, style.LeftIndent, 0.1);
        Assert.Equal(first, style.FirstLineIndent, 0.1);
        Assert.Equal(right, style.RightIndent, 0.1);
        Assert.Equal((0, 15), (word.Styles.Resolve((Paragraph)word.Blocks[2]).LeftIndent, word.Styles.Resolve((Paragraph)word.Blocks[2]).FirstLineIndent));

        // Cambiar otro párrafo no toca lo escrito.
        var edited = document.ReplaceBlock(2, (Paragraph)document.Blocks[2] with { Inlines = [new TextRun("Cambiado.")] });
        Assert.Contains(body, LatexFile.Export(edited).Tex, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Alineación vertical

    /// <summary>Una portada en su sección, con la alineación dada, y el texto después.</summary>
    private static Document Cover(PageAlignment alignment) => New(
        new Paragraph(null, [new TextRun("Portada")]) { Section = new Section(PageSetup.Default with { VerticalAlignment = alignment }, HeaderSet.Empty, SectionStart.NextPage) },
        new Paragraph(null, [new TextRun("Texto")]));

    private static PageAlignment[] Alignments(Document document) =>
        [.. document.Blocks.OfType<Paragraph>().Select(p => p.Section?.Page).OfType<PageSetup>().Append(document.Page!).Select(p => p.VerticalAlignment)];

    [Theory]
    [InlineData(PageAlignment.Center)]
    [InlineData(PageAlignment.Bottom)]
    [InlineData(PageAlignment.Justify)]
    public void The_vertical_alignment_of_a_cover_goes_to_word_and_latex(PageAlignment alignment)
    {
        Assert.Equal([alignment, PageAlignment.Top], Alignments(Word(Cover(alignment))));
        Assert.Equal([alignment, PageAlignment.Top], Alignments(Latex(Cover(alignment))));
    }

    [Theory]
    [InlineData("\\begin{titlepage}\n\\centering\n\\vspace*{\\fill}\nPortada\n\\vspace*{\\fill}\n\\end{titlepage}\nTexto", PageAlignment.Center)]
    [InlineData("\\begin{titlepage}\n\\null\\vfill\n\\begin{center}\nPortada\n\\end{center}\n\\vfill\\null\n\\end{titlepage}\nTexto", PageAlignment.Center)]
    [InlineData("\\vspace*{\\stretch{1}}\nPortada\n\n\\vspace{\\stretch{1}}\n\\clearpage\nTexto", PageAlignment.Center)]
    [InlineData("\\begin{titlepage}\n\\vspace*{\\fill}\nPortada\n\\end{titlepage}\nTexto", PageAlignment.Bottom)]
    public void A_cover_centered_by_hand_in_latex_is_centered_in_word(string body, PageAlignment alignment)
    {
        var document = Read(body);

        var word = Word(document);
        Assert.Equal([alignment, PageAlignment.Top], Alignments(word));
        Assert.Equal(["Portada", "Texto"], word.Blocks.Select(b => b.PlainText.Trim()));

        // Cambiar el texto no toca la portada; quitarle la alineación quita su espacio.
        var edited = document.ReplaceBlock(1, (Paragraph)document.Blocks[1] with { Inlines = [new TextRun("Cambiado")] });
        Assert.Contains(body[..^"Texto".Length], LatexFile.Export(edited).Tex, StringComparison.Ordinal);
        var cover = (Paragraph)document.Blocks[0];
        var top = document.ReplaceBlock(0, cover with { Section = cover.Section! with { Page = cover.Section.Page! with { VerticalAlignment = PageAlignment.Top } } });
        Assert.All(Alignments(Latex(top)), a => Assert.Equal(PageAlignment.Top, a));
    }

    [Fact]
    public void Elastic_space_inside_a_page_does_not_align_it() =>
        Assert.Equal([PageAlignment.Top], Alignments(Read("Uno\n\n\\vfill\n\nDos\n\n\\vspace*{\\fill}\n\nTres")).Distinct());

    [Fact]
    public void A_centered_page_leaves_the_same_space_above_and_below()
    {
        // Lo que la fuente deja sobre y bajo las letras cambia de un equipo a otro: se compara con la misma portada arriba y abajo.
        var (top, center, bottom) = (Line(PageAlignment.Top), Line(PageAlignment.Center), Line(PageAlignment.Bottom));
        Assert.Equal((top.Y + bottom.Y) / 2, center.Y, 0.1);

        var pages = PageLayout.Paginate(Cover(PageAlignment.Center));
        Assert.InRange(top.Top - pages[0].Content.Top, 0, top.Height);
        Assert.InRange(pages[0].Content.Bottom - bottom.Bottom, 0, bottom.Height);
        Assert.Equal(top.Top - pages[0].Content.Top, pages[1].Items.OfType<TextPrimitive>().First().Bounds.Top - pages[1].Content.Top, 0.1); // La hoja siguiente va arriba.

        static Rect Line(PageAlignment alignment) => PageLayout.Paginate(Cover(alignment))[0].Items.OfType<TextPrimitive>().Single().Bounds;
    }

    // ---------------------------------------------------------------- Órdenes

    [Fact]
    public void A_page_change_from_here_on_starts_a_section_and_is_undone_at_once()
    {
        var editor = new DocumentEditor(New(new Paragraph(null, [new TextRun("Uno")]), new Paragraph(null, [new TextRun("Dos")])));
        editor.PlaceCaret(1, string.Empty);

        editor.SetPage(p => p.WithOrientation(PageOrientation.Landscape), PageScope.Onwards, new PageBinding(Mirrored: true));

        var section = Assert.Single(editor.Document.Blocks.OfType<Paragraph>(), p => p.Section is not null).Section!;
        Assert.Equal((PageOrientation.Portrait, PageOrientation.Landscape), (section.Page!.Orientation, editor.Document.Page!.Orientation));
        Assert.True(editor.Document.Binding.Mirrored);
        editor.Undo();
        Assert.Equal((2, default(PageBinding)), (editor.Document.Blocks.Length, editor.Document.Binding));
    }

    [Fact]
    public void A_hanging_indent_leaves_the_first_line_where_the_text_began()
    {
        var editor = new DocumentEditor(New(new Paragraph(null, [new TextRun("Autora. Título.")]) { Format = new ParagraphFormat(LeftIndent: 18) }));
        editor.PlaceCaret(0, string.Empty);
        (double, double) Indents() => (editor.CurrentParagraphStyle!.LeftIndent, editor.CurrentParagraphStyle.FirstLineIndent);

        editor.StepHanging(1);
        Assert.Equal((54, -36), Indents());
        editor.StepHanging(1);
        Assert.Equal((90, -72), Indents());
        editor.StepHanging(-1);
        editor.StepHanging(-1);
        Assert.Equal((18, 0), Indents());
    }
}
