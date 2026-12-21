using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Autocorrección mientras se escribe, como en Word, con Ctrl+Z para deshacer solo la corrección.</summary>
public sealed class AutoCorrectTests
{
    public AutoCorrectTests() => Headless.Start();

    private static DocumentEditor Empty()
    {
        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX"));
        editor.MoveToDocumentEdge(end: false, extend: false);
        return editor;
    }

    /// <summary>Escribe carácter a carácter, como el teclado.</summary>
    private static DocumentEditor Typed(string keys, DocumentEditor? editor = null)
    {
        editor ??= Empty();
        foreach (var c in keys)
        {
            editor.Type(c.ToString());
        }

        return editor;
    }

    private static string Text(DocumentEditor editor) => editor.Document.Blocks[0].PlainText;

    [Theory]
    [InlineData("hola mundo. adiós ", "Hola mundo. Adiós ")]
    [InlineData("¿qué tal? bien ", "¿Qué tal? Bien ")]
    [InlineData("p. ej. esto ", "P. ej. esto ")]
    [InlineData("ver www.ejemplo.com ahora ", "Ver www.ejemplo.com ahora ")]
    [InlineData("el iPhone ", "El iPhone ")]
    [InlineData("dijo \"hola\" y 'adiós' ", "Dijo “hola” y ‘adiós’ ")]
    [InlineData("l'eau ", "L’eau ")]
    [InlineData("(c) 2026 ", "© 2026 ")]
    [InlineData("a -> b ", "A → b ")]
    [InlineData("espera...", "Espera…")]
    [InlineData("uno--dos ", "Uno—dos ")]
    [InlineData("10 - 20 ", "10 – 20 ")]
    public void Typing_corrects_like_word(string keys, string expected) => Assert.Equal(expected, Text(Typed(keys)));

    [Fact]
    public void Undo_right_after_a_correction_keeps_what_was_typed()
    {
        var editor = Typed("(c) ");
        Assert.Equal("© ", Text(editor));

        editor.Undo();
        Assert.Equal("(c) ", Text(editor));
        Assert.Equal(4, editor.Caret!.Value.Offset);
    }

    [Fact]
    public void The_correction_keeps_the_format_of_the_text()
    {
        var editor = Empty();
        editor.ToggleFormat(FormatToggle.Bold);
        Typed("hola ", editor);

        var runs = ((Paragraph)editor.Document.Blocks[0]).Inlines.OfType<TextRun>().ToList();
        Assert.Equal("Hola ", string.Concat(runs.Select(r => r.Text)));
        Assert.All(runs, r => Assert.True(r.Format.Bold));
    }

    [Theory]
    [InlineData("1. ", true)]
    [InlineData("a) ", true)]
    [InlineData("- ", false)]
    [InlineData("* ", false)]
    public void A_list_marker_at_the_start_makes_a_list(string keys, bool numbered)
    {
        var editor = Typed(keys);
        Assert.Equal(string.Empty, Text(editor));
        Assert.Equal(numbered, editor.CurrentList);

        Typed("uno ", editor);
        Assert.Equal("Uno ", Text(editor));

        // Deshacer: la mayúscula, lo escrito y la lista, que devuelve la marca.
        editor.Undo();
        editor.Undo();
        editor.Undo();
        Assert.Null(editor.CurrentList);
        Assert.Equal(keys, Text(editor));
    }

    [Fact]
    public void Autocorrection_can_be_turned_off()
    {
        var editor = Empty();
        editor.AutoCorrecting = false;
        Assert.Equal("hola. \"x\" (c) ", Text(Typed("hola. \"x\" (c) ", editor)));
    }
}
