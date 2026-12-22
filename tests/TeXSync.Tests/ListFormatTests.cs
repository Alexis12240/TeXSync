using TeXSync.Formats.Docx;
using TeXSync.Model;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Bibliotecas de viñetas y numeración: cambiar el símbolo o el formato de número de una lista.</summary>
public sealed class ListFormatTests
{
    private static Document Blank(params string[] paragraphs) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [.. paragraphs.Select(p => new Paragraph(null, [new TextRun(p)]))] };

    private static TextPosition At(int paragraph, int offset = 0) => new(BlockPath.Top(paragraph), offset);

    private static string?[] Labels(Document document)
    {
        var counter = new ListCounter(document.Styles);
        return [.. document.Blocks.OfType<Paragraph>().Select(p => counter.Next(p)?.Label)];
    }

    [Fact]
    public void A_number_format_from_the_library_starts_a_list_or_changes_the_whole_list()
    {
        var document = Blank("uno", "dos", "tres", "fuera");
        var roman = document.SetListFormat(At(0), At(2), NumberFormat.UpperRoman, "%1.");
        Assert.Equal(["I.", "II.", "III.", null], Labels(roman));

        // Con el cursor en un elemento cambia toda su lista.
        var letters = roman.SetListFormat(At(1), At(1), NumberFormat.LowerLetter, "%1)");
        Assert.Equal(["a)", "b)", "c)", null], Labels(letters));

        var bullets = letters.SetListFormat(At(0), At(0), NumberFormat.Bullet, "★");
        Assert.Equal(["★", "★", "★", null], Labels(bullets));
    }

    [Fact]
    public void A_list_format_is_saved_to_Word()
    {
        var document = Blank("uno", "dos").SetListFormat(At(0), At(1), NumberFormat.UpperLetter, "%1.");
        var package = Save(document);
        Assert.Empty(SchemaErrorList(package));
        Assert.Equal(["A.", "B."], Labels(Load(package)));

        var bullets = Save(Load(package).SetListFormat(At(0), At(0), NumberFormat.Bullet, "➤"));
        Assert.Empty(SchemaErrorList(bullets));
        Assert.Equal(["➤", "➤"], Labels(Load(bullets)));
    }
}
