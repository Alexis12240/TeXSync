using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>Una fórmula de la galería.</summary>
/// <param name="Shown">Cómo se enseña.</param>
/// <param name="Code">Lo que se escribe, con <c>|</c> donde queda el cursor.</param>
internal sealed record FormulaSample(string Name, string Shown, string Code)
{
    public FormulaSample(string name, string shown)
        : this(name, shown, shown)
    {
    }

    /// <summary>El código sin la marca del cursor.</summary>
    public string Plain => Code.Replace("|", string.Empty, StringComparison.Ordinal);

    public (string Before, string After) Split => Code.IndexOf('|', StringComparison.Ordinal) is >= 0 and var at ? (Code[..at], Code[(at + 1)..]) : (Code, string.Empty);

    /// <summary>Una plantilla con algo en sus huecos, para enseñarla.</summary>
    public static string Sample(string template) =>
        (template[0] is '^' or '_' ? "x" : string.Empty) + template.Replace("\\frac{}{}", "\\frac{a}{b}", StringComparison.Ordinal).Replace("{}", "{x}", StringComparison.Ordinal) + (template[^1] == ' ' ? "x" : string.Empty);

    /// <summary>Las piezas con las que se arma cualquier fórmula.</summary>
    public static FormulaSample[] Pieces { get; } =
    [
        new("Fracción", "\\frac{a}{b}", "\\frac{|}{}"),
        new("Exponente", "x^{n}", "^{|}"),
        new("Subíndice", "x_{i}", "_{|}"),
        new("Raíz cuadrada", "\\sqrt{x}", "\\sqrt{|}"),
        new("Raíz n-ésima", "\\sqrt[n]{x}", "\\sqrt[n]{|}"),
        new("Suma", "\\sum_{i=1}^{n} x_i", "\\sum_{i=1}^{n} |"),
        new("Producto", "\\prod_{i=1}^{n} x_i", "\\prod_{i=1}^{n} |"),
        new("Integral", "\\int_{a}^{b} f\\,dx", "\\int_{a}^{b} |\\,dx"),
        new("Límite", "\\lim_{x \\to 0} f", "\\lim_{x \\to 0} |"),
        new("Derivada", "\\frac{dy}{dx}", "\\frac{d|}{dx}"),
        new("Derivada parcial", "\\frac{\\partial f}{\\partial x}", "\\frac{\\partial |}{\\partial x}"),
        new("Vector", "\\vec{v}", "\\vec{|}"),
        new("Paréntesis que crecen", "\\left( \\frac{a}{b} \\right)", "\\left( | \\right)"),
        new("Matriz", "\\begin{pmatrix} a & b \\\\ c & d \\end{pmatrix}", "\\begin{pmatrix} | & b \\\\ c & d \\end{pmatrix}"),
        new("Casos", "f = \\begin{cases} a & x>0 \\\\ b & x \\le 0 \\end{cases}", "\\begin{cases} | & x > 0 \\\\ b & x \\le 0 \\end{cases}"),
        new("Seno", "\\sin\\theta", "\\sin |"),
    ];

    /// <summary>Fórmulas enteras, para partir de una y cambiarla.</summary>
    public static FormulaSample[] Whole { get; } =
    [
        new("Fórmula cuadrática", "x = \\frac{-b \\pm \\sqrt{b^2 - 4ac}}{2a}"),
        new("Teorema de Pitágoras", "a^2 + b^2 = c^2"),
        new("Serie de Taylor", "f(x) = \\sum_{n=0}^{\\infty} \\frac{f^{(n)}(a)}{n!}(x-a)^n"),
        new("Transformada de Laplace", "F(s) = \\int_{0}^{\\infty} f(t)\\,e^{-st}\\,dt"),
        new("Serie de Fourier", "f(t) = \\frac{a_0}{2} + \\sum_{n=1}^{\\infty} a_n \\cos n\\omega t"),
        new("Espacio de estados", "\\dot{x} = Ax + Bu"),
    ];

    /// <summary>Las dos secciones de la galería.</summary>
    public static void Fill(Gallery menu, Action<FormulaSample> piece, Action<FormulaSample> whole)
    {
        menu.Title("Piezas");
        menu.Tiles(6, Pieces.Select(p => new Choice(p.Name, Sketches.Formula(p.Shown, 78, 52), () => piece(p))), named: false);
        menu.Title("Fórmulas completas, para cambiarlas");
        menu.Tiles(2, Whole.Select(p => new Choice(p.Name, Sketches.Formula(p.Shown, 246, 56), () => whole(p))), named: false);
    }
}
