using System.Collections.Immutable;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Buscar y reemplazar: en el cuerpo, en tablas y en el texto de las formas, como en Word.</summary>
public sealed class SearchTests
{
    private static readonly byte[] Shapes = TeXSync.Fidelity.CorpusGenerator.Shapes();

    public SearchTests() => Headless.Start();

    private static Paragraph Text(params TextRun[] runs) => new(null, [.. runs]);

    private static Document Sample() => new(
    [
        Text(new TextRun("Hola "), new TextRun("mundo", new RunFormat(Bold: true)), new TextRun(", MUNDO mundos.")),
        new Table(null, [], default, [new TableRow([new TableCell([Text(new TextRun("otro mundo"))])])]),
        Text(new TextRun("aaaa")),
    ]);

    [Fact]
    public void Matches_ignore_case_by_default_and_can_require_whole_words_or_case()
    {
        var document = Sample();

        Assert.Equal(4, document.Find("mundo").Count());
        Assert.Equal(3, document.Find("mundo", new SearchOptions(WholeWord: true)).Count());
        Assert.Equal(2, document.Find("mundo", new SearchOptions(MatchCase: true, WholeWord: true)).Count());
        Assert.Equal(2, document.Find("aa").Count());

        var inTable = document.Find("otro").Single();
        Assert.Equal([1, 0, 0, 0], inTable.From.Paragraph.Steps);
    }

    [Fact]
    public void Replacing_keeps_the_format_of_the_first_letter()
    {
        var document = Sample();
        var match = document.Find("mundo").First();

        var (replaced, caret) = document.Replace(match, "planeta");

        var paragraph = (Paragraph)replaced.Blocks[0];
        Assert.Equal("Hola planeta, MUNDO mundos.", paragraph.PlainText);
        Assert.Contains(paragraph.Inlines.OfType<TextRun>(), r => r.Text == "planeta" && r.Format.Bold);
        Assert.Equal(new TextPosition(BlockPath.Top(0), 12), caret);
    }

    [Fact]
    public void Replace_all_reaches_tables_and_text_boxes_and_survives_saving()
    {
        var document = Packages.Load(Shapes);
        Assert.Contains(document.Find("Elipse"), m => m.From.Paragraph.Steps.Length > 1);

        var (replaced, count) = document.ReplaceAll("Elipse", "Óvalo");
        Assert.True(count >= 1);
        Assert.Empty(replaced.Find("Elipse"));

        var saved = Packages.Save(replaced);
        Assert.Equal(0, Packages.SchemaErrors(saved));
        var reloaded = Packages.Load(saved);
        Assert.Empty(reloaded.Find("Elipse"));
        Assert.Equal(count, reloaded.Find("Óvalo").Count());
    }

    [Fact]
    public void The_editor_finds_next_wraps_highlights_replaces_and_undoes()
    {
        var editor = new DocumentEditor(Sample());
        editor.SetSearch("mundo");

        Assert.Equal(4, editor.Matches.Length);
        Assert.NotEmpty(editor.MatchBoxes(0));
        Assert.True(editor.FindNext());
        Assert.Equal(0, editor.CurrentMatch);
        Assert.Equal("mundo", editor.SelectedText());
        Assert.True(editor.FindNext(backward: true));
        Assert.Equal(3, editor.CurrentMatch);
        Assert.True(editor.FindNext());
        Assert.Equal(0, editor.CurrentMatch);

        Assert.True(editor.ReplaceCurrent("tierra"));
        Assert.Equal(3, editor.Matches.Length);
        Assert.Equal(0, editor.CurrentMatch);
        Assert.Equal("MUNDO", editor.SelectedText());

        Assert.Equal(3, editor.ReplaceAll("tierra"));
        Assert.Empty(editor.Matches);
        Assert.Equal("Hola tierra, tierra tierras.", editor.Document.Blocks[0].PlainText);
        editor.Undo();
        Assert.Equal(3, editor.Matches.Length);

        editor.SetSearch(null);
        Assert.Empty(editor.MatchBoxes(0));
    }
}
