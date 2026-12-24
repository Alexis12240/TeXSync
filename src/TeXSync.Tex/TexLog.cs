using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TeXSync.Tex;

/// <summary>Algo que dijo LaTeX al compilar, contado para quien escribe.</summary>
/// <param name="IsError">Si no, compila igual.</param>
/// <param name="Line">La línea del código, desde 1.</param>
/// <param name="Near">La orden de esa línea que lo causa o el archivo que falta, que se pidió ahí o antes; vacío si no se sabe.</param>
/// <param name="File">El archivo donde está, si no es el principal.</param>
public sealed record TexIssue(bool IsError, int Line, string Near, string Title, string Reason, string? File = null);

/// <summary>Lee el registro de LaTeX.</summary>
public static partial class TexLog
{
    /// <summary>Puntos que puede salirse una línea del margen sin que se note.</summary>
    private const double Unnoticed = 5;

    /// <summary>
    /// Los mensajes más comunes. Entre paréntesis, lo que cambia; en el texto va como <c>{0}</c>. <c>{near}</c> es la última
    /// orden que LaTeX había leído.
    /// </summary>
    private static readonly (Regex Message, string Title, string Reason)[] Known =
    [
        (Regex(@"^Undefined control sequence"), "La orden «{near}» no existe", "Revisa cómo está escrita, o si falta el paquete que la trae."),
        (Regex(@"^LaTeX Error: Environment (\S+) undefined"), "El entorno «{0}» no existe", "Revisa cómo está escrito, o si falta el paquete que lo trae."),
        (Regex(@"^LaTeX Error: \\begin\{(.+?)\} on input line (\d+) ended by \\end\{(.+?)\}"), "Se abrió «{0}» y se cierra «{2}»", "Se abrió en la línea {1}. El inicio y el final deben llamarse igual."),
        (Regex(@"^LaTeX Error: File [`'](.+?)' not found"), "No se encuentra «{0}»", "Si es tuyo, tiene que estar en la carpeta del documento. Si es de un paquete, no está instalado."),
        (Regex(@"^LaTeX Error: Missing \\begin\{document\}"), "Hay texto antes de \\begin{{document}}", "En el preámbulo solo van paquetes y definiciones."),
        (Regex(@"^LaTeX Error: Can be used only in preamble"), "Esta orden va antes de \\begin{{document}}", "Muévela al preámbulo."),
        (Regex(@"^LaTeX Error: Command (\S+) already defined"), "«{0}» ya existe", "Usa otro nombre, o \\renewcommand si quieres cambiarla."),
        (Regex(@"^LaTeX Error: Option clash for package (\S+?)\."), "«{0}» se carga dos veces con opciones distintas", "Deja un solo \\usepackage con todas las opciones."),
        (Regex(@"^LaTeX Error: Unicode character (.+?) \(U\+(\w+)\)"), "LaTeX no sabe escribir «{0}»", "Compila con XeLaTeX (pon «% !TeX program = xelatex» en la primera línea) o usa su orden."),
        (Regex(@"^LaTeX Error: Something's wrong--perhaps a missing \\item"), "Falta un \\item", "Dentro de una lista, todo el texto va después de un \\item."),
        (Regex(@"^LaTeX Error: Lonely \\item"), "\\item fuera de una lista", "Va dentro de itemize o enumerate."),
        (Regex(@"^LaTeX Error: There's no line here to end"), "Aquí no hay línea que cortar", "Quita «\\\\» o deja una línea en blanco en su lugar."),
        (Regex(@"^LaTeX Error: Too many unprocessed floats"), "Demasiadas figuras seguidas", "Pon \\clearpage entre algunas."),
        (Regex(@"^LaTeX Error: \\caption outside float"), "\\caption fuera de una figura o tabla", "Va dentro de figure o table."),
        (Regex(@"^LaTeX Error: Not in outer par mode"), "Una figura dentro de algo que no la admite", "Sácala de la tabla, la caja o la nota donde está."),
        (Regex(@"^LaTeX Error: Unknown option [`'](.+?)' for package [`'](.+?)'"), "«{1}» no tiene la opción «{0}»", "Quítala o revisa cómo se escribe."),
        (Regex(@"^LaTeX Error: Undefined color [`'](.+?)'"), "El color «{0}» no existe", "Defínelo con \\definecolor o usa uno conocido."),
        (Regex(@"^Missing \$ inserted"), "Falta un «$»", "Hay algo de fórmula fuera de una, o una fórmula sin cerrar."),
        (Regex(@"^Missing \} inserted"), "Falta una «}}»", "Algo se abrió con «{{» y no se cerró."),
        (Regex(@"^Missing \{ inserted"), "Falta una «{{»", "La orden anterior espera algo entre llaves."),
        (Regex(@"^Too many \}'s|^Extra \}, or forgotten"), "Sobra una «}}»", "No hay ninguna «{{» abierta que cerrar, o falta cerrar antes una fórmula."),
        (Regex(@"^Paragraph ended before (\S+) was complete"), "A «{0}» le falta su «}}»", "Llegó una línea en blanco antes de cerrarla."),
        (Regex(@"^File ended while scanning use of (\S+?)\.?$"), "A «{0}» le falta su «}}»", "Se acabó el archivo sin cerrarla."),
        (Regex(@"^Misplaced alignment tab character &"), "«&» fuera de una tabla", "Para escribir el signo, usa «\\&»."),
        (Regex(@"^Extra alignment tab has been changed"), "Esta fila tiene más columnas que la tabla", "Agrega una columna en \\begin{{tabular}} o quita un «&»."),
        (Regex(@"^Misplaced \\noalign"), "Una raya de tabla fuera de su sitio", "\\hline va después de «\\\\»."),
        (Regex(@"^Double (super|sub)script"), "Dos exponentes o subíndices seguidos", "Agrúpalos con llaves, como en x^{{a^b}}."),
        (Regex(@"^Missing number, treated as zero"), "Falta un número", "La orden anterior espera una cantidad."),
        (Regex(@"^Illegal unit of measure"), "Falta la unidad de una medida", "Escribe pt, cm, mm, em… después del número."),
        (Regex(@"^Missing delimiter"), "Falta un paréntesis después de \\left o \\right", "Si no quieres ninguno, escribe un punto: \\right."),
        (Regex(@"^Illegal parameter number"), "Un «#» en mal sitio", "Para escribir el signo, usa «\\#»."),
        (Regex(@"^You can't use `macro parameter character #'"), "Un «#» en mal sitio", "Para escribir el signo, usa «\\#»."),
        (Regex(@"^Dimension too large"), "Una medida demasiado grande", "Revisa los números de esta línea y de las figuras que trae."),
        (Regex(@"^Package pgfkeys Error: I do not know the key '(.+?)'"), "El dibujo usa la opción «{0}», que no existe", "Revisa cómo está escrita, o si falta su \\usetikzlibrary."),
        (Regex(@"^Package babel Error: Unknown option [`'](.+?)'"), "Falta el idioma «{0}» de babel", "Revisa su nombre en \\usepackage[...]{{babel}}."),
        (Regex(@"^Package fontspec Error: The font ""(.+?)"" cannot be found"), "La letra «{0}» no está en este equipo", "Instálala o elige otra."),
    ];

    /// <param name="log">El registro entero.</param>
    /// <param name="name">El archivo principal, sin extensión.</param>
    public static ImmutableArray<TexIssue> Read(string log, string name)
    {
        ArgumentNullException.ThrowIfNull(log);
        var lines = log.ReplaceLineEndings("\n").Split('\n');
        var issues = ImmutableArray.CreateBuilder<TexIssue>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (Error().Match(lines[i]) is { Success: true } error)
            {
                var message = error.Groups["message"].Value;
                if (message.TrimStart().StartsWith("==>", StringComparison.Ordinal) || message.StartsWith("Emergency stop", StringComparison.Ordinal))
                {
                    continue; // Es la consecuencia de otro, que ya salió.
                }

                var (line, near) = Context(lines, i + 1);
                if (!error.Groups["file"].Success)
                {
                    issues.Add(Tell(message, near) with { Line = Math.Max(line, 1) });
                    continue;
                }

                var file = error.Groups["file"].Value;
                var isMain = Path.GetFileNameWithoutExtension(file).Equals(name, StringComparison.OrdinalIgnoreCase);
                var number = isMain || line == 0 ? int.Parse(error.Groups["line"].Value, CultureInfo.InvariantCulture) : line;
                issues.Add(Tell(message, near) with { Line = number, File = isMain ? null : Path.GetFileName(file) });
            }
            else if (Overfull().Match(lines[i]) is { Success: true } wide && double.Parse(wide.Groups["points"].Value, CultureInfo.InvariantCulture) is > Unnoticed and var points)
            {
                issues.Add(new(false, int.Parse(wide.Groups["line"].Value, CultureInfo.InvariantCulture), string.Empty, "Se sale del margen", $"Unos {points / 28.45:0.0} cm. Suele ser una palabra larga, una fórmula, una tabla o una imagen."));
            }
        }

        // Uno mal cerrado repite el mismo aviso muchas veces.
        return [.. issues.DistinctBy(i => (i.Line, i.Title, i.File))];
    }

    private static TexIssue Tell(string message, string near)
    {
        foreach (var (pattern, title, reason) in Known)
        {
            if (pattern.Match(message) is { Success: true } match)
            {
                object[] parts = [.. match.Groups.Values.Skip(1).Select(g => g.Value), string.Empty, string.Empty, string.Empty];
                var isCommand = title.Contains("{near}", StringComparison.Ordinal);
                var file = message.StartsWith("LaTeX Error: File", StringComparison.Ordinal) ? Path.GetFileNameWithoutExtension(match.Groups[1].Value) : string.Empty;
                return new(true, 0, isCommand ? near : file, Fill(title), Fill(reason));

                string Fill(string text) => string.Format(CultureInfo.InvariantCulture, text.Replace("{near}", near.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), StringComparison.Ordinal), parts);
            }
        }

        return new(true, 0, string.Empty, "LaTeX se detuvo aquí", message);
    }

    /// <summary>
    /// Tras el mensaje, LaTeX enseña por dónde iba: <c>l.12 texto \orden</c>. Lo último de esa línea es lo que no entendió.
    /// </summary>
    private static (int Line, string Near) Context(string[] lines, int from)
    {
        for (var i = from; i < Math.Min(lines.Length, from + 14); i++)
        {
            if (Where().Match(lines[i]) is { Success: true } where)
            {
                return (int.Parse(where.Groups["line"].Value, CultureInfo.InvariantCulture), LastCommand().Match(where.Groups["text"].Value).Value);
            }
        }

        return (0, string.Empty);
    }

    private static Regex Regex(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    /// <summary>Con el archivo y la línea delante o, si a LaTeX le falta un archivo, solo con <c>!</c>.</summary>
    [GeneratedRegex(@"^(?:(?<file>(?:[A-Za-z]:)?[^:\n]+\.\w+):(?<line>\d+):|!) (?<message>.+)$")]
    private static partial Regex Error();

    [GeneratedRegex(@"^l\.(?<line>\d+) ?(?<text>.*)$")]
    private static partial Regex Where();

    [GeneratedRegex(@"\\(?:[A-Za-z@]+|.)\s*$")]
    private static partial Regex LastCommand();

    [GeneratedRegex(@"^Overfull \\hbox \((?<points>[\d.]+)pt too wide\) .*?at lines? (?<line>\d+)")]
    private static partial Regex Overfull();
}
