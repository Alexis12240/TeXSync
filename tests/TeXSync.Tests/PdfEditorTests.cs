using System.Text;
using TeXSync.App;
using TeXSync.Pdfium;

namespace TeXSync.Tests;

/// <summary>Cambiar un PDF sin convertirlo: lo que se hace queda en el archivo y se puede deshacer.</summary>
public sealed class PdfEditorTests
{
    /// <summary>Dos páginas; la primera, con una línea de texto, un campo y una casilla. PDFium rehace la tabla de posiciones que falta.</summary>
    private static readonly byte[] Form = Encoding.Latin1.GetBytes("""
        %PDF-1.7
        1 0 obj <</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[7 0 R 8 0 R]/DR<</Font<</F 5 0 R>>>>/DA(/F 12 Tf 0 g)>>>> endobj
        2 0 obj <</Type/Pages/Kids[3 0 R 4 0 R]/Count 2/MediaBox[0 0 600 800]/Resources<</Font<</F 5 0 R>>>>>> endobj
        3 0 obj <</Type/Page/Parent 2 0 R/Contents 6 0 R/Annots[7 0 R 8 0 R]>> endobj
        4 0 obj <</Type/Page/Parent 2 0 R>> endobj
        5 0 obj <</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>> endobj
        6 0 obj <</Length 45>> stream
        BT /F 12 Tf 50 700 Td (Entrega: 2026) Tj ET  
        endstream endobj
        7 0 obj <</Type/Annot/Subtype/Widget/FT/Tx/T(nombre)/Rect[50 600 250 620]/F 4/P 3 0 R/DA(/F 12 Tf 0 g)>> endobj
        8 0 obj <</Type/Annot/Subtype/Widget/FT/Btn/T(acepto)/Rect[50 560 66 576]/F 4/P 3 0 R/V/Off/AS/Off/AP<</N<</Si 9 0 R/Off 9 0 R>>>>>> endobj
        9 0 obj <</Type/XObject/Subtype/Form/BBox[0 0 16 16]/Length 0>> stream
        endstream endobj
        trailer <</Root 1 0 R>>
        %%EOF
        """);

    private static PdfEditor Open(byte[] bytes)
    {
        var file = PdfEditor.Open(bytes, out var locked);
        Assert.False(locked);
        return Assert.IsType<PdfEditor>(file);
    }

    private static string TextOf(PdfEditor file) => string.Concat(file.Letters(0).Select(l => l.Text)).Trim();

    [Fact]
    public void What_is_filled_marked_and_corrected_stays_in_the_file()
    {
        using var file = Open(Form);
        Assert.True(file.Fill(file.Fields(0)[0], "Ana Ñandú"));
        Assert.True(file.Toggle(file.Fields(0)[1]));
        var line = Assert.IsType<PdfLine>(file.LineAt(0, 60, 97));
        Assert.True(file.CorrectLine(line, "Entrega: 2027"));
        var note = file.AddNote(0, 400, 50, "Falta la firma", "Ana");
        Assert.NotNull(file.Highlight(0, [line.Box], "FFE14D", "Ana"));

        using var again = Open(file.Save());
        Assert.Equal("Entrega: 2027", TextOf(again));
        Assert.Equal("Ana Ñandú", again.Fields(0)[0].Value);
        Assert.True(again.Fields(0)[1].IsChecked);
        Assert.Equal([PdfMarkKind.Note, PdfMarkKind.Highlight], again.Marks(0).Select(m => m.Kind));
        Assert.Equal((note, "Falta la firma", "Ana"), (again.Marks(0)[0].Id, again.Marks(0)[0].Text, again.Marks(0)[0].Author));
    }

    [Fact]
    public void Undo_returns_to_the_opened_file_and_redo_to_the_last_change()
    {
        using var file = Open(Form);
        Assert.True(file.Fill(file.Fields(0)[0], "Ana"));
        Assert.True(file.RemovePage(1));
        var last = file.Version;

        file.Undo();
        file.Undo();
        Assert.Equal((0, 2, string.Empty, false), (file.Version, file.PageCount, file.Fields(0)[0].Value, file.CanUndo));

        file.Redo();
        file.Redo();
        Assert.Equal((last, 1, "Ana", false), (file.Version, file.PageCount, file.Fields(0)[0].Value, file.CanRedo));
    }

    [Fact]
    public void Pages_are_moved_rotated_joined_and_extracted()
    {
        using var file = Open(Form);
        Assert.True(file.MovePage(0, 1));
        Assert.Empty(TextOf(file));
        Assert.True(file.Rotate(0));
        Assert.Equal((800, 600), file.SizeOf(0));
        Assert.True(file.Rotate(0, 3));
        Assert.Equal((600, 800), file.SizeOf(0));
        Assert.Equal(2, file.AddPages(Form, 0));
        Assert.Equal((4, "Entrega: 2026"), (file.PageCount, TextOf(file)));
        Assert.Null(file.AddPages([1, 2, 3], 0));
        Assert.Equal(4, file.PageCount);

        using var part = Open(Assert.IsType<byte[]>(file.Extract([0])));
        Assert.Equal((1, "Entrega: 2026"), (part.PageCount, TextOf(part)));
    }

    [Fact]
    public void A_PDF_carries_one_original()
    {
        var bytes = PdfEditor.WithAttachment(PdfEditor.WithAttachment(Form, "viejo.tsync", [1]), "tesis.tsync", [1, 2, 3]);
        using var file = Open(bytes);
        var original = Assert.NotNull(file.Attachment(".tsync"));
        Assert.Equal("tesis.tsync", original.Name);
        Assert.Equal([1, 2, 3], original.Content);

        using var none = Open(PdfEditor.WithAttachment(bytes, "tesis.tsync", []));
        Assert.Null(none.Attachment(".tsync"));
    }

    [Theory]
    [InlineData("tesis.tsync", "tesis")]
    [InlineData(@"..\..\Inicio\malo.tsync", "malo")]
    [InlineData("../../otro.tsync", "otro")]
    [InlineData("tesis (anterior a los cambios del PDF).tsync", "tesis")]
    [InlineData("..tsync", "Original")]
    public void The_name_of_an_original_never_leaves_its_folder(string attachment, string expected) => Assert.Equal(expected, PdfOriginal.NameOf(attachment));
}
