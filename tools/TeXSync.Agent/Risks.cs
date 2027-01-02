using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace TeXSync.Agent;

/// <summary>Lo que una propuesta trae y la persona debe mirar dos veces antes de aceptarla.</summary>
internal static partial class Risks
{
    public static ImmutableArray<string> Of(IReadOnlyList<Change> changes, int length)
    {
        var risks = ImmutableArray.CreateBuilder<string>();
        foreach (var (pattern, says) in new (Regex, string)[]
        {
            (Programs(), "Agrega una orden de LaTeX que puede ejecutar programas."),
            (Outside(), "Agrega un archivo de fuera de la carpeta del documento."),
            (Writes(), "Agrega una orden de LaTeX que escribe archivos."),
        })
        {
            // También con lo que rodea al cambio: una orden peligrosa se puede escribir a trozos.
            if (changes.Any(c => pattern.IsMatch(c.Before + c.New + c.After) && !pattern.IsMatch(c.Before + c.Old + c.After)))
            {
                risks.Add(says);
            }
        }

        var removed = changes.Sum(c => Math.Max(0, c.Old.Length - c.New.Length));
        if (removed > 200 && removed > length / 10)
        {
            risks.Add($"Quita el {100.0 * removed / length:0} % del documento.");
        }

        return risks.ToImmutable();
    }

    [GeneratedRegex(@"\\write18|\\ShellEscape|\\directlua|\\latelua|\\luaexec|\\input\s*\{?\s*""?\|")]
    private static partial Regex Programs();

    [GeneratedRegex(@"\\(?:input|include|includegraphics|lstinputlisting|verbatiminput|InputIfFileExists|openin\d*\s*=?)\s*(?:\[[^\]]*\])?\s*\{?\s*(?:/|~|[A-Za-z]:|[^}\s]*\.\.[\\/])")]
    private static partial Regex Outside();

    [GeneratedRegex(@"\\(?:immediate\s*)?openout|\\newwrite|\\begin\{filecontents")]
    private static partial Regex Writes();
}
