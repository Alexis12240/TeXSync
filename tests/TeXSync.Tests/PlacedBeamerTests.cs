using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TeXSync.App;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>PowerPoint a LaTeX con su diseño, y de vuelta (ADR-0047).</summary>
public sealed class PlacedBeamerTests
{
    public PlacedBeamerTests() => Headless.Start();

    public static TheoryData<string> Decks => [.. Templates.For(DocumentFile.PowerPoint).Where(t => t.Name != "En blanco").Select(t => t.Name)];

    private static Document Deck(string name) => Templates.For(DocumentFile.PowerPoint).Single(t => t.Name == name).Create("Puente");

    private static string Tex(Document document) => LatexFile.Export(document, "figuras", DocumentFile.Painter).Main;

    /// <summary>Lo escrito, leído otra vez con sus imágenes.</summary>
    private static Document Reopened(Document document) => LatexCode.Apply(document, Tex(document), null, DocumentFile.Painter)!;

    private static Document Beamer(string body) => LatexFile.Load(Encoding.UTF8.GetBytes(Tex(Deck("Propuesta de proyecto")) is var tex && tex.IndexOf("\\begin{document}", StringComparison.Ordinal) is var at ? tex[..at] + "\\begin{document}\n" + body + "\n\\end{document}\n" : string.Empty));

    /// <summary>Todo lo que se ve en una diapositiva, con lo de su fondo: dónde está, con qué color y qué dice.</summary>
    private static List<(double X, double Y, double Width, double Height, string? Fill, string Text)> Seen(Document document, int slide)
    {
        var sheet = document.PageOf(slide).Slide!;
        var behind = (sheet.Background is { } back ? [back] : Array.Empty<Shape>()).Concat(sheet.Objects);
        return [.. behind.Select(s => One(s, s.X, s.Y)).Concat(document.ObjectsOf(slide).Select(o => One(o.Shape, o.Shape.Floating!.OffsetX ?? default, o.Shape.Floating.OffsetY ?? default))).Where(s => s.Fill is not null || s.Text.Length > 0)];

        static (double X, double Y, double Width, double Height, string? Fill, string Text) One(Shape s, Length x, Length y) => (Math.Round(x.Points), Math.Round(y.Points), Math.Round(s.Width.Points), Math.Round(s.Height.Points), s.Fill, string.Join('\n', s.Blocks.Select(b => b.PlainText.Trim())).Trim());
    }

    private static Document Replacing(Document document, int slide, string old, string now)
    {
        var anchor = (Paragraph)document.Blocks[slide];
        var inlines = anchor.Inlines.Select(i => i is PreservedInline { Shape: { } shape } own && shape.Blocks.Any(b => b.PlainText == old)
            ? own with { Shape = shape with { Blocks = [.. shape.Blocks.Select(b => b is Paragraph p && p.PlainText == old ? p with { Inlines = [new TextRun(now)] } : b)] } }
            : i);
        return document with { Blocks = document.Blocks.SetItem(slide, anchor with { Inlines = [.. inlines] }) };
    }

    [Theory, MemberData(nameof(Decks))]
    public void A_deck_keeps_its_design_in_LaTeX_and_back_in_PowerPoint(string name)
    {
        var deck = Deck(name);
        var opened = Reopened(deck);
        Assert.True(opened.ArePlaced());
        Assert.Equal(deck.Blocks.Length, opened.Blocks.Length);
        Assert.Equal(Tex(deck), Tex(opened)); // Abrir y guardar no lo toca.

        using var stream = new MemoryStream();
        DocumentFile.Save(opened, stream, "vuelta.pptx");
        stream.Position = 0;
        using (var package = PresentationDocument.Open(stream, false))
        {
            Assert.Empty(new OpenXmlValidator().Validate(package, TestContext.Current.CancellationToken).Select(e => e.Description));
        }

        var back = DocumentFile.Load(new MemoryStream(stream.ToArray()), "vuelta.pptx");
        for (var i = 0; i < deck.Blocks.Length; i++)
        {
            Assert.Equal(Seen(deck, i), Seen(opened, i));
            Assert.Equal(Seen(deck, i), Seen(back, i));
            Assert.Equal(deck.NotesOf(i), opened.NotesOf(i));
            Assert.Equal(deck.NotesOf(i), back.NotesOf(i));
        }
    }

    [Fact]
    public void Only_the_slide_that_changes_is_written_again()
    {
        var opened = Reopened(Deck("Propuesta de proyecto"));
        var before = Tex(opened);
        var edited = Tex(Replacing(opened, 1, "A quién le afecta", "A todo el barrio"));
        string[] Frames(string tex) => tex.Split("\\end{frame}");
        var changed = Frames(before).Zip(Frames(edited)).Select((p, i) => (p, i)).Where(p => p.p.First != p.p.Second).Select(p => p.i);
        Assert.Equal([1], changed);
        Assert.Contains("A todo el barrio", edited, StringComparison.Ordinal);

        var again = LatexFile.Load(Encoding.UTF8.GetBytes(edited));
        Assert.Equal(Seen(opened, 1).Select(s => s.Text.Replace("A quién le afecta", "A todo el barrio", StringComparison.Ordinal)), Seen(again, 1).Select(s => s.Text));
        Assert.Equal(edited, Tex(again));
    }

    [Fact]
    public void Slides_can_be_moved_duplicated_removed_and_hidden()
    {
        var opened = Reopened(Deck("Propuesta de proyecto"));
        var changed = opened.DuplicateSlide(1).MoveSlide(0, 3).RemoveSlide(5).HideSlide(2, true);
        var again = LatexFile.Load(Encoding.UTF8.GetBytes(Tex(changed)));
        Assert.Equal(changed.Blocks.Length, again.Blocks.Length);
        for (var i = 0; i < changed.Blocks.Length; i++)
        {
            Assert.Equal(Seen(changed, i).Where(s => !int.TryParse(s.Text, out _)), Seen(again, i).Where(s => !int.TryParse(s.Text, out _)));
            Assert.Equal(changed.IsHidden(i), again.IsHidden(i));
        }
    }

    [Fact]
    public void A_frame_written_by_hand_has_its_title_and_its_text()
    {
        var document = Beamer("\\begin{frame}{Mi \\textbf{idea}}\n\\fondo{fondo1}\nUn texto.\n\\begin{itemize}\n\\item Uno\n\\item Dos\n\\end{itemize}\n\\note{Respira.}\n\\end{frame}");
        var shapes = document.ObjectsOf(0).Select(o => o.Shape).ToList();
        Assert.Equal([SlideRole.Title, SlideRole.Body], shapes.Select(s => s.Role));
        Assert.Equal("Mi idea", shapes[0].Blocks.Single().PlainText);
        Assert.Equal(["Un texto.", "Uno", "Dos"], shapes[1].Blocks.Select(b => b.PlainText));
        Assert.Equal("Respira.", document.NotesOf(0));
        Assert.NotNull(document.PageOf(0).Slide!.Background);
    }

    [Fact]
    public void Joined_cells_levels_and_the_main_font_are_read_from_an_object()
    {
        var document = Beamer("""
            \begin{frame}
            \begin{objeto}[fuente=\fuenteCambria]{54}{54}{400}{100}
            \begin{itemize}
            \item Uno \textrm{suelto}
            \begin{itemize}
            \item Dos
            \end{itemize}
            \end{itemize}
            \end{objeto}
            \begin{objeto}[letra=18]{54}{200}{400}{100}
            \arrayrulecolor[HTML]{AA0000}
            \begin{tabular}{|m{100bp}|m{100bp}|@{\hskip\tabcolsep}c@{}}
            A & \celda{t}{30}{B} & \alto{40} \\
            \cline{2-2}
            \sigue{} & C & \alto{50} \\
            \hline
            \end{tabular}
            \end{objeto}
            \end{frame}
            """);
        var shapes = document.ObjectsOf(0).Select(o => o.Shape).ToList();
        var items = shapes[0].Blocks.Cast<Paragraph>().ToList();
        Assert.Equal([0, 1], items.Select(p => p.List!.Value.Level));
        Assert.Equal("Cambria", document.Styles.Resolve(items[0]).FontFamily);
        Assert.Equal("Calibri", items[0].Inlines.OfType<TextRun>().Last().Format.Font);

        var table = Assert.IsType<Table>(shapes[1].Blocks[0]);
        Assert.Equal([VerticalMerge.Restart, VerticalMerge.Continue], table.Rows.Select(r => r.Cells[0].Merge));
        Assert.Equal([40.4, 50.4], table.Rows.Select(r => Math.Round(r.MinHeight.Points, 1)));
        Assert.Equal(CellAlignment.Top, table.Rows[0].Cells[1].VerticalAlignment);
        Assert.Equal("AA0000", table.Rows[0].Cells[0].Borders.Left!.Value.Color);
    }

    [Fact]
    public void Signs_that_pdfLaTeX_does_not_know_are_declared()
    {
        var tex = Tex(Deck("Informe de resultados"));
        Assert.Contains("\\DeclareUnicodeCharacter{2212}{\\ensuremath{-}}", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("DeclareUnicodeCharacter", Tex(Deck("Propuesta de proyecto")), StringComparison.Ordinal);
    }
}
