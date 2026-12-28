using TeXSync.Formats.OpenXml;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Las fórmulas con órdenes de paquetes se ven como fórmulas, y no como código en rojo (ADR-0024).</summary>
public sealed class LatexPackagesTests
{
    [Theory]
    [InlineData(@"\symbf{x}\upalpha x", @"\mathbf{x}\mathrm{\alpha} x")]
    [InlineData(@"\abs*{\norm{a}}", @"\left|\left\|a\right\|\right|")]
    [InlineData(@"\dv{f}{t}+\dv[2]{x}", @"\frac{\mathrm{d}f}{\mathrm{d}t}+\frac{\mathrm{d}^{2}}{\mathrm{d}x^{2}}")]
    [InlineData(@"\pdv{f}{x}{y}", @"\frac{\partial^{2}f}{\partial x\,\partial y}")]
    [InlineData(@"\qty(\frac{1}{(2)}+(a))", @"\left(\frac{1}{(2)}+(a)\right)")]
    [InlineData(@"\SI{9.81}{\meter\per\second\squared}", @"9.81\,\mathrm{m\,s^{-2}}")]
    [InlineData(@"\qty{12345,6}{kN.m}", @"12\,345{,}6\,\mathrm{kN\,m}")]
    [InlineData(@"\num{-1.2e-3}", @"-1.2\times 10^{-3}")]
    [InlineData(@"\num{5+-0.1}", @"5\pm 0.1")]
    [InlineData(@"\SI{50}{\percent}", @"50\,\%")]
    [InlineData(@"\ang{45;30;}", @"45^{\circ}30'")]
    [InlineData(@"\gls{pid}", @"\text{pid}")]
    [InlineData(@"\begin{eqnarray*}a&=&b\end{eqnarray*}", @"\begin{array}{rcl}a&=&b\end{array}")]
    [InlineData(@"\begin{IEEEeqnarray}{rCl}a&=&b\end{IEEEeqnarray}", @"\begin{array}{rcl}a&=&b\end{array}")]
    public void Commands_of_common_packages_become_the_usual_ones(string latex, string expected) => Assert.Equal(expected, LatexPackages.Expand(latex));

    [Theory]
    [InlineData(@"\frac{a}{b}+\sqrt[3]{x}\\ \text{si }x>0")]
    [InlineData(@"\text{\gls{pid} tal cual}")]
    [InlineData(@"\abs")]
    [InlineData(@"\SI{3")]
    [InlineData(@"\begin")]
    [InlineData(@"\qty(a")]
    [InlineData(@"x\")]
    public void The_rest_and_what_is_half_written_stay_the_same(string latex) => Assert.Equal(latex, LatexPackages.Expand(latex));

    [Theory]
    [InlineData(@"\SI{25}{\celsius}+\pdv{f}{x}+\uppi")]
    [InlineData(@"a &= b\\ c &= \dif x")]
    [InlineData(@"\begin{multline}a+b\\+c\end{multline}")]
    public void They_are_drawn_as_a_formula(string latex) => Assert.Null(Formula.For(latex, display: true).Error);

    [Fact]
    public void Only_an_unknown_command_is_shown_in_red()
    {
        var formula = Formula.For(@"\frac{\rarisima{a}}{b}+\otra", display: true);
        Assert.Contains("\\rarisima", formula.Error, StringComparison.Ordinal);

        // Con su raya y sus dos alturas: si todo fuera código, tendría la altura de un renglón.
        Assert.True(formula.Measure(10).Size.Height > 15);
    }

    [Fact]
    public void Word_gets_them_as_an_equation_too()
    {
        var omml = LatexToOmml.Convert(@"v=\SI{3}{\meter\per\second}+\dv{f}{t}", display: false);
        Assert.DoesNotContain("\\", omml, StringComparison.Ordinal);
        Assert.Contains("<m:f>", omml, StringComparison.Ordinal);
        Assert.Contains("<m:sSup>", omml, StringComparison.Ordinal);
    }
}
