using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Ecuación dentro de un párrafo, guardada en LaTeX: la representación común de todos los formatos
/// (ADR-0024). Para el cursor es un objeto, como una imagen, así que no tiene texto plano.
/// </summary>
/// <param name="Latex">Fórmula en LaTeX, sin delimitadores (<c>\frac{a}{b}</c>, no <c>$\frac{a}{b}$</c>).</param>
/// <param name="Display">
/// Verdadero si es una ecuación de bloque (<c>\[ … \]</c> en LaTeX, <c>m:oMathPara</c> en Word): ocupa su propia
/// línea, centrada, con fracciones y límites a tamaño completo.
/// </param>
public sealed record Equation(string Latex, bool Display = false) : Inline
{
    public override string PlainText => string.Empty;

    /// <summary>
    /// Número de cada renglón de una ecuación de bloque, al margen derecho; <c>null</c> en un renglón sin número. Vacío
    /// si no se numera. No forma parte de la huella: se calcula (<see cref="Fields.Update"/>).
    /// </summary>
    public ImmutableArray<EquationNumber?> Numbers { get; init; } = [];

    /// <summary>Aire encima y debajo de una de bloque, en puntos; <c>null</c> es el de Word. No forma parte de la huella.</summary>
    public double? Space { get; init; }

    /// <summary>Color del texto en el que está, en RGB hexadecimal; <c>null</c> es el normal. No forma parte de la huella.</summary>
    public string? Color { get; init; }

    protected override ulong ContentFingerprint => new Fnv64().Add("eq").Add(Latex).Add(Display).Value;

    /// <summary>Renglones de la ecuación, sin el entorno que la envuelve (<c>aligned</c>, <c>gathered</c>...).</summary>
    public IReadOnlyList<string> Rows()
    {
        const string begin = "\\begin{";
        if (Latex.StartsWith(begin, StringComparison.Ordinal) && Latex.IndexOf('}', StringComparison.Ordinal) is > 0 and var open)
        {
            var close = "\\end{" + Latex[begin.Length..open] + "}";
            if (Latex.IndexOf(close, StringComparison.Ordinal) == Latex.Length - close.Length)
            {
                return RowsOf(Latex[(open + 1)..^close.Length]);
            }
        }

        return RowsOf(Latex);
    }

    /// <summary>Renglones de una fórmula: los separa <c>\\\\</c> fuera de llaves y entornos.</summary>
    public static List<string> RowsOf(string latex)
    {
        ArgumentNullException.ThrowIfNull(latex);
        var rows = new List<string>();
        var (start, depth) = (0, 0);
        for (var at = 0; at < latex.Length;)
        {
            if (latex[at] != '\\')
            {
                depth += latex[at] switch { '{' => 1, '}' => -1, _ => 0 };
                at++;
                continue;
            }

            var from = at++;
            while (at < latex.Length && char.IsAsciiLetter(latex[at]))
            {
                at++;
            }

            at = at == from + 1 ? Math.Min(at + 1, latex.Length) : at;
            switch (latex[(from + 1)..at])
            {
                case "begin":
                    depth++;
                    break;
                case "end":
                    depth--;
                    break;
                case "\\" when depth == 0:
                    rows.Add(latex[start..from]);
                    start = at;
                    break;
            }
        }

        rows.Add(latex[start..]);
        return rows;
    }
}

/// <summary>Número de una ecuación, sin paréntesis.</summary>
/// <param name="Text">El número (<c>2.1</c>) o la marca que se le puso a mano.</param>
/// <param name="Label">Marcador con el que se cita; <c>null</c> si no tiene.</param>
public sealed record EquationNumber(string Text, string? Label = null)
{
    /// <summary>Sigue la numeración del documento; si no, es una marca puesta a mano (<c>\tag</c>).</summary>
    public bool Automatic { get; init; } = true;

    /// <summary>Nivel de título que antepone su número y reinicia la cuenta (1 = capítulo o sección); 0 si ninguno.</summary>
    public int Within { get; init; }

    /// <summary>Parte de un grupo que comparte número (<c>1a</c>, <c>1b</c>): 1 = a. 0 si no es de ninguno.</summary>
    public int Part { get; init; }

    /// <summary>Marcador del número del grupo, sin la letra; solo en su primera parte.</summary>
    public string? Group { get; init; }

    /// <summary>La letra de la parte, o nada.</summary>
    public string Letter => Part is >= 1 and <= 26 ? ((char)('a' + Part - 1)).ToString() : string.Empty;
}
