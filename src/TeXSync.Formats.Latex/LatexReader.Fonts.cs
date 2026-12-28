using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Con qué letra compone LaTeX el documento y cuánto mide en ella un texto.
internal sealed partial class LatexReader
{
    /// <summary>Paquetes que cambian la letra del texto, la de palo seco o la de máquina, por la de Office que mide lo mismo.</summary>
    private static (string? Roman, string? Sans, string? Mono) FontsOf(string package) => package switch
    {
        "times" or "newtxtext" or "tgtermes" or "txfonts" or "mathptmx" or "stix" or "stix2" => ("Times New Roman", package is "times" ? "Arial" : null, package is "times" ? "Courier New" : null),
        "palatino" or "mathpazo" or "newpxtext" or "tgpagella" or "pxfonts" => ("Palatino Linotype", null, null),
        "bookman" or "tgbonum" => ("Bookman Old Style", null, null),
        "newcent" or "tgschola" or "fouriernc" => ("Century Schoolbook", null, null),
        "carlito" => (null, "Calibri", null),
        "helvet" or "tgheros" or "uarial" or "arial" => (null, "Arial", null),
        "avant" or "tgadventor" => (null, "Century Gothic", null),
        "courier" or "tgcursor" or "couriers" => (null, null, "Courier New"),
        _ => default,
    };

    [GeneratedRegex(@"\\renewcommand\*?\s*\{?\s*\\familydefault\s*\}?\s*\{\s*\\(?<family>sf|tt)default\s*\}")]
    private static partial Regex DefaultFamily();

    /// <summary>
    /// Lo que no elige el documento es Latin Modern, que tiene el mismo dibujo que la letra de siempre de LaTeX (Computer Modern) y
    /// va dentro de TeXSync.
    /// </summary>
    private void ChooseFonts(int end)
    {
        if (_kind == DocumentKind.Presentation)
        {
            return; // La letra es la del tema.
        }

        _sansFont ??= "LM Sans 10";
        _monoFont ??= "LM Mono 10";
        _mainFont = DefaultFamily().Match(_s, 0, end) is { Success: true } family ? family.Groups["family"].Value == "sf" ? _sansFont : _monoFont
            : _mainFont ?? (_class is "IEEEtran" or "ieeeconf" ? "Times New Roman" : ModernRoman(_fontSize, bold: false));
    }

    /// <summary>La Latin Modern dibujada para un tamaño, que es la que usa LaTeX en él.</summary>
    private static string ModernRoman(double size, bool bold) => size switch
    {
        < 7.5 => "LM Roman 7",
        < 8.5 => "LM Roman 8",
        < 9.5 => "LM Roman 9",
        < 11.5 => "LM Roman 10",
        < 16 => "LM Roman 12",
        _ => bold ? "LM Roman 12" : "LM Roman 17",
    };

    /// <summary>La letra de un estilo con otro tamaño que el texto.</summary>
    private string? FontAt(double size, bool bold) => _mainFont?.StartsWith("LM Roman 1", StringComparison.Ordinal) == true ? ModernRoman(size, bold) : _mainFont;

    // Ancho de los caracteres del 32 al 126 en milésimas del tamaño, en Latin Modern.
    private static ReadOnlySpan<short> Regular =>
    [
        333, 278, 374, 833, 500, 833, 778, 278, 389, 389, 500, 778, 278, 333, 278, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 278, 278, 778, 778, 778, 472, 778, 750, 708, 722, 764, 681, 653, 785, 750, 361, 514,
        778, 625, 917, 750, 778, 681, 778, 736, 556, 722, 750, 750, 1028, 750, 750, 611, 278, 500, 278, 556, 750, 500, 500, 556, 444, 556, 444, 306, 500, 556, 278, 306, 528, 278, 833, 556, 500, 556, 528, 392, 394, 389, 556,
        528, 722, 528, 528, 444, 500, 278, 500, 556,
    ];

    private static ReadOnlySpan<short> Heavy =>
    [
        383, 350, 481, 958, 575, 958, 894, 319, 447, 447, 575, 894, 319, 383, 319, 575, 575, 575, 575, 575, 575, 575, 575, 575, 575, 575, 319, 319, 894, 894, 894, 543, 894, 869, 818, 831, 882, 756, 724, 904, 900, 436, 594,
        901, 692, 1092, 900, 864, 786, 864, 863, 639, 800, 885, 869, 1189, 869, 869, 703, 319, 575, 319, 556, 869, 575, 559, 639, 511, 639, 527, 351, 575, 639, 319, 351, 607, 319, 958, 639, 575, 639, 607, 474, 454, 447, 639,
        607, 831, 607, 607, 511, 575, 319, 575, 556,
    ];

    /// <summary>Ancho aproximado de un texto en una línea, en puntos; exacto con la letra de LaTeX.</summary>
    private double WidthOf(string text, double size, bool bold, string? font)
    {
        font ??= _mainFont;
        var modern = font?.StartsWith("LM Roman", StringComparison.Ordinal) != false;
        var factor = modern ? 1 : font!.Contains("Mono", StringComparison.Ordinal) || font.StartsWith("Courier", StringComparison.Ordinal) ? 1.25 : font == "Times New Roman" ? bold ? 0.87 : 0.93 : 1.04;
        var digit = modern || factor > 1.2 ? 0 : font == "Times New Roman" ? 500 : 556; // Fuera de la letra de LaTeX, las cifras no van en proporción a las letras.
        var (total, digits) = (0, 0);
        foreach (var letter in text.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (digit > 0 && char.IsAsciiDigit(letter))
            {
                digits += digit;
                continue;
            }

            total += letter is >= ' ' and <= '~' ? (bold ? Heavy : Regular)[letter - ' '] : letter == '\u00A0' ? 333 : char.IsBetween(letter, '\u0300', '\u036F') || letter is '\u00AD' ? 0 : letter == '\u2003' ? 1000 : letter is '\u2009' or '\u202F' ? 167 : 500;
        }

        return ((total * factor) + digits) * size / 1000;
    }

    /// <summary>Ancho del renglón más largo de un párrafo si nada lo cortara, en puntos.</summary>
    private double WidthOf(Paragraph paragraph)
    {
        double widest = 0, line = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var format = inline switch { TextRun run => run.Format, PreservedInline kept => kept.Format, _ => default };
            var size = format.Size ?? NormalSize;
            switch (inline)
            {
                case Image image:
                    line += image.Width.Points;
                    break;
                case Equation equation:
                    line += WidthOf(FormulaLetters(equation.Latex), size, false, "LM Roman 10") + (equation.Latex.Count(c => c is '=' or '+' or '<' or '>') * size * 0.5);
                    break;
                default:
                    var pieces = inline.PlainText.Split('\n');
                    for (var i = 0; i < pieces.Length; i++)
                    {
                        (widest, line) = i > 0 ? (Math.Max(widest, line), 0) : (widest, line);
                        line += WidthOf(pieces[i], size, format.Bold, format.Font) + (pieces[i].Length * (format.LetterSpacing ?? 0));
                    }

                    break;
            }
        }

        return Math.Max(widest, line);
    }

    /// <summary>Lo que se ve de una fórmula corta: un signo por cada orden, y sin llaves.</summary>
    private static string FormulaLetters(string latex) => FormulaNoise().Replace(FormulaCommand().Replace(latex, m => m.Value is "\\," or "\\;" or "\\!" or "\\:" or "\\text" or "\\mathrm" or "\\mathbf" or "\\left" or "\\right" ? string.Empty : "o"), string.Empty);

    [GeneratedRegex(@"\\(?:[a-zA-Z]+|.)")]
    private static partial Regex FormulaCommand();

    [GeneratedRegex(@"[{}\s_^]")]
    private static partial Regex FormulaNoise();
}
