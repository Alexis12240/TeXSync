using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Ecuaciones de Office (OMML) para quien no escribe un archivo de Office: el portapapeles. El HTML y el RTF de Word las llevan con
/// sus mismos elementos, así que esos formatos solo cambian cómo se escriben.
/// </summary>
public static class OfficeMath
{
    /// <summary>El <c>m:oMath</c> de la ecuación, o su <c>m:oMathPara</c> si es de bloque, con sus números escritos.</summary>
    public static string Write(Equation equation)
    {
        ArgumentNullException.ThrowIfNull(equation);
        return equation.Numbers.IsEmpty || !equation.Display
            ? LatexToOmml.Convert(equation.Latex, equation.Display, equation.Side)
            : LatexToOmml.Convert(equation.Latex, [.. equation.Numbers.Select(n => n is null ? null : Number(n.Text))]);
    }

    /// <summary>La ecuación de un <c>m:oMath</c> o un <c>m:oMathPara</c>; <c>null</c> si tiene algo que aún no se traduce.</summary>
    public static Equation? Read(string omml)
    {
        try
        {
            var math = XElement.Parse(omml, LoadOptions.PreserveWhitespace);
            var numbers = OmmlToLatex.TakeNumbers(math);
            return OmmlToLatex.Convert(math) is { Length: > 0 } latex ? new Equation(latex, math.Name.LocalName == "oMathPara") { Numbers = numbers, Side = OmmlToLatex.SideOf(math) } : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static string Number(string text) =>
        $"<m:r xmlns:m=\"{OmmlToLatex.MathNamespace}\"><m:rPr><m:sty m:val=\"p\"/></m:rPr><m:t>{Escape.Text(text)}</m:t></m:r>";
}
