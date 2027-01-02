using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Markdown;

/// <summary>Lee los bloques por líneas: cada lista o cita quita su margen y vuelve a leer lo de dentro.</summary>
internal sealed partial class MarkdownReader(Func<string, MarkdownPicture?>? picture)
{
    public const string CodeFont = "Courier New";

    /// <summary>Más hondo se lee como texto: un archivo hecho a propósito no puede agotar la pila.</summary>
    private const int Deepest = 32;

    private readonly Dictionary<string, string> _targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _notes = new(StringComparer.OrdinalIgnoreCase);
    private ImmutableDictionary<int, ListDefinition> _lists = ImmutableDictionary<int, ListDefinition>.Empty;
    private ResourceSet _resources = ResourceSet.Empty;

    private readonly record struct Scope(int Depth, int Level, bool Quoted);

    public Clipping Read(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Replace('\0', '\uFFFD').Split('\n').Select(Untabbed).ToList();
        if (lines.Count > 1 && lines[0].TrimEnd() == "---" && lines.FindIndex(1, l => l.TrimEnd() is "---" or "...") is var end and > 0
            && lines.Skip(1).Take(end - 1).All(l => l.Trim().Length == 0 || l[0] is ' ' or '#' or '-' || l.Contains(':', StringComparison.Ordinal)))
        {
            lines.RemoveRange(0, end + 1); // Los datos que ponen otros programas al principio.
        }

        var blocks = Blocks(Definitions(lines), new Scope(0, 0, false));
        return new Clipping([.. blocks])
        {
            Styles = StyleSheet.Empty with { Paragraphs = StyleSheet.Headings, Lists = _lists },
            Resources = _resources,
        };
    }

    private static string Untabbed(string line)
    {
        var indent = 0;
        var at = 0;
        for (; at < line.Length && line[at] is ' ' or '\t'; at++)
        {
            indent += line[at] == '\t' ? 4 - (indent % 4) : 1;
        }

        return at == indent ? line : new string(' ', indent) + line[at..];
    }

    /// <summary>Aparta las definiciones de vínculos y de notas, que pueden ir después de usarse.</summary>
    private List<string> Definitions(List<string> lines)
    {
        var rest = new List<string>();
        string? fence = null;
        for (var i = 0; i < lines.Count; i++)
        {
            if (Fence().Match(lines[i]) is { Success: true } mark && (fence is null || Closes(lines[i], fence)))
            {
                fence = fence is null ? mark.Groups[2].Value : null;
            }

            if (fence is not null || Definition().Match(lines[i]) is not { Success: true } found)
            {
                rest.Add(lines[i]);
                continue;
            }

            var (name, value) = (found.Groups[1].Value.Trim(), found.Groups[2].Value.Trim());
            if (name.StartsWith('^'))
            {
                while (i + 1 < lines.Count && Indent(lines[i + 1]) >= 2 && lines[i + 1].Trim().Length > 0)
                {
                    value += "\n" + lines[++i].Trim();
                }

                _notes.TryAdd(name[1..], value);
            }
            else
            {
                _targets.TryAdd(name, Target(value));
            }
        }

        return rest;
    }

    /// <summary>La dirección, sin sus <c>&lt;&gt;</c> ni el título que la sigue.</summary>
    private static string Target(string text)
    {
        text = text.Trim();
        if (text.StartsWith('<') && text.IndexOf('>', StringComparison.Ordinal) is var close and > 0)
        {
            return text[1..close];
        }

        var space = text.IndexOf(' ', StringComparison.Ordinal);
        return Unescape(space > 0 ? text[..space] : text);
    }

    private static int Indent(string line) => line.Length - line.AsSpan().TrimStart(' ').Length;

    private static string Dedent(string line, int columns) => line[Math.Min(columns, Indent(line))..];

    private List<Block> Blocks(List<string> lines, Scope scope)
    {
        var blocks = new List<Block>();
        if (scope.Depth > Deepest)
        {
            blocks.Add(Plain(string.Join('\n', lines), scope));
            return blocks;
        }

        int? list = null;
        var wasNumbered = false;
        for (var i = 0; i < lines.Count;)
        {
            var line = lines[i];
            if (line.Trim().Length == 0)
            {
                i++;
                continue;
            }

            if (Indent(line) >= 4)
            {
                var start = i;
                while (i < lines.Count && (Indent(lines[i]) >= 4 || lines[i].Trim().Length == 0))
                {
                    i++;
                }

                blocks.Add(Code(string.Join('\n', lines.Skip(start).Take(i - start).Select(l => Dedent(l, 4))).TrimEnd(), scope));
                list = null;
                continue;
            }

            if (Fence().Match(line) is { Success: true } fence)
            {
                var start = ++i;
                while (i < lines.Count && !Closes(lines[i], fence.Groups[2].Value))
                {
                    i++;
                }

                blocks.Add(Code(string.Join('\n', lines.Skip(start).Take(i - start).Select(l => Dedent(l, fence.Groups[1].Length))), scope));
                i++;
                list = null;
                continue;
            }

            if (Rule().IsMatch(line))
            {
                i++;
                list = null;
                continue;
            }

            if (Item().Match(line) is { Success: true } item)
            {
                i = ReadItem(lines, i, item, scope, blocks, ref list, ref wasNumbered);
                continue;
            }

            list = null;
            if (Title().Match(line) is { Success: true } title)
            {
                blocks.Add(new Paragraph($"Heading{title.Groups[1].Length}", Inlines(title.Groups[2].Value)));
                i++;
                continue;
            }

            if (line.TrimStart()[0] == '>')
            {
                var inner = new List<string>();
                for (; i < lines.Count && lines[i].Trim().Length > 0 && (lines[i].TrimStart()[0] == '>' || !Interrupts(lines, i)); i++)
                {
                    var own = lines[i].TrimStart();
                    inner.Add(own[0] != '>' ? own : own.Length > 1 && own[1] == ' ' ? own[2..] : own[1..]);
                }

                blocks.AddRange(Blocks(inner, scope with { Depth = scope.Depth + 1, Quoted = true }));
                continue;
            }

            if (line.TrimStart().StartsWith("$$", StringComparison.Ordinal) && ReadFormula(lines, ref i) is { } formula)
            {
                blocks.Add(Plain(scope, [new Equation(formula, true)]));
                continue;
            }

            if (IsTable(lines, i))
            {
                blocks.Add(ReadTable(lines, ref i));
                continue;
            }

            var text = new List<string>();
            var heading = 0;
            for (; i < lines.Count && lines[i].Trim().Length > 0; i++)
            {
                if (text.Count > 0)
                {
                    if (Underline().Match(lines[i]) is { Success: true } under)
                    {
                        heading = under.Value.TrimStart()[0] == '=' ? 1 : 2;
                        i++;
                        break;
                    }

                    if (Interrupts(lines, i))
                    {
                        break;
                    }
                }

                text.Add(lines[i]);
            }

            var inlines = Inlines(Joined(text));
            blocks.Add(heading > 0 ? new Paragraph($"Heading{heading}", inlines) : Plain(scope, inlines));
        }

        return blocks;
    }

    private static bool Closes(string line, string fence) => Indent(line) < 4 && line.Trim() is var mark && mark.Length >= fence.Length && mark.All(c => c == fence[0]);

    /// <summary>Lo que corta un párrafo sin una línea en blanco delante.</summary>
    private static bool Interrupts(List<string> lines, int at)
    {
        var line = lines[at];
        return Indent(line) < 4 && (Title().IsMatch(line) || Fence().IsMatch(line) || Rule().IsMatch(line) || line.TrimStart() is ['>', ..] || line.TrimStart().StartsWith("$$", StringComparison.Ordinal)
            || (Item().Match(line) is { Success: true } item && item.Groups[3].Length > 0 && (item.Groups[2].Value is "-" or "*" or "+" or "1." or "1)")) || IsTable(lines, at));
    }

    /// <summary>Las líneas de un párrafo seguidas; dos espacios o una barra al final son un salto de línea.</summary>
    private static string Joined(List<string> lines)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            var (line, last) = (lines[i].TrimStart(), i == lines.Count - 1);
            var breaks = !last && (line.EndsWith("  ", StringComparison.Ordinal) || (line.EndsWith('\\') && !line.EndsWith("\\\\", StringComparison.Ordinal)));
            text.Append(breaks && line.EndsWith('\\') ? line[..^1] : line.TrimEnd()).Append(last ? string.Empty : breaks ? "\n" : " ");
        }

        return text.ToString();
    }

    private int ReadItem(List<string> lines, int at, Match item, Scope scope, List<Block> blocks, ref int? list, ref bool wasNumbered)
    {
        var mark = item.Groups[2].Value;
        var numbered = char.IsAsciiDigit(mark[0]);
        var level = Math.Min(scope.Level, 8);
        if (list is null || wasNumbered != numbered)
        {
            var id = _lists.Count + 1;
            var definition = ListDefinition.Default(numbered, -id);
            if (numbered && int.TryParse(mark[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var first) && first != 1)
            {
                definition = definition with { Levels = definition.Levels.SetItem(level, definition.Levels[level] with { Start = first }) };
            }

            _lists = _lists.Add(id, definition);
            (list, wasNumbered) = (id, numbered);
        }

        // El contenido empieza donde su primera palabra; con más de cuatro espacios, lo de dentro es código.
        var before = item.Groups[1].Length + mark.Length;
        var spaces = Indent(item.Groups[3].Value);
        var margin = before + (spaces is >= 1 and <= 4 && item.Groups[3].Value.Trim().Length > 0 ? spaces : 1);
        var inner = new List<string> { Dedent(item.Groups[3].Value, margin - before) };
        var i = at + 1;
        for (; i < lines.Count; i++)
        {
            if (lines[i].Trim().Length == 0)
            {
                var next = lines.FindIndex(i, l => l.Trim().Length > 0);
                if (next < 0 || Indent(lines[next]) < margin)
                {
                    break;
                }

                inner.Add(string.Empty);
            }
            else if (Indent(lines[i]) >= margin)
            {
                inner.Add(lines[i][margin..]);
            }
            else if (Item().IsMatch(lines[i]) || Interrupts(lines, i))
            {
                break;
            }
            else
            {
                inner.Add(lines[i].TrimStart());
            }
        }

        if (Task().Match(inner[0]) is { Success: true } task)
        {
            inner[0] = (task.Groups[1].Value == " " ? "☐ " : "☑ ") + inner[0][task.Length..];
        }

        var content = Blocks(inner, scope with { Depth = scope.Depth + 1, Level = scope.Level + 1 });
        var marked = new ListItem(list.Value, level);
        if (content is [Paragraph { List: null, StyleId: var style } head, ..] && style?.StartsWith("Heading", StringComparison.Ordinal) != true)
        {
            content[0] = head with { List = marked, Format = ParagraphFormat.None };
        }
        else
        {
            content.Insert(0, new Paragraph(null, []) { List = marked });
        }

        blocks.AddRange(content);
        return i;
    }

    /// <summary>La fórmula entre <c>$$</c>, en una o varias líneas; <c>null</c> si no se cierra o lleva texto detrás.</summary>
    private static string? ReadFormula(List<string> lines, ref int at)
    {
        var text = lines[at].Trim()[2..];
        for (var i = at; ;)
        {
            if (text.IndexOf("$$", StringComparison.Ordinal) is var close and >= 0)
            {
                if (text[(close + 2)..].Trim().Length > 0 || text[..close].Trim().Length == 0)
                {
                    return null;
                }

                at = i + 1;
                return text[..close].Trim();
            }

            if (++i >= lines.Count || lines[i].Trim().Length == 0)
            {
                return null;
            }

            text += "\n" + lines[i];
        }
    }

    private static bool IsTable(List<string> lines, int at) =>
        at + 1 < lines.Count && lines[at].Contains('|', StringComparison.Ordinal) && Divider().IsMatch(lines[at + 1]) && lines[at + 1].Contains('-', StringComparison.Ordinal)
        && Cells(lines[at]).Count == Cells(lines[at + 1]).Count;

    private static List<string> Cells(string line)
    {
        line = line.Trim();
        line = line.StartsWith('|') ? line[1..] : line;
        var cells = new List<string>();
        var start = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\')
            {
                i++;
            }
            else if (line[i] == '|')
            {
                cells.Add(line[start..i]);
                start = i + 1;
            }
        }

        if (line[start..].Trim().Length > 0)
        {
            cells.Add(line[start..]);
        }

        return [.. cells.Select(c => c.Trim().Replace("\\|", "|", StringComparison.Ordinal))];
    }

    private Table ReadTable(List<string> lines, ref int at)
    {
        var header = Cells(lines[at]);
        var alignments = Cells(lines[at + 1]).Select(c => (c.StartsWith(':'), c.EndsWith(':')) switch
        {
            (true, true) => ParagraphAlignment.Center,
            (false, true) => ParagraphAlignment.Right,
            _ => (ParagraphAlignment?)null,
        }).ToList();
        var rows = new List<TableRow> { Row(header, true) };
        for (at += 2; at < lines.Count && lines[at].Trim().Length > 0 && !(Interrupts(lines, at) && !lines[at].TrimStart().StartsWith('|')); at++)
        {
            rows.Add(Row(Cells(lines[at]), false));
        }

        var line = new Border(BorderStyle.Solid);
        return new Table(null, [.. Enumerable.Repeat(Length.FromInches(6.5 / header.Count), header.Count)], new BorderSet(line, line, line, line, line, line), [.. rows]);

        TableRow Row(List<string> cells, bool bold) => new([.. Enumerable.Range(0, header.Count).Select(c => new TableCell(
            [new Paragraph(null, c < cells.Count ? Inlines(cells[c], new RunFormat(Bold: bold)) : []) { Alignment = alignments[c] }]))]);
    }

    private static Paragraph Code(string text, Scope scope) => Plain(scope, [new TextRun(text, new RunFormat(Font: CodeFont))]) with { StyleId = null };

    private static Paragraph Plain(string text, Scope scope) => Plain(scope, [new TextRun(text)]);

    /// <summary>Un párrafo normal, con el estilo de las citas o la sangría de la lista en la que está.</summary>
    private static Paragraph Plain(Scope scope, ImmutableArray<Inline> inlines) => new(scope.Quoted ? "Quote" : null, inlines)
    {
        Format = scope.Level > 0 ? ParagraphFormat.None with { LeftIndent = 36 * Math.Min(scope.Level, 9) } : ParagraphFormat.None,
    };

    [GeneratedRegex(@"^( {0,3})(`{3,}(?=[^`]*$)|~{3,})", RegexOptions.CultureInvariant)]
    private static partial Regex Fence();

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:[ \t]+(.*?))??(?:[ \t]+#+)?[ \t]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Title();

    [GeneratedRegex(@"^ {0,3}(?:(?:\* *){3,}|(?:- *){3,}|(?:_ *){3,})$", RegexOptions.CultureInvariant)]
    private static partial Regex Rule();

    [GeneratedRegex(@"^( {0,3})([-*+]|\d{1,9}[.)])((?: .*)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex Item();

    [GeneratedRegex(@"^\[([ xX])\] ", RegexOptions.CultureInvariant)]
    private static partial Regex Task();

    [GeneratedRegex(@"^ {0,3}(?:=+|-+) *$", RegexOptions.CultureInvariant)]
    private static partial Regex Underline();

    [GeneratedRegex(@"^ {0,3}\|? *:?-+:? *(?:\| *:?-+:? *)*\|? *$", RegexOptions.CultureInvariant)]
    private static partial Regex Divider();

    [GeneratedRegex(@"^ {0,3}\[([^\]]+)\]:[ \t]*(\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Definition();
}
