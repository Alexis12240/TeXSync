using System.Text.RegularExpressions;

namespace TeXSync.Agent;

/// <summary>Una parte del documento: el preámbulo o una sección, con sus líneas desde 1.</summary>
/// <param name="Id">Su número en el índice: «0» es el preámbulo y «2.1», la primera subsección de la segunda sección.</param>
public sealed record Part(string Id, int Depth, string Title, int First, int Last, int Start, int End);

/// <summary>El índice de un código LaTeX y sus zonas que no son texto: comentarios y lo que se escribe tal cual.</summary>
public sealed partial class Outline
{
    private static readonly string[] Ranks = ["part", "chapter", "section", "subsection", "subsubsection", "paragraph", "subparagraph"];

    private readonly string _code;
    private readonly int[] _lines;
    private readonly List<(int Start, int End)> _quiet = [];

    public Outline(string code)
    {
        _code = code;
        _lines = [0, .. Enumerable.Range(0, code.Length).Where(i => code[i] == '\n').Select(i => i + 1)];
        FindQuiet();
        Parts = FindParts();
    }

    public IReadOnlyList<Part> Parts { get; }

    public int LineCount => _lines.Length;

    /// <summary>La línea, desde 1, de una posición.</summary>
    public int LineAt(int at)
    {
        var found = Array.BinarySearch(_lines, at);
        return found >= 0 ? found + 1 : ~found;
    }

    public int StartOf(int line) => _lines[Math.Clamp(line, 1, _lines.Length) - 1];

    /// <summary>El final de una línea, sin su salto.</summary>
    public int EndOf(int line)
    {
        var end = line >= _lines.Length ? _code.Length : _lines[line] - 1;
        return end > StartOf(line) && end <= _code.Length && _code[end - 1] == '\r' ? end - 1 : end;
    }

    /// <summary>¿Está en un comentario o en algo que se escribe tal cual?</summary>
    public bool IsQuiet(int at)
    {
        var (low, high) = (0, _quiet.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            (low, high) = _quiet[middle].End <= at ? (middle + 1, high) : (low, middle);
        }

        return low < _quiet.Count && _quiet[low].Start <= at;
    }

    /// <summary>Una parte por su número o por su título.</summary>
    public Part Find(string id)
    {
        var wanted = id.Trim();
        return Parts.FirstOrDefault(p => p.Id == wanted)
            ?? Parts.FirstOrDefault(p => string.Equals(p.Title, wanted, StringComparison.CurrentCultureIgnoreCase))
            ?? throw new AgentException($"No hay ninguna sección «{wanted}». Pide «ver» para saber cuáles hay.");
    }

    private void FindQuiet()
    {
        string? literal = null;
        var from = 0;
        for (var line = 1; line <= LineCount; line++)
        {
            var start = StartOf(line);
            var text = _code[start..EndOf(line)];
            if (literal is not null)
            {
                if (text.IndexOf($"\\end{{{literal}}}", StringComparison.Ordinal) is >= 0 and var close)
                {
                    _quiet.Add((from, start + close));
                    literal = null;
                }

                continue;
            }

            var comment = Comment().Match(text);
            var opens = Literals().Match(text);
            if (opens.Success && (!comment.Success || opens.Index < comment.Index) && !text.Contains($"\\end{{{opens.Groups["name"].Value}}}", StringComparison.Ordinal))
            {
                (literal, from) = (opens.Groups["name"].Value, start + opens.Index + opens.Length);
            }
            else if (comment.Success)
            {
                _quiet.Add((start + comment.Index + comment.Length - 1, EndOf(line)));
            }
        }

        if (literal is not null)
        {
            _quiet.Add((from, _code.Length));
        }
    }

    private List<Part> FindParts()
    {
        var headings = Headings().Matches(_code).Where(m => !IsQuiet(m.Index)).ToList();
        var body = _code.IndexOf("\\begin{document}", StringComparison.Ordinal);
        headings.RemoveAll(m => m.Index < body);
        var counters = new int[Ranks.Length];
        var top = headings.Count == 0 ? 0 : headings.Min(m => Array.IndexOf(Ranks, m.Groups["rank"].Value));
        var parts = new List<Part>();
        var first = headings.Count == 0 ? _code.Length : headings[0].Index;
        if (first > 0)
        {
            parts.Add(new Part("0", 0, body >= 0 ? "(preámbulo y portada)" : "(antes de la primera sección)", 1, LineAt(first - 1), 0, first));
        }

        for (var i = 0; i < headings.Count; i++)
        {
            var rank = Array.IndexOf(Ranks, headings[i].Groups["rank"].Value);
            counters[rank]++;
            Array.Clear(counters, rank + 1, counters.Length - rank - 1);
            var next = headings.Skip(i + 1).FirstOrDefault(m => Array.IndexOf(Ranks, m.Groups["rank"].Value) <= rank);
            var end = next?.Index ?? (_code.IndexOf("\\end{document}", headings[i].Index, StringComparison.Ordinal) is >= 0 and var close ? close : _code.Length);
            parts.Add(new Part(string.Join('.', counters[top..(rank + 1)]), rank - top, Title(headings[i]), LineAt(headings[i].Index), LineAt(Math.Max(headings[i].Index, end - 1)), headings[i].Index, end));
        }

        return parts;
    }

    private string Title(Match heading)
    {
        var (from, depth) = (heading.Index + heading.Length, 1);
        for (var i = from; i < _code.Length && i < from + 300; i++)
        {
            depth += _code[i] switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth == 0)
            {
                return Spaces().Replace(_code[from..i], " ").Trim();
            }
        }

        return "(sin cerrar)";
    }

    [GeneratedRegex(@"\\(?<rank>part|chapter|section|subsection|subsubsection|paragraph|subparagraph)\*?\s*(?:\[[^\]]*\])?\s*\{")]
    private static partial Regex Headings();

    [GeneratedRegex(@"(?<!\\)(?:\\\\)*%")]
    private static partial Regex Comment();

    [GeneratedRegex(@"\\begin\{(?<name>(?:[vV]erbatim|lstlisting|minted|comment|alltt|filecontents)\*?)\}")]
    private static partial Regex Literals();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
