using System.Globalization;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Insertar símbolo y fecha y hora.</summary>
public sealed class SymbolDateTests
{
    private static readonly byte[] Features = TeXSync.Fidelity.CorpusGenerator.Features();

    public SymbolDateTests() => Headless.Start();

    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    private static readonly DateTime Moment = new(2026, 3, 5, 14, 7, 9);

    [Theory]
    [InlineData("dd/MM/yyyy", "05/03/2026")]
    [InlineData("d 'de' MMMM 'de' yyyy", "5 de marzo de 2026")]
    [InlineData("dddd, d 'de' MMMM 'de' yyyy", "jueves, 5 de marzo de 2026")]
    [InlineData("yyyy-MM-dd", "2026-03-05")]
    [InlineData("H:mm:ss", "14:07:09")]
    public void Word_pictures_are_written_like_word(string picture, string expected) =>
        Assert.Equal(expected, DateFormats.Format(Moment, picture, Spanish));

    [Fact]
    public void Every_offered_picture_formats()
    {
        foreach (var picture in DateFormats.Pictures)
        {
            Assert.False(string.IsNullOrWhiteSpace(DateFormats.Format(Moment, picture, Spanish)));
        }
    }

    [Fact]
    public void A_date_field_and_a_symbol_survive_word()
    {
        var editor = new DocumentEditor(Packages.Load(Features) with { Blocks = [new Paragraph(null, [new TextRun("Hoy: ")])] });
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.InsertDate(Moment, "d 'de' MMMM 'de' yyyy", Spanish, field: true);
        editor.InsertSymbol(" ©");
        Assert.Equal("Hoy: 5 de marzo de 2026 ©", editor.Document.Blocks[0].PlainText);

        var saved = Packages.Save(editor.Document);
        Assert.Empty(Packages.SchemaErrorList(saved));
        Assert.Contains("DATE \\@", Packages.DocumentXml(saved), StringComparison.Ordinal);

        var reloaded = Packages.Load(saved);
        var date = ((Paragraph)reloaded.Blocks[0]).Inlines.OfType<TextRun>().Single(r => r.Field is not null);
        Assert.Equal("5 de marzo de 2026", date.Text);
        Assert.StartsWith("DATE", date.Field, StringComparison.Ordinal);
        Assert.Equal("Hoy: 5 de marzo de 2026 ©", reloaded.Blocks[0].PlainText);

        // Como texto, sin campo.
        var plain = new DocumentEditor(new Document([new Paragraph(null, [])]));
        plain.InsertDate(Moment, "dd/MM/yyyy", Spanish, field: false);
        Assert.All(((Paragraph)plain.Document.Blocks[0]).Inlines.OfType<TextRun>(), r => Assert.Null(r.Field));
        Assert.Equal("05/03/2026", plain.Document.Blocks[0].PlainText);
    }
}
