using TeXSync.Formats.OpenXml;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Ecuaciones de Word (OMML): lectura a LaTeX, escritura de vuelta y conservación de bytes (ADR-0024).</summary>
public sealed class EquationTests
{
    private const string Namespaces =
        "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
        "xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"";

    [Theory]
    [InlineData("<m:r><m:t>u(t)=</m:t></m:r><m:sSub><m:e><m:r><m:t>K</m:t></m:r></m:e><m:sub><m:r><m:t>p</m:t></m:r></m:sub></m:sSub><m:r><m:t>e(t)</m:t></m:r>",
        "u(t)=K_p e(t)")]
    [InlineData("<m:f><m:num><m:r><m:t>a+b</m:t></m:r></m:num><m:den><m:r><m:t>2</m:t></m:r></m:den></m:f>", "\\frac{a+b}{2}")]
    [InlineData("<m:sSup><m:e><m:r><m:t>x</m:t></m:r></m:e><m:sup><m:r><m:t>2</m:t></m:r></m:sup></m:sSup>", "x^2")]
    [InlineData("<m:sSubSup><m:e><m:r><m:t>x</m:t></m:r></m:e><m:sub><m:r><m:t>i</m:t></m:r></m:sub><m:sup><m:r><m:t>10</m:t></m:r></m:sup></m:sSubSup>", "x_i^{10}")]
    [InlineData("<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e><m:r><m:t>x</m:t></m:r></m:e></m:rad>", "\\sqrt{x}")]
    [InlineData("<m:rad><m:deg><m:r><m:t>3</m:t></m:r></m:deg><m:e><m:r><m:t>x</m:t></m:r></m:e></m:rad>", "\\sqrt[3]{x}")]
    [InlineData("<m:nary><m:naryPr><m:chr m:val=\"∑\"/></m:naryPr><m:sub><m:r><m:t>n=1</m:t></m:r></m:sub><m:sup><m:r><m:t>∞</m:t></m:r></m:sup><m:e><m:r><m:t>a</m:t></m:r></m:e></m:nary>",
        "\\sum_{n=1}^{\\infty}{a}")]
    [InlineData("<m:nary><m:sub><m:r><m:t>0</m:t></m:r></m:sub><m:sup><m:r><m:t>1</m:t></m:r></m:sup><m:e><m:r><m:t>f(x)dx</m:t></m:r></m:e></m:nary>", "\\int_0^1{f(x)dx}")]
    [InlineData("<m:d><m:e><m:r><m:t>a</m:t></m:r></m:e></m:d>", "(a)")]
    [InlineData("<m:d><m:dPr><m:begChr m:val=\"[\"/><m:endChr m:val=\"]\"/></m:dPr><m:e><m:m><m:mr><m:e><m:r><m:t>1</m:t></m:r></m:e><m:e><m:r><m:t>0</m:t></m:r></m:e></m:mr><m:mr><m:e><m:r><m:t>0</m:t></m:r></m:e><m:e><m:r><m:t>1</m:t></m:r></m:e></m:mr></m:m></m:e></m:d>",
        "\\begin{bmatrix} 1 & 0 \\\\ 0 & 1 \\end{bmatrix}")]
    [InlineData("<m:d><m:dPr><m:begChr m:val=\"{\"/><m:endChr m:val=\"\"/></m:dPr><m:e><m:eqArr><m:e><m:r><m:t>x&amp;x&gt;0</m:t></m:r></m:e><m:e><m:r><m:t>-x&amp;x≤0</m:t></m:r></m:e></m:eqArr></m:e></m:d>",
        "\\begin{cases} x & x>0 \\\\ -x & x\\le0 \\end{cases}")]
    [InlineData("<m:func><m:fName><m:r><m:rPr><m:sty m:val=\"p\"/></m:rPr><m:t>sin</m:t></m:r></m:fName><m:e><m:r><m:t>θ</m:t></m:r></m:e></m:func>", "\\sin{\\theta}")]
    [InlineData("<m:func><m:fName><m:limLow><m:e><m:r><m:rPr><m:sty m:val=\"p\"/></m:rPr><m:t>lim</m:t></m:r></m:e><m:lim><m:r><m:t>x→0</m:t></m:r></m:lim></m:limLow></m:fName><m:e><m:r><m:t>f</m:t></m:r></m:e></m:func>",
        "\\lim_{x\\rightarrow0}{f}")]
    [InlineData("<m:acc><m:accPr><m:chr m:val=\"⃗\"/></m:accPr><m:e><m:r><m:t>v</m:t></m:r></m:e></m:acc>", "\\vec{v}")]
    [InlineData("<m:bar><m:barPr><m:pos m:val=\"top\"/></m:barPr><m:e><m:r><m:t>z</m:t></m:r></m:e></m:bar>", "\\overline{z}")]
    [InlineData("<m:r><m:rPr><m:scr m:val=\"double-struck\"/></m:rPr><m:t>R</m:t></m:r><m:r><m:t>α·β</m:t></m:r>", "\\mathbb{R}\\alpha\\cdot\\beta")]
    [InlineData("<m:r><m:rPr><m:nor/></m:rPr><m:t>si x</m:t></m:r>", "\\text{si x}")]
    public void Word_equations_are_read_as_latex(string omml, string latex)
    {
        var equation = Assert.IsType<Equation>(Single(Load($"<m:oMath>{omml}</m:oMath>")));
        Assert.Equal(latex, equation.Latex);
        Assert.False(equation.Display);
    }

    [Fact]
    public void Display_equations_come_from_omath_para()
    {
        var equation = Assert.IsType<Equation>(Single(Load("<m:oMathPara><m:oMath><m:r><m:t>E=m</m:t></m:r><m:sSup><m:e><m:r><m:t>c</m:t></m:r></m:e><m:sup><m:r><m:t>2</m:t></m:r></m:sup></m:sSup></m:oMath></m:oMathPara>")));
        Assert.Equal("E=mc^2", equation.Latex);
        Assert.True(equation.Display);
    }

    [Fact]
    public void Unknown_math_structures_are_preserved_as_before()
    {
        Assert.IsType<PreservedInline>(Single(Load("<m:oMath><m:unknownThing><m:e/></m:unknownThing></m:oMath>")));
    }

    [Fact]
    public void Unchanged_equations_are_written_byte_for_byte()
    {
        var package = Package("<m:oMath><m:f><m:num><m:r><m:t>1</m:t></m:r></m:num><m:den><m:r><m:t>2</m:t></m:r></m:den></m:f></m:oMath>");
        var saved = Packages.Save(Packages.Load(package));
        Assert.Equal(Packages.DocumentXml(package), Packages.DocumentXml(saved));
    }

    private static readonly byte[] Base = TeXSync.Fidelity.CorpusGenerator.Features();

    [Theory]
    [InlineData("x = \\frac{-b \\pm \\sqrt{b^2 - 4ac}}{2a}", "x=\\frac{-b\\pm\\sqrt{b^2-4ac}}{2a}")]
    [InlineData("\\int_0^\\infty e^{-x^2}\\,dx", "\\int_0^{\\infty}{e^{-x^2}\\,dx}")]
    [InlineData("\\sum_{n=1}^{N} a_n + 1", "\\sum_{n=1}^N{a_n}+1")]
    [InlineData("\\sqrt[3]{x}", "\\sqrt[3]{x}")]
    [InlineData("\\left[ \\frac{a}{b} \\right]", "\\left[ \\frac{a}{b} \\right]")]
    [InlineData("\\begin{pmatrix} a & b \\\\ c & d \\end{pmatrix}", "\\begin{pmatrix} a & b \\\\ c & d \\end{pmatrix}")]
    [InlineData("f(x) = \\begin{cases} x^2 & x \\ge 0 \\\\ -x & x < 0 \\end{cases}", "f(x)=\\begin{cases} x^2 & x\\ge0 \\\\ -x & x<0 \\end{cases}")]
    [InlineData("\\begin{aligned} a &= b \\\\ c &= d \\end{aligned}", "\\begin{aligned} a & =b \\\\ c & =d \\end{aligned}")]
    [InlineData("\\sin(x) + \\lim_{x \\to 0} f", "\\sin{(x)}+\\lim_{x\\rightarrow0}{f}")]
    [InlineData("\\hat{x} + \\vec{v} + \\overline{z}", "\\hat{x}+\\vec{v}+\\overline{z}")]
    [InlineData("\\mathbb{R}^n \\subseteq \\mathcal{F}", "\\mathbb{R}^n\\subseteq\\mathcal{F}")]
    [InlineData("\\text{si } x > 0", "\\text{si }x>0")]
    [InlineData("\\underbrace{a+b}_{\\text{suma}}", "\\underbrace{a+b}_{\\text{suma}}")]
    [InlineData("\\binom{n}{k}", "\\left( \\genfrac{}{}{0pt}{}{n}{k} \\right)")]
    [InlineData("\\alpha\\beta\\gamma", "\\alpha\\beta\\gamma")]
    [InlineData("\\left\\lVert x \\right\\rVert \\le 1", "\\|x\\|\\le1")]
    [InlineData("\\lvert x\\rvert", "|x|")]
    [InlineData("\\left\\lbrace x \\right\\rbrace", "\\{x\\}")]
    [InlineData("\\operatorname*{arg\\,min}_{u} f", "\\underset u{\\mathrm{arg\\,min}}{f}")]
    [InlineData("\\operatorname{arg\\,min} f", "\\mathrm{arg\\,min}{f}")]
    [InlineData("\\foo{x}", "\\backslash foox")]
    public void Edited_equations_are_written_as_valid_omml_and_read_back(string latex, string expected)
    {
        var document = Load("<m:oMath><m:r><m:t>x</m:t></m:r></m:oMath>");
        var paragraph = Assert.IsType<Paragraph>(document.Blocks[0]);
        var edited = document.ReplaceBlock(0, paragraph.ReplaceInline(0, Assert.IsType<Equation>(paragraph.Inlines[0]) with { Latex = latex }));

        var bytes = Packages.Save(edited);

        Assert.Equal(0, Packages.SchemaErrors(bytes));
        Assert.Equal(expected, Assert.IsType<Equation>(Single(Packages.Load(bytes))).Latex);
    }

    /// <summary>El texto de dentro de una fórmula se compone como el de fuera, y vuelve a LaTeX sin cambiar lo que se ve.</summary>
    [Theory]
    [InlineData("\\text{~ms}", "\u00A0ms", "\\text{~ms}")]
    [InlineData("\\text{lunes -- martes}", "lunes – martes", "\\text{lunes -- martes}")]
    [InlineData("\\text{uno---dos -{}- tres}", "uno—dos -- tres", "\\text{uno---dos -{}- tres}")]
    [InlineData("\\text{``hola'' y `eso'}", "“hola” y ‘eso’", "\\text{``hola'' y `eso'}")]
    [InlineData("\\text{?`qu\\'e? a\\~no, ping\\\"{u}ino, \\'{\\i}ndice, \\'\\i, gar\\c con}", "¿qué? año, pingüino, índice, í, garçon", null)]
    [InlineData("\\text{5\\,\\% \\& \\_ \\$ \\# \\{z\\}}", "5\u2009% & _ $ # {z}", "\\text{5\\,\\% \\& \\_ \\$ \\# \\{z\\}}")]
    [InlineData("\\text{a   b\n  c % nota\n  d}", "a b c d", null)]
    [InlineData("\\text{20\\textdegree C, 5\\textmu{}m y m\\'as\\ldots{} fin}", "20°C, 5µm y más… fin", null)]
    [InlineData("\\textbf{muy \\emph{alto}}", "muy alto", null)]
    [InlineData("\\mbox{a~b}", "a\u00A0b", null)]
    [InlineData("\\text{\\textasciitilde{} y \\textbackslash{}n}", "~ y \\n", "\\text{\\textasciitilde{} y \\textbackslash{}n}")]
    public void Text_inside_an_equation_follows_the_rules_of_text(string latex, string seen, string? back)
    {
        var omml = OfficeMath.Write(new Equation(latex, false));

        Assert.Equal(seen, System.Xml.Linq.XElement.Parse(omml, System.Xml.Linq.LoadOptions.PreserveWhitespace).Value);
        Assert.Equal(omml, OfficeMath.Write(OfficeMath.Read(omml)!));
        if (back is not null)
        {
            Assert.Equal(back, OfficeMath.Read(omml)!.Latex);
        }
    }

    [Theory]
    [InlineData("\\text{si $x^2$ crece}")]
    [InlineData("\\text{si \\(x^2\\) crece}")]
    [InlineData("\\text{si \\ensuremath{x^2} crece}")]
    public void A_formula_inside_the_text_of_an_equation_is_still_a_formula(string latex) =>
        Assert.Equal("\\text{si }x^2\\text{ crece}", OfficeMath.Read(OfficeMath.Write(new Equation(latex, false)))!.Latex);

    [Fact]
    public void A_superscript_in_the_text_of_an_equation_stays_with_its_word() =>
        Assert.Equal("\\text{por }\\text{m}^{\\text{2}}\\text{ libre}", OfficeMath.Read(OfficeMath.Write(new Equation("\\text{por m\\textsuperscript{2} libre}", false)))!.Latex);

    /// <summary>Word no pone en su renglón una ecuación con texto en el mismo párrafo, y estira el renglón que la precede.</summary>
    [Fact]
    public void A_display_equation_inside_a_paragraph_goes_apart_in_Word()
    {
        var latex = TeXSync.Formats.Latex.LatexFile.Load(System.Text.Encoding.UTF8.GetBytes("""
            \documentclass{article}
            \begin{document}
            Queda así: \[ a=b \] donde sale.

            \begin{enumerate}
            \item Uno \[ c=d \] sigue.
            \end{enumerate}
            \end{document}
            """));
        using var file = new MemoryStream();
        TeXSync.Formats.Docx.DocxFile.Save(latex, file);
        file.Position = 0;
        var word = TeXSync.Formats.Docx.DocxFile.Load(file);
        var paragraphs = word.Blocks.OfType<Paragraph>().Where(p => p.Inlines.Length > 0).ToList();

        Assert.Equal(["Queda así:", "a=b", "donde sale.", "Uno", "c=d", "sigue."], paragraphs.Select(p => p.Inlines is [Equation equation] ? equation.Latex : p.PlainText));
        Assert.Equal(1, paragraphs.Count(p => word.Styles.ListOf(p) is not null));
        Assert.Equal(word.Styles.Resolve(paragraphs[3]).LeftIndent, word.Styles.Resolve(paragraphs[5]).LeftIndent);
        Assert.Equal(0, word.Styles.Resolve(paragraphs[2]).FirstLineIndent);
        Assert.True(word.Styles.KeepsBrokenLines); // Tampoco estira un renglón que acaba en un salto de línea.
    }

    [Fact]
    public void New_display_equations_are_written_as_omath_para()
    {
        var document = Load("<m:r><m:t>texto</m:t></m:r>");
        var paragraph = Assert.IsType<Paragraph>(document.Blocks[0]);
        var edited = document.ReplaceBlock(0, paragraph with { Inlines = [new Equation("E = mc^2", Display: true)] });

        var bytes = Packages.Save(edited);

        Assert.Equal(0, Packages.SchemaErrors(bytes));
        Assert.Contains("<m:oMathPara", Packages.DocumentXml(bytes), StringComparison.Ordinal);
        var equation = Assert.IsType<Equation>(Single(Packages.Load(bytes)));
        Assert.Equal(("E=mc^2", true), (equation.Latex, equation.Display));
    }

    private static Inline Single(Document document) => Assert.Single(Assert.IsType<Paragraph>(Assert.Single(document.Blocks)).Inlines);

    private static Document Load(string paragraphContent) => Packages.Load(Package(paragraphContent));

    private static byte[] Package(string paragraphContent)
    {
        return Packages.WithDocumentXml(Base,
            $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Namespaces}><w:body><w:p>{paragraphContent}</w:p><w:sectPr/></w:body></w:document>");
    }
}
