using System.Text.RegularExpressions;

namespace TeXSync.App;

/// <summary>
/// La jerarquía de un código LaTeX: en qué secciones y entornos está cada línea, y qué trozos los abren y los cierran. El
/// nivel es lo hondo que se está: la sección es el 0, su subsección el 1 y una lista dentro de ella, el 2. Lo que se escribe
/// tal cual y los comentarios no cuentan.
/// </summary>
internal sealed partial class CodeOutline
{
    private static readonly string[] Ranks = ["part", "chapter", "section", "subsection", "subsubsection", "paragraph", "subparagraph"];

    /// <summary>Un trozo que abre o cierra un nivel; el de una sección incluye su título.</summary>
    public readonly record struct Mark(int Start, int Length, int Level, bool IsHeading);

    /// <summary>En el orden del código.</summary>
    public required CodeMarks Marks { get; init; }

    /// <summary>Cuántos niveles rodean cada línea, con el que se abre en ella.</summary>
    public required IReadOnlyList<int> Depths { get; init; }

    /// <summary>Cuántos de esos niveles son entornos.</summary>
    public required IReadOnlyList<int> Environments { get; init; }

    /// <summary>De cuántos espacios es la sangría: la de la primera línea que la tiene.</summary>
    public required int IndentUnit { get; init; }

    /// <summary>El entorno más interior que rodea una línea: su primera y última líneas de dentro, y qué entorno es, contando desde fuera.</summary>
    public (int First, int Last, int Environment) Around(int line)
    {
        var inside = Environments.ElementAtOrDefault(line);
        if (inside == 0)
        {
            return (0, -1, -1);
        }

        var (first, last) = (line, line);
        while (first > 0 && Environments[first - 1] >= inside)
        {
            first--;
        }

        while (last < Environments.Count - 1 && Environments[last + 1] >= inside)
        {
            last++;
        }

        return (first, last, inside - 1);
    }

    public static CodeOutline Of(string code)
    {
        var marks = new List<Mark>();
        var depths = new List<int>();
        var inner = new List<int>();
        var unit = 0;
        var headings = new List<int>();
        var environments = new Stack<string>();
        string? literal = null;
        var start = 0;
        while (start <= code.Length)
        {
            var end = code.IndexOf('\n', start);
            end = end < 0 ? code.Length : end;
            var line = code[start..end];
            var deepest = headings.Count + environments.Count;
            var open = environments.Count;
            if (unit == 0 && environments.Count > 0 && line.TrimStart(' ').Length is > 0 and var length && length < line.Length)
            {
                unit = Math.Clamp(line.Length - length, 1, 8);
            }

            if (literal is null)
            {
                var comment = Comment().Match(line);
                var written = comment.Success ? line[..comment.Index] : line;
                foreach (Match match in Token().Matches(written))
                {
                    var name = match.Groups["env"].Value;
                    if (match.Groups["head"].Success)
                    {
                        // Un título dentro de un entorno (en una diapositiva, por ejemplo) no abre una parte del documento.
                        if (environments.Count > 0)
                        {
                            continue;
                        }

                        var rank = Array.IndexOf(Ranks, match.Groups["head"].Value);
                        headings.RemoveAll(r => r >= rank);
                        marks.Add(new Mark(start + match.Index, TitleEnd(written, match.Index + match.Length) - match.Index, headings.Count, IsHeading: true));
                        headings.Add(rank);
                        deepest = headings.Count;
                    }
                    else if (name == "document")
                    {
                        headings.Clear();
                        environments.Clear();
                        deepest = 0;
                    }
                    else if (match.Groups["open"].Success)
                    {
                        marks.Add(new Mark(start + match.Index, match.Length, headings.Count + environments.Count, IsHeading: false));
                        environments.Push(name);
                        open = Math.Max(open, environments.Count);
                        deepest = Math.Max(deepest, headings.Count + environments.Count);
                        if (Literal().IsMatch(name) && !written.Contains($"\\end{{{name}}}", StringComparison.Ordinal))
                        {
                            literal = name;
                            break;
                        }
                    }
                    else if (environments.Contains(name))
                    {
                        // Si falta algún \end por el camino, se cierran también los que quedaron abiertos.
                        while (environments.Pop() != name)
                        {
                        }

                        marks.Add(new Mark(start + match.Index, match.Length, headings.Count + environments.Count, IsHeading: false));
                    }
                }
            }
            else if (line.Contains($"\\end{{{literal}}}", StringComparison.Ordinal))
            {
                environments.Pop();
                marks.Add(new Mark(start + line.IndexOf($"\\end{{{literal}}}", StringComparison.Ordinal), literal.Length + 6, headings.Count + environments.Count, IsHeading: false));
                literal = null;
            }

            depths.Add(deepest);
            inner.Add(open);
            start = end + 1;
        }

        return new CodeOutline { Marks = new CodeMarks(marks), Depths = depths, Environments = inner, IndentUnit = unit == 0 ? 2 : unit };
    }

    /// <summary>Dónde acaba el título que empieza en <paramref name="at"/>, si acaba en la misma línea.</summary>
    private static int TitleEnd(string line, int at)
    {
        var depth = 0;
        for (var i = at; i < line.Length; i++)
        {
            switch (line[i])
            {
                case '\\':
                    i++;
                    break;
                case '{' or '[':
                    depth++;
                    break;
                case ']' when --depth == 0 && i + 1 < line.Length && line[i + 1] == '{':
                    break;
                case '}' or ']' when depth == 0 || (line[i] == '}' && --depth <= 0):
                    return i + 1;
            }
        }

        return line.TrimEnd().Length < at ? at : line.TrimEnd().Length;
    }

    [GeneratedRegex(@"\\(?:(?<head>part|chapter|section|subsection|subsubsection|paragraph|subparagraph)\*?(?=\s*[\[{])|(?<open>begin)\{(?<env>[^}]*)\}|end\{(?<env>[^}]*)\})")]
    private static partial Regex Token();

    [GeneratedRegex(@"(?<!\\)(?:\\\\)*%")]
    private static partial Regex Comment();

    /// <summary>Los entornos cuyo contenido se escribe tal cual.</summary>
    [GeneratedRegex(@"^(?:[vV]erbatim|lstlisting|minted|comment|alltt|filecontents)\*?$")]
    public static partial Regex Literal();
}

/// <summary>Los trozos de color, para encontrar deprisa los de una línea.</summary>
internal sealed class CodeMarks(List<CodeOutline.Mark> marks)
{
    public IReadOnlyList<CodeOutline.Mark> All => marks;

    /// <summary>Los que empiezan entre dos posiciones del código.</summary>
    public IEnumerable<CodeOutline.Mark> Between(int start, int end)
    {
        var (low, high) = (0, marks.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            (low, high) = marks[middle].Start < start ? (middle + 1, high) : (low, middle);
        }

        for (; low < marks.Count && marks[low].Start < end; low++)
        {
            yield return marks[low];
        }
    }
}
