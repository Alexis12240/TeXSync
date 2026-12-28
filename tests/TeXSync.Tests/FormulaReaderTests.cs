using TeXSync.Formats.Pdf;
using TeXSync.Pdfium;

namespace TeXSync.Tests;

/// <summary>Las fórmulas de un PDF se leen por el sitio de sus letras, y ante la duda no se leen.</summary>
public sealed class FormulaReaderTests
{
    private static readonly PdfFont Italic = new("LMMathItalic10-Regular", false, true, false, true);
    private static readonly PdfFont Roman = new("LMRoman10-Regular", false, false, false, true);
    private static readonly PdfFont Symbol = new("LMMathSymbols10-Regular", false, false, false, true);
    private static readonly PdfFont Large = new("LMMathExtension10-Regular", false, false, false, true);

    private static PdfGlyph At(string text, double left, double baseline, double size = 11, PdfFont? font = null, double width = 0) =>
        new(text, left, left + (width > 0 ? width : size * 0.5), baseline, size, font ?? Italic, "000000");

    [Fact]
    public void Scripts_go_with_their_letter_and_with_each_other()
    {
        // m con el subíndice H₂, = y x al cuadrado.
        Assert.Equal("m_{H_{2}}=x^{2}", FormulaReader.Read([At("m", 0, 100), At("H", 6, 101.7, 8), At("2", 10.5, 102.8, 6, Roman), At("=", 17, 100, font: Roman), At("x", 25, 100), At("2", 31, 96, 8, Roman)], []));
    }

    [Fact]
    public void A_bar_with_something_on_both_sides_is_a_fraction()
    {
        PdfGlyph[] glyphs = [At("η", 0, 100), At("=", 8, 100, font: Roman), At("a", 19, 92.6), At("+", 25, 92.6, font: Roman), At("b", 31, 92.6), At("c", 25, 107.4)];
        Assert.Equal("\\eta =\\frac{a+b}{c}", FormulaReader.Read(glyphs, [new PdfBox(18, 97, 38, 97.4)]));
        Assert.Null(FormulaReader.Read(glyphs, [])); // Sin la raya no se sabe qué es.
        Assert.Null(FormulaReader.Read(glyphs[..^1], [new PdfBox(18, 97, 38, 97.4)]));
    }

    [Fact]
    public void A_sum_has_its_limits_and_a_dot_its_letter()
    {
        Assert.Equal("\\dot{V}=\\sum_{k} I_{k}", FormulaReader.Read(
            [At("˙", 1.5, 97.2, font: Roman, width: 3), At("V", 0, 100, width: 6), At("=", 8, 100, font: Roman), At("∑\uFE02", 18, 90, 10, Large, 14), At("k", 23, 112.5, 8), At("I", 34, 100), At("k", 39.5, 101.7, 8)], []));
    }

    [Fact]
    public void A_root_covers_what_is_under_its_bar() =>
        Assert.Equal("\\sqrt{a+b}", FormulaReader.Read([At("√", 0, 91, font: Symbol, width: 9), At("a", 9.5, 100), At("+", 15.5, 100, font: Roman), At("b", 22, 100)], [new PdfBox(9, 90.6, 28, 91)]));

    [Fact]
    public void A_tall_bracket_over_several_rows_is_a_matrix()
    {
        static PdfGlyph Big(string text, double left, double top, double bottom) => At(text, left, top, font: Large) with { Ink = (top, bottom) };
        PdfGlyph[] cells = [At("a", 14, 93), At("b", 34, 93), At("c", 14, 107), At("d", 34, 107)];
        PdfGlyph[] pieces = [At("A", 0, 100, width: 6), Big("⎡", 8, 82, 97), Big("⎣", 8, 97, 112), .. cells, Big("⎤", 41, 82, 97), Big("⎦", 41, 97, 112)];
        Assert.Equal("A\\begin{bmatrix} a & b \\\\ c & d \\end{bmatrix}", FormulaReader.Read(SymbolJoiner.Join(pieces), [])?.Replace(" \\begin", "\\begin", StringComparison.Ordinal));

        // Una llave que no se cierra es una función a trozos.
        PdfGlyph[] cases = [At("f", 0, 100), At("=", 8, 100, font: Roman), Big("{", 16, 82, 112), .. cells.Select(c => c with { Left = c.Left + 14, Right = c.Right + 14 })];
        Assert.Equal("f=\\begin{cases} a & b \\\\ c & d \\end{cases}", FormulaReader.Read(SymbolJoiner.Join(cases), []));
    }

    [Fact]
    public void What_is_not_understood_is_not_read()
    {
        Assert.Null(FormulaReader.Read([At("x", 0, 100), At("\uE000", 6, 100)], [])); // Un símbolo sin nombre.
        Assert.Null(FormulaReader.Read([At("x", 0, 100), At("=", 6, 100, font: Roman), At("y", 0, 114), At("=", 6, 114, font: Roman)], [])); // Dos renglones.
        Assert.Null(FormulaReader.Read([At("⎛", 0, 90, font: Large), At("a", 8, 100), At("⎞", 14, 90, font: Large)], [])); // Una matriz.
        Assert.Null(FormulaReader.Read([At("(", 0, 90, font: Large), At("a", 8, 100)], [])); // Un paréntesis sin cerrar.
    }
}
