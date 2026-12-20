using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Índice, referencias, citas, notas y números de ecuación, en LaTeX, en Word y en la página.</summary>
public sealed class ReferenceTests
{
    private const string Article = """
        \documentclass{article}
        \usepackage[spanish]{babel}
        \usepackage{hyperref}
        \begin{document}
        \tableofcontents
        \section{Uno}\label{uno}
        Texto\footnote{La nota.} con cita \cite{a} y \href{https://example.org/x}{vínculo}.
        \begin{equation}\label{masa}
        E=mc^2
        \end{equation}
        \section{Dos}\label{dos}
        Véase~\ref{uno}, \eqref{masa} y la página \pageref{dos}.
        \begin{thebibliography}{9}
        \bibitem{a} Autora, Libro.
        \end{thebibliography}
        \end{document}

        """;

    public ReferenceTests() => Headless.Start();

    private static Document Read(string tex) => LatexFile.Load(Encoding.UTF8.GetBytes(tex));

    private static string Write(Document document)
    {
        using var stream = new MemoryStream();
        LatexFile.Save(document, stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string TextOf(Document document, string containing) =>
        document.Blocks.Single(b => b.Field is null && b.PlainText.Contains(containing, StringComparison.Ordinal)).PlainText.Replace('\u00A0', ' ');

    private static IEnumerable<string> Contents(Document document) =>
        document.Blocks.OfType<Paragraph>().Where(p => p.StyleId?.StartsWith("TOC", StringComparison.Ordinal) == true && p.StyleId != Fields.ContentsHeading)
            .Select(p => string.Join(' ', p.PlainText.Split('\t').Take(2)));

    private static IEnumerable<T> All<T>(Document document) where T : Inline => document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<T>();

    [Fact]
    public void Latex_shows_its_contents_and_numbers_as_in_the_pdf()
    {
        var document = Read(Article);

        Assert.Equal(["1 Uno", "2 Dos"], Contents(document));
        Assert.Contains("cita [1] y vínculo", TextOf(document, "con cita"), StringComparison.Ordinal);
        Assert.StartsWith("Véase 1, (1) y la página", TextOf(document, "Véase"), StringComparison.Ordinal);
        Assert.Equal("1", Assert.Single(Assert.Single(All<Equation>(document)).Numbers)!.Text);
        Assert.Equal("La nota.", Assert.Single(All<Note>(document)).Blocks[0].PlainText);
        Assert.Equal(Article, Write(document));
    }

    [Fact]
    public void References_survive_word_and_come_back_as_latex_commands()
    {
        var word = Load(Save(Read(Article)));

        Assert.Equal("La nota.", Assert.Single(All<Note>(word)).Blocks[0].PlainText.Trim());
        Assert.Contains(All<TextRun>(word), r => r.Field?.Contains("REF uno", StringComparison.Ordinal) == true && r.Text == "1");
        Assert.Contains(All<TextRun>(word), r => r.Wrapper?.Target == "https://example.org/x");
        Assert.Equal("1", Assert.Single(Assert.Single(All<Equation>(word)).Numbers)!.Text);

        var tex = Write(word with { Source = null });
        Assert.Contains("\\tableofcontents", tex, StringComparison.Ordinal);
        Assert.Contains("\\section{Uno}\\label{uno}", tex, StringComparison.Ordinal);
        Assert.Contains("\\footnote{La nota.}", tex, StringComparison.Ordinal);
        Assert.Contains("\\ref{uno}", tex, StringComparison.Ordinal);
        Assert.Contains("\\eqref{masa}", tex.Replace("(\\ref{masa})", "\\eqref{masa}", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("\\cite{a}", tex, StringComparison.Ordinal);
        Assert.Contains("\\bibitem{a}", tex, StringComparison.Ordinal);
        Assert.Contains("\\href{https://example.org/x}{vínculo}", tex, StringComparison.Ordinal);
        Assert.Equal(["1 Uno", "2 Dos"], Contents(Read(tex)));
    }

    [Fact]
    public void Word_headings_without_numbers_stay_in_the_contents()
    {
        var tex = Write(DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [new Paragraph("Heading1", [new TextRun("Título")]), new Paragraph(null, [new TextRun("Texto.")])] });

        Assert.Equal("Heading1", Assert.IsType<Paragraph>(Read(tex).Blocks[0]).StyleId);
    }

    [Fact]
    public void Deleting_a_heading_renumbers_what_follows()
    {
        var editor = new DocumentEditor(Read(Article));
        Assert.Contains(editor.Document.Blocks, b => b.PlainText.EndsWith("página 1.", StringComparison.Ordinal));
        var heading = editor.Document.Blocks.First(b => b.Field is null && b.PlainText == "Uno");
        var at = editor.Document.Blocks.IndexOf(heading);

        var (renumbered, _) = Fields.Update(editor.Document with { Blocks = editor.Document.Blocks.RemoveAt(at) });

        Assert.Equal(["1 Dos"], Contents(renumbered));
        Assert.StartsWith("Véase ??, (1)", TextOf(renumbered, "Véase"), StringComparison.Ordinal);
    }

    [Fact]
    public void Notes_go_to_the_foot_of_the_page_that_calls_them()
    {
        var note = new Note([new Paragraph("FootnoteText", [new TextRun("Al pie.")])]);
        Block Line(int i) => new Paragraph(null, i == 70 ? [new TextRun("Con nota"), note] : [new TextRun($"Línea {i}")]);

        var pages = PageLayout.Paginate(new Document([.. Enumerable.Range(0, 100).Select(Line)]));

        var page = Assert.Single(pages, p => p.Items.OfType<NotesPrimitive>().Any());
        Assert.Single(page.Items.OfType<NoteCallPrimitive>());
        var foot = Assert.Single(page.Items.OfType<NotesPrimitive>());
        Assert.Equal(page.Content.Bottom, foot.Box.Bottom, 1);
        Assert.All(page.Items.OfType<TextPrimitive>(), t => Assert.True(t.Box.Bottom <= foot.Box.Top + 0.1));
    }

    [Fact]
    public void A_note_longer_than_the_page_goes_on_in_the_next()
    {
        var note = new Note([.. Enumerable.Range(0, 120).Select(i => (Block)new Paragraph(null, [new TextRun($"Nota {i}")]))]);

        var pages = PageLayout.Paginate(new Document([new Paragraph(null, [new TextRun("Texto"), note])]));

        Assert.True(pages.Length > 1);
        Assert.Equal(120, pages.SelectMany(p => p.Items.OfType<NotesPrimitive>()).Sum(n => n.Items.OfType<TextPrimitive>().Count()));
    }

    [Fact]
    public void Removing_bold_after_an_item_does_not_join_it_to_the_command()
    {
        var document = Read("\\documentclass{article}\n\\begin{document}\n\\begin{itemize}\n\\item\\textbf{Uno} dos\n\\end{itemize}\n\\end{document}\n");
        var paragraph = (Paragraph)document.Blocks[0];
        var plain = paragraph.ReplaceInline(0, (TextRun)paragraph.Inlines[0] with { Format = default });

        Assert.Equal("Uno dos", Read(Write(document.ReplaceBlock(0, plain))).Blocks[0].PlainText);
    }

    [Fact]
    public void Deleting_the_first_appendix_keeps_the_others_lettered()
    {
        var document = Read("\\documentclass{article}\n\\begin{document}\n\\section{Uno}\n\\appendix\n\\section{Dos}\n\n\\section{Tres}\n\\end{document}\n");

        Assert.Contains("\\appendix", Write(document with { Blocks = document.Blocks.RemoveAt(1) }), StringComparison.Ordinal);
    }
}
