using System.Text.RegularExpressions;
using TeXSync.Fidelity;
using TeXSync.Model;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Escribir, borrar, partir y dar formato al texto: el resultado se guarda sin perder nada más.</summary>
public sealed class TextEditingTests
{
    private static readonly byte[] Features = CorpusGenerator.Features();

    private static TextPosition At(int block, int offset) => new(BlockPath.Top(block), offset);

    [Fact]
    public void Typing_inside_a_run_changes_only_those_characters()
    {
        var document = Load(Features);
        var offset = document.Blocks[2].PlainText.IndexOf("negritas", StringComparison.Ordinal) + 5;

        var (edited, caret) = document.InsertText(At(2, offset), "XY");

        Assert.Equal(offset + 2, caret.Offset);
        var bytes = Save(edited);
        Assert.Equal(("", "XY"), Difference(DocumentXml(Features), DocumentXml(bytes)));
        Assert.Contains("negriXYtas", Load(bytes).Blocks[2].PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void Enter_splits_a_paragraph_and_both_halves_keep_style_and_formatting()
    {
        var document = Load(Features);
        var title = document.Blocks[0].PlainText;

        var (edited, caret) = document.SplitParagraph(At(0, 7));
        var bytes = Save(edited);
        var reloaded = Load(bytes);

        Assert.Equal(At(1, 0), caret);
        Assert.Equal(title[..7], reloaded.Blocks[0].PlainText);
        Assert.Equal(title[7..], reloaded.Blocks[1].PlainText);
        Assert.Equal("Title", ((Paragraph)reloaded.Blocks[1]).StyleId);
        Assert.Equal(2, Regex.Count(DocumentXml(bytes), "w:val=\"Title\""));
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Splitting_a_colored_run_keeps_the_color_on_both_halves()
    {
        var document = Load(Features);
        var offset = document.Blocks[2].PlainText.IndexOf("con color", StringComparison.Ordinal);

        var bytes = Save(document.SplitParagraph(At(2, offset)).Document);

        Assert.Equal(2, Regex.Count(DocumentXml(bytes), "w:val=\"1F4E79\""));
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Enter_at_the_start_of_a_paragraph_does_not_duplicate_its_bookmark()
    {
        var document = Load(Features);

        var (edited, _) = document.SplitParagraph(At(3, 0));
        var bytes = Save(edited);

        Assert.Equal(string.Empty, Load(bytes).Blocks[3].PlainText);
        Assert.Equal(1, Regex.Count(DocumentXml(bytes), "w:name=\"marcador\""));
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Backspace_at_the_start_joins_with_the_previous_paragraph()
    {
        var document = Load(Features);
        var joined = document.Blocks[1].PlainText + document.Blocks[2].PlainText;

        var (edited, caret) = document.Backspace(At(2, 0));
        var reloaded = Load(Save(edited));

        Assert.Equal(At(1, document.Blocks[1].PlainText.Length), caret);
        Assert.Equal(joined, reloaded.Blocks[1].PlainText);
        Assert.Equal(document.Blocks.Length - 1, reloaded.Blocks.Length);
    }

    [Fact]
    public void Deleting_across_paragraphs_and_a_table_merges_the_ends()
    {
        var document = Load(Features);
        var tableIndex = document.Blocks.IndexOf(document.Blocks.First(b => b is Table));
        var from = At(tableIndex - 2, 3);
        var to = At(tableIndex + 1, 5);

        var (edited, caret) = document.Delete(from, to);
        var bytes = Save(edited);
        var reloaded = Load(bytes);

        Assert.Equal(from, caret);
        Assert.Equal(edited.PlainText, reloaded.PlainText);
        Assert.Equal(document.Blocks.Length - 3, reloaded.Blocks.Length);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Typing_inside_a_table_cell_edits_that_cell()
    {
        var document = Load(Features);
        var tableIndex = document.Blocks.IndexOf(document.Blocks.First(b => b is Table));
        var cell = new TextPosition(new BlockPath([tableIndex, 1, 1, 0]), 0);

        var (edited, _) = document.InsertText(cell, "Nueva ");
        var bytes = Save(edited);

        Assert.Equal("Nueva Celda 2,2", ((Table)Load(bytes).Blocks[tableIndex]).Rows[1].Cells[1].PlainText);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Pasting_several_lines_creates_paragraphs()
    {
        var document = Load(Features);

        var (edited, caret) = document.InsertText(At(1, 0), "uno\r\ndos\ntres ");

        Assert.Equal(At(3, 5), caret);
        var reloaded = Load(Save(edited));
        Assert.Equal(["uno", "dos", "tres Introducción"], reloaded.Blocks.Take(4).Skip(1).Select(b => b.PlainText));
        Assert.All(reloaded.Blocks.Skip(1).Take(3), b => Assert.Equal("Heading1", ((Paragraph)b).StyleId));
    }

    [Fact]
    public void Toggling_bold_on_part_of_a_run_splits_it_and_survives_a_reload()
    {
        var document = Load(Features);
        var start = document.Blocks[2].PlainText.IndexOf("normal", StringComparison.Ordinal);

        var edited = document.ToggleFormat(At(2, start), At(2, start + 6), FormatToggle.Bold);
        var bytes = Save(edited);
        var runs = ((Paragraph)Load(bytes).Blocks[2]).Inlines.OfType<TextRun>().ToList();

        Assert.Contains(runs, r => r.Text == "normal" && r.Format.Bold);
        Assert.Contains(runs, r => r.Text == "Texto " && !r.Format.Bold);
        Assert.Equal(document.PlainText, Load(bytes).PlainText);

        var undone = edited.ToggleFormat(At(2, start), At(2, start + 6), FormatToggle.Bold);
        Assert.DoesNotContain(((Paragraph)undone.Blocks[2]).Inlines.OfType<TextRun>(), r => r.Text == "normal" && r.Format.Bold);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void The_original_document_stays_intact_so_undo_is_free()
    {
        var document = Load(Features);

        _ = document.InsertText(At(2, 0), "algo").Document.SplitParagraph(At(2, 2));

        Assert.Equal(Features, Save(document));
    }

    [Fact]
    public void Paths_list_body_and_cell_paragraphs_in_reading_order()
    {
        var document = Load(Features);
        var paths = document.Paragraphs().ToList();

        Assert.Equal(paths.Order(), paths);
        Assert.Contains(new BlockPath([8, 0, 0, 0]), paths);
        Assert.Equal("Celda 1,1", document.ParagraphAt(new BlockPath([8, 0, 0, 0])).PlainText);
        Assert.Equal("a", document.ParagraphAt(new BlockPath([10, 1, 2, 0, 0, 0, 0])).PlainText);
    }
}
