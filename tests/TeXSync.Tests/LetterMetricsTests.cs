using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Espaciado, ancho, altura y ajuste de pares de las letras (<c>w:spacing</c>, <c>w:w</c>, <c>w:position</c>, <c>w:kern</c>).</summary>
public sealed class LetterMetricsTests
{
    public LetterMetricsTests() => Headless.Start();

    private const string Kerned = "<w:style w:type=\"paragraph\" w:styleId=\"K\"><w:name w:val=\"K\"/><w:rPr><w:kern w:val=\"20\"/><w:spacing w:val=\"60\"/></w:rPr></w:style>"
        + "<w:style w:type=\"character\" w:styleId=\"C\"><w:name w:val=\"C\"/><w:rPr><w:spacing w:val=\"40\"/></w:rPr></w:style>";

    private static string Run(string text, string properties) => $"<w:r><w:rPr>{properties}</w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r>";

    private static List<TextPrimitive> Lines(string runs, string paragraph = "") =>
        [.. PageLayout.Paginate(OfficeLayoutTests.Load($"<w:p><w:pPr>{paragraph}</w:pPr>{runs}</w:p>", Kerned))[0].Items.OfType<TextPrimitive>()];

    private static double Points(string runs, string paragraph = "") => Lines(runs, paragraph)[0].Line.WidthIncludingTrailingWhitespace * 72 / 96;

    [Fact]
    public void Letter_spacing_goes_after_every_letter()
    {
        var plain = Points(Run("espaciado", ""));

        Assert.Equal(plain + (9 * 2), Points(Run("espaciado", "<w:spacing w:val=\"40\"/>")), 2);
        Assert.Equal(plain - (9 * 0.5), Points(Run("espaciado", "<w:spacing w:val=\"-10\"/>")), 2);
        Assert.Equal(plain + (9 * 2), Points(Run("espaciado", "<w:rStyle w:val=\"C\"/>")), 2);
        Assert.Equal(plain + (9 * 3), Points(Run("espaciado", ""), "<w:pStyle w:val=\"K\"/>"), 2);
        Assert.Equal(plain, Points(Run("espaciado", "<w:spacing w:val=\"0\"/>"), "<w:pStyle w:val=\"K\"/>"), 2);
    }

    [Fact]
    public void Spaced_text_breaks_and_keeps_its_characters()
    {
        var text = string.Join(' ', Enumerable.Repeat("palabra", 60)) + " \u4e2d\u6587 fin";
        var lines = Lines(Run(text, "<w:spacing w:val=\"40\"/>") + Run(" y sigue", ""));

        Assert.True(lines.Count > Lines(Run(text, "") + Run(" y sigue", "")).Count);
        Assert.Equal(text + " y sigue", string.Concat(lines.SelectMany(l => l.Line.TextRuns).Select(r => r.Text.ToString())));
        Assert.All(lines.SkipLast(1), l => Assert.InRange(l.Line.Width, 500, 624));
    }

    /// <summary>Con letras de dos <c>char</c> en un trozo con espaciado, lo que iba detrás impedía abrir el documento.</summary>
    [Theory]
    [InlineData("y")]
    [InlineData("y</w:t><w:br/><w:t>abajo")]
    [InlineData("\u0645\u0631")]
    public void Letters_of_two_units_go_with_plain_text(string rest)
    {
        var lines = Lines(Run("\U0001D45D\U0001D460\U0001D452\U0001D45D", "<w:spacing w:val=\"40\"/>") + Run(rest, ""));

        Assert.Equal(rest.Contains("<w:br/>", StringComparison.Ordinal) ? 2 : 1, lines.Count);
        Assert.StartsWith("\U0001D45D\U0001D460\U0001D452\U0001D45D", string.Concat(lines.SelectMany(l => l.Line.TextRuns).Select(r => r.Text.ToString())), StringComparison.Ordinal);
    }

    [Fact]
    public void Letters_are_widened_and_raised()
    {
        var plain = Lines(Run("ancho", ""))[0];
        var raised = Lines(Run("ancho", "<w:position w:val=\"12\"/>"))[0];

        Assert.Equal(Points(Run("ancho", "")) * 1.5, Points(Run("ancho", "<w:w w:val=\"150\"/>")), 2);
        Assert.Equal(6 * 96 / 72.0, raised.Origin.Y + raised.Line.Baseline - plain.Origin.Y - plain.Line.Baseline, 2);
    }

    [Fact]
    public void A_run_asks_for_or_refuses_kerning()
    {
        Assert.True(Points(Run("AVAVAV", "<w:kern w:val=\"20\"/>")) < Points(Run("AVAVAV", "")) - 1);
        Assert.Equal(Points(Run("AVAVAV", "")), Points(Run("AVAVAV", "<w:kern w:val=\"0\"/><w:spacing w:val=\"0\"/>"), "<w:pStyle w:val=\"K\"/>"), 2);
    }

    [Fact]
    public void A_line_of_superscript_text_rises_like_the_one_beside_normal_text()
    {
        double Up(string runs) => Lines(runs)[0] is var line && line.Line.TextRuns.OfType<Avalonia.Media.TextFormatting.ShapedTextRun>().Last() is var run ? -run.ShapedBuffer[0].GlyphOffset.Y : 0;

        Assert.Equal(3.5 * 96 / 72, Up(Run("alto", "<w:vertAlign w:val=\"superscript\"/>")), 2);
        Assert.Equal(3.5 * 96 / 72, Up(Run("base", "") + Run("alto", "<w:vertAlign w:val=\"superscript\"/>")), 2);
    }

    [Fact]
    public void Text_aligned_to_the_right_leaves_its_last_space_outside()
    {
        var lines = Lines(Run(string.Join(' ', Enumerable.Repeat("palabra", 60)), ""), "<w:jc w:val=\"right\"/>");

        Assert.All(lines, l => Assert.Equal(96 + 624, l.Origin.X + l.Line.Start + l.Line.Width, 1));
    }

    [Fact]
    public void Letter_metrics_survive_saving()
    {
        var document = OfficeLayoutTests.Load(OfficeLayoutTests.P("texto"));
        var format = new RunFormat { LetterSpacing = 1.5, LetterScale = 0.9, Raise = -2.5, KernFrom = 12 };
        var paragraph = (Paragraph)document.Blocks[0];
        var stream = new MemoryStream();
        DocxFile.Save(document.ReplaceBlock(0, paragraph with { Inlines = [((TextRun)paragraph.Inlines[0]) with { Format = format }] }), stream);
        stream.Position = 0;

        Assert.Equal(format, ((TextRun)((Paragraph)DocxFile.Load(stream).Blocks[0]).Inlines[0]).Format);
    }
}
