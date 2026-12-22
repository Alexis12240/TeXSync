using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Insertar › Marcador y Referencias › Referencia cruzada.</summary>
public sealed class BookmarkTests
{
    private static Document Sample() => DocxFile.New(PageSetup.Default, "es-ES") with
    {
        Blocks =
        [
            new Paragraph("Heading1", [new TextRun("Introducción")]),
            new Paragraph(null, [new TextRun("Un párrafo importante.")]),
            new Paragraph("Caption", [new TextRun("Figura "), new TextRun("1") { Field = "SEQ Figura \\* ARABIC" }, new TextRun(". Un gato.")]),
            new Paragraph(null, [new TextRun("Véase .")]),
        ],
    };

    private static TextPosition At(int block, int offset) => new(BlockPath.Top(block), offset);

    private static IEnumerable<TextRun> Runs(Document document) => document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<TextRun>();

    [Fact]
    public void A_bookmark_names_the_selection_and_moves_if_added_again()
    {
        var document = Sample().AddBookmark(At(1, 4), At(1, 15), "parrafo");
        Assert.Equal(["parrafo"], document.BookmarkNames());
        Assert.Equal(At(1, 4), document.FindBookmark("PARRAFO"));
        Assert.Equal("Un párrafo importante.", document.Blocks[1].PlainText);

        document = document.AddBookmark(At(3, 0), At(3, 0), "parrafo");
        Assert.Equal(At(3, 0), document.FindBookmark("parrafo"));
        Assert.Empty(((Paragraph)document.Blocks[1]).Inlines.OfType<Bookmark>());

        Assert.Empty(document.RemoveBookmark("parrafo").BookmarkNames());
        Assert.False(Editing.IsBookmarkName("1uno"));
        Assert.False(Editing.IsBookmarkName("con espacio"));
        Assert.True(Editing.IsBookmarkName("Tabla_2"));
    }

    [Fact]
    public void Cross_references_show_the_heading_the_figure_or_the_bookmark()
    {
        var document = Sample().AddBookmark(At(1, 3), At(1, 10), "clave");
        var choices = document.ReferenceChoices();
        var heading = Assert.Single(choices, c => c.Kind == ReferenceChoice.Heading);
        var figure = Assert.Single(choices, c => c.Kind == "Figura");
        Assert.Equal("Figura 1. Un gato.", figure.Label);
        Assert.Single(choices, c => c is { Kind: ReferenceChoice.Marked, Bookmark: "clave" });

        var (withFigure, _) = document.InsertCrossReference(At(3, 6), figure, ReferenceShows.Text);
        var (withHeading, _) = withFigure.InsertCrossReference(At(3, 6), heading, ReferenceShows.Text);
        var (withPage, _) = withHeading.InsertCrossReference(At(3, 6), withHeading.ReferenceChoices().Single(c => c.Bookmark == "clave"), ReferenceShows.Page, _ => "3");
        Assert.Equal("Véase 3IntroducciónFigura 1.", withPage.Blocks[3].PlainText);

        // A lo citado se le pone un marcador oculto, como en Word, que ya no sale en la lista de marcadores.
        Assert.Equal(["clave"], withPage.BookmarkNames());
        Assert.NotNull(withPage.ReferenceChoices().Single(c => c.Kind == "Figura").Bookmark);

        // Al cambiar lo citado, el campo se pone al día.
        var renamed = withPage.ReplaceAt(BlockPath.Top(0), ((Paragraph)withPage.Blocks[0]) with { Inlines = [.. ((Paragraph)withPage.Blocks[0]).Inlines.Select(i => i is TextRun { Text: "Introducción" } r ? r with { Text = "Inicio" } : i)] });
        Assert.Contains("Inicio", Fields.Update(renamed).Document.Blocks[3].PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void Bookmarks_and_cross_references_survive_word_and_latex()
    {
        var document = Sample().AddBookmark(At(1, 3), At(1, 10), "clave");
        var figure = document.ReferenceChoices().Single(c => c.Kind == "Figura");
        (document, _) = document.InsertCrossReference(At(3, 6), figure, ReferenceShows.Text);

        var word = Packages.Load(Packages.Save(document));
        Assert.Equal(["clave"], word.BookmarkNames());
        Assert.Contains(Runs(word), r => r.Field?.StartsWith("REF _Ref", StringComparison.Ordinal) == true && r.Text == "Figura 1");

        var tex = LatexFile.Export(word with { Source = null }).Tex;
        Assert.Contains("\\label{clave}", tex, StringComparison.Ordinal);
        Assert.Contains("\\ref{", tex, StringComparison.Ordinal);
    }
}
