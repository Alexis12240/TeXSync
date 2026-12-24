using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Casillas de formulario, guías de pronunciación y color de página, con las medidas de Word (Arial de 10 puntos).</summary>
public sealed class WordInlineTests
{
    public WordInlineTests() => Headless.Start();

    private static string R(string text) => $"<w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r>";

    private static string Box(string size, string state, string look = "") =>
        $"<w:r><w:rPr>{look}</w:rPr><w:fldChar w:fldCharType=\"begin\"><w:ffData><w:name w:val=\"C\"/><w:checkBox>{size}{state}</w:checkBox></w:ffData></w:fldChar></w:r>"
        + "<w:r><w:instrText xml:space=\"preserve\"> FORMCHECKBOX </w:instrText></w:r><w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r>";

    [Theory]
    [InlineData("<w:sizeAuto/>", "<w:default w:val=\"0\"/>", "", 11.5, false)]
    [InlineData("<w:sizeAuto/>", "<w:default w:val=\"0\"/><w:checked/>", "<w:sz w:val=\"28\"/>", 16.1, true)]
    [InlineData("<w:size w:val=\"40\"/>", "<w:default w:val=\"1\"/>", "", 23, true)]
    [InlineData("<w:size w:val=\"16\"/>", "<w:default w:val=\"1\"/><w:checked w:val=\"0\"/>", "", 9.2, false)]
    public void A_form_check_box_is_a_square_as_tall_as_its_letters(string size, string state, string look, double advance, bool marked)
    {
        var page = PageLayout.Paginate(OfficeLayoutTests.Load($"<w:p>{R("ab")}{Box(size, state, look)}{R("cd")}</w:p>{OfficeLayoutTests.P("sigue")}"))[0];
        var box = page.Items.OfType<CheckBoxPrimitive>().Single();
        var line = page.Items.OfType<TextPrimitive>().First();

        Assert.Equal(marked, box.Checked);
        Assert.Equal((advance - 2.3) * 96 / 72, box.Box.Width, 0.2);
        Assert.Equal((11.1 + advance) * 96 / 72, line.Line.TextRuns.Take(2).OfType<Avalonia.Media.TextFormatting.DrawableTextRun>().Sum(r => r.Size.Width), 0.4); // «cd» empieza ahí.
        Assert.Equal((advance > 11.5 ? advance : 11.5) * 96 / 72, page.Items.OfType<TextPrimitive>().Last().Origin.Y - page.Content.Y, 0.4);
    }

    private static string Guide(string text, string guide, string alignment = "center", int raise = 18) =>
        $"<w:r><w:ruby><w:rubyPr><w:rubyAlign w:val=\"{alignment}\"/><w:hps w:val=\"10\"/><w:hpsRaise w:val=\"{raise.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"/><w:hpsBaseText w:val=\"20\"/></w:rubyPr>"
        + $"<w:rt><w:r><w:rPr><w:sz w:val=\"10\"/></w:rPr><w:t>{guide}</w:t></w:r></w:rt><w:rubyBase>{R(text)}</w:rubyBase></w:ruby></w:r>";

    [Theory]
    [InlineData("center", 26)]
    [InlineData("left", 13.9)]
    [InlineData("right", 38)]
    [InlineData("distributeLetter", 13.9)]
    [InlineData("distributeSpace", 16.8)]
    public void A_guide_goes_above_its_text_and_makes_the_line_taller(string alignment, double left)
    {
        var document = OfficeLayoutTests.Load($"<w:p>{R("ab ")}{Guide("palabra", "guia", alignment)}{R(" cd")}</w:p>{OfficeLayoutTests.P("sigue")}");
        var page = PageLayout.Paginate(document)[0];
        var labels = page.Items.OfType<PicturePrimitive>().Single().Items.Cast<LabelPrimitive>().ToList();

        Assert.Equal("ab palabra cd\nsigue", document.PlainText);
        Assert.Equal(13.9 * 96 / 72, labels[0].Box.X - page.Content.X, 0.2);
        Assert.Equal(left * 96 / 72, labels[1].Box.X - page.Content.X, 0.4);
        Assert.Equal(9 * 96 / 72, labels[0].Box.Y + labels[0].Layout.Baseline - labels[1].Box.Y - labels[1].Layout.Baseline, 0.1);
        Assert.Equal(15.8 * 96 / 72, page.Items.OfType<TextPrimitive>().Last().Origin.Y - page.Content.Y, 0.4);
    }

    [Fact]
    public void A_short_text_is_centered_under_a_long_guide()
    {
        var page = PageLayout.Paginate(OfficeLayoutTests.Load($"<w:p>{Guide("ab", "guia larga")}</w:p>"))[0];
        var labels = page.Items.OfType<PicturePrimitive>().Single().Items.Cast<LabelPrimitive>().ToList();

        Assert.Equal(5.5 * 96 / 72, labels[0].Box.X - labels[1].Box.X, 0.2);
    }

    [Fact]
    public void The_page_color_covers_the_page_and_is_kept()
    {
        var document = OfficeLayoutTests.Load(OfficeLayoutTests.P("texto"), background: "<w:background w:color=\"FFE0A0\"/>");
        var page = PageLayout.Paginate(document)[0];

        Assert.Equal(new Avalonia.Rect(page.Size), Assert.Single(page.Backdrop).Bounds);
        Assert.Equal("FFE0A0", Packages.Load(Packages.Save(document)).PageColor);
    }
}
