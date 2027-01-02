using TeXSync.Formats.Pdf;
using TeXSync.Pdfium;

namespace TeXSync.Tests;

/// <summary>Las fórmulas que van dentro de un renglón de texto; ante la duda, se quedan como texto.</summary>
public sealed class InlineFormulasTests
{
    private static readonly PdfFont Text = new("LMRoman10-Regular", false, false, false, true);
    private static readonly PdfFont Math = new("LMMathItalic10-Regular", false, true, false, true);
    private static readonly PdfFont Signs = new("LMMathSymbols10-Regular", false, false, false, true);

    /// <summary>
    /// Un renglón escrito letra a letra: entre «*» van las letras de las fórmulas, «_» baja la que sigue, un espacio separa palabras y
    /// «~» es el hueco que TeX deja a los lados de un signo o detrás de una función.
    /// </summary>
    private static Row Line(string written)
    {
        var (words, letters, x, isMath) = (new List<Word>(), new List<Letter>(), 0.0, false);
        for (var i = 0; i < written.Length; i++)
        {
            switch (written[i])
            {
                case '*':
                    isMath = !isMath;
                    break;
                case ' ' or '~':
                    x += written[i] == ' ' ? 3.6 : 1.8;
                    words.Add(new Word([.. letters]));
                    letters.Clear();
                    break;
                default:
                    var isLow = written[i] == '_';
                    var sign = written[isLow ? ++i : i];
                    var size = isLow ? 8 : 11;
                    letters.Add(new Letter(new PdfGlyph(sign.ToString(), x, x + (size * 0.5), isLow ? 101.7 : 100, size, !isMath ? Text : char.IsLetter(sign) || sign is ',' or '.' ? Math : Signs, "000000"), null));
                    x += size * 0.5;
                    break;
            }
        }

        return new Row([.. words, new Word([.. letters])]);
    }

    /// <summary>El renglón con cada fórmula entre signos de dólar.</summary>
    private static string Read(string written) =>
        string.Join(' ', InlineFormulas.Gather(Line(written)).Select(w => string.Concat(w.Letters.Select(l => l.Latex is { } latex ? $"${latex}$" : l.Glyph.Text))));

    [Theory]
    [InlineData("Sea *n* la longitud", "Sea $n$ la longitud")]
    [InlineData("cuesta *O*(*n*), o menos.", "cuesta $O(n)$, o menos.")]
    [InlineData("con *n*~=~13 pasos", "con $n=13$ pasos")]
    [InlineData("el valor *x_i* se suma", "el valor $x_{i}$ se suma")]
    [InlineData("tarda *O*(log~*n*) en total", "tarda $O(\\log n)$ en total")]
    [InlineData("el punto (*r,c*) gira", "el punto $(r,c)$ gira")]
    [InlineData("de 1*,*~*...,*~*n* no cambia", "de $1,\\ldots ,n$ no cambia")]
    public void A_formula_reaches_as_far_as_its_signs(string written, string read) => Assert.Equal(read, Read(written));

    [Theory]
    [InlineData("tarda poco (*n*) en total", "tarda poco ($n$) en total")]
    [InlineData("va (con *n*) en total", "va (con $n$) en total")]
    [InlineData("lo deja sin *x* alguna", "lo deja sin $x$ alguna")]
    [InlineData("son *a*, *b* y *c*.", "son $a$, $b$ y $c$.")]
    [InlineData("hay 3 *×* 3 casillas en 2026 (12)", "hay 3 × 3 casillas en 2026 (12)")]
    public void What_is_beside_a_formula_stays_as_text(string written, string read) => Assert.Equal(read, Read(written));

    /// <summary>Word pone las fórmulas con su letra: el ancho de un renglón se calcula con ella, y sus huecos no son espacios.</summary>
    [Fact]
    public void A_formula_is_as_wide_as_in_word()
    {
        var formula = InlineFormulas.Gather(Line("con *n*~=~13 pasos"))[1].Letters[0];
        var (whole, start) = formula.InWord!.Value;
        var written = (formula.Glyph.Right - formula.Glyph.Left) / 11;
        Assert.Equal(written + (0.747 - 0.5) + (2 * (0.554 - 0.5)), whole, 3); // El signo y las dos cifras; la «n» se da por igual.
        Assert.Equal(0.5, start, 3); // Word la puede partir en el «=».
    }
}
