using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Markdown;

internal sealed class MarkdownWriter(Clipping clipping, string figureFolder, Func<Resource, byte[]?>? png)
{
    private readonly StringBuilder _out = new();
    private readonly List<string> _notes = [];
    private readonly Dictionary<string, string> _pictures = new(StringComparer.Ordinal);
    private readonly ImmutableArray<MarkdownFigure>.Builder _figures = ImmutableArray.CreateBuilder<MarkdownFigure>();
    private readonly Dictionary<(int List, int Level), int> _numbers = [];

    public (string Text, ImmutableArray<MarkdownFigure> Figures) Write()
    {
        WriteBlocks(clipping.Blocks);
        for (var i = 0; i < _notes.Count; i++)
        {
            Separate();
            _out.Append(CultureInfo.InvariantCulture, $"[^{i + 1}]: {_notes[i]}\n");
        }

        return (_out.ToString(), _figures.ToImmutable());
    }

    private void Separate() => _out.Append(_out.Length > 0 ? "\n" : string.Empty);

    private void WriteBlocks(ImmutableArray<Block> blocks)
    {
        var inList = false;
        var margins = new List<(int Level, int Margin)>(); // Los niveles abiertos de la lista y dónde empieza su texto.
        foreach (var block in blocks)
        {
            if (block is not Paragraph paragraph)
            {
                inList = false;
                if (block is Table table)
                {
                    WriteTable(table);
                }
                else if (block.PlainText.Trim('\r', '\n') is { Length: > 0 } kept)
                {
                    Separate();
                    WriteCode(kept);
                }

                continue;
            }

            var style = clipping.Styles.Resolve(paragraph.StyleId);
            var level = paragraph.StyleId == "Title" ? 1 : style.HeadingLevel ?? style.UnlistedLevel;
            var item = level is null ? clipping.Styles.ListOf(paragraph) : null;
            if (IsCode(paragraph))
            {
                inList = false;
                Separate();
                WriteCode(paragraph.PlainText);
            }
            else if (Text(paragraph.Inlines, bold: level is not null).Trim() is { Length: > 0 } text)
            {
                if (!(inList && item is not null))
                {
                    Separate();
                }

                if (item is { } listed)
                {
                    margins = inList ? margins : [];
                    WriteItem(listed, text, margins);
                }
                else if (level is { } depth)
                {
                    _out.Append('#', Math.Min(depth, 6)).Append(' ').Append(text.Replace('\n', ' ')).Append('\n');
                }
                else
                {
                    var quoted = paragraph.StyleId is "Quote" or "IntenseQuote";
                    _out.Append(quoted ? "> " : string.Empty).Append(Lines(Started(text), quoted ? "> " : string.Empty)).Append('\n');
                }

                inList = item is not null;
            }

            foreach (var shape in paragraph.Inlines.OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>())
            {
                inList = false;
                foreach (var leaf in shape.Leaves())
                {
                    if (leaf.Picture is { Length: > 0 } picture && Picture(picture) is { Length: > 0 } image)
                    {
                        Separate();
                        _out.Append(image).Append('\n');
                    }

                    WriteBlocks(leaf.Blocks);
                }
            }
        }
    }

    private void WriteItem(ListItem item, string text, List<(int Level, int Margin)> margins)
    {
        margins.RemoveAll(m => m.Level >= item.Level); // Los niveles que se saltan no cuentan: con más margen sería código.
        var margin = margins.Count == 0 ? 0 : margins[^1].Margin;
        var definition = clipping.Styles.Lists.GetValueOrDefault(item.List);
        var mark = "-";
        foreach (var deeper in _numbers.Keys.Where(k => k.Level > item.Level).ToList())
        {
            _numbers.Remove(deeper);
        }

        if (definition?.IsNumbered(item.Level) == true)
        {
            var number = _numbers[(item.List, item.Level)] = _numbers.TryGetValue((item.List, item.Level), out var last) ? last + 1 : definition.Level(item.Level)?.Start ?? 1;
            mark = number.ToString(CultureInfo.InvariantCulture) + ".";
        }

        margins.Add((item.Level, margin + mark.Length + 1));
        _out.Append(' ', margin).Append(mark).Append(' ').Append(Lines(Started(text), new string(' ', margins[^1].Margin))).Append('\n');
    }

    /// <summary>Un salto de línea dentro del párrafo lleva una barra, que se ve; los dos espacios los quitan muchos editores.</summary>
    private static string Lines(string text, string margin) => text.Replace("\n", "\\\n" + margin, StringComparison.Ordinal);

    private static bool IsCode(Paragraph paragraph) => paragraph.Inlines.Length > 0 && paragraph.Inlines.All(i => i is TextRun { Field: null } run && IsCode(run.Format)) && paragraph.PlainText.Trim().Length > 0;

    private static bool IsCode(RunFormat format) => format.Font is "Courier New" or "Consolas" or "Cascadia Code" or "Cascadia Mono" or "Lucida Console";

    private void WriteCode(string text)
    {
        var fence = new string('`', Math.Max(3, Longest(text) + 1));
        _out.Append(fence).Append('\n').Append(text).Append('\n').Append(fence).Append('\n');
    }

    private static int Longest(string text)
    {
        var (longest, run) = (0, 0);
        foreach (var c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    private void WriteTable(Table table)
    {
        var columns = table.Rows.Select(r => r.Cells.Sum(c => Math.Max(1, c.GridSpan))).DefaultIfEmpty(0).Max();
        if (columns == 0)
        {
            return;
        }

        Separate();
        for (var r = 0; r < table.Rows.Length; r++)
        {
            var written = 0;
            _out.Append('|');
            foreach (var cell in table.Rows[r].Cells)
            {
                // La celda ancha deja vacías las que ocupa: Markdown no sabe unirlas.
                _out.Append(' ').Append(CellText(cell.Blocks, r == 0)).Append(' ').Append('|').Insert(_out.Length, " |", Math.Max(1, cell.GridSpan) - 1);
                written += Math.Max(1, cell.GridSpan);
            }

            _out.Insert(_out.Length, " |", columns - written).Append('\n');
            if (r == 0)
            {
                _out.Append('|').Insert(_out.Length, " --- |", columns).Append('\n');
            }
        }
    }

    private string CellText(ImmutableArray<Block> blocks, bool header) => string.Join("<br>", blocks.Select(b => b switch
    {
        Paragraph paragraph => string.Join("<br>", new[] { (clipping.Styles.ListOf(paragraph) is null ? string.Empty : "• ") + Text(paragraph.Inlines, bold: header).Trim() }
            .Concat(paragraph.Inlines.OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().SelectMany(s => s.Leaves()).Select(l => CellText(l.Blocks, header))).Where(t => t.Length > 0)),
        Table inner => string.Join("<br>", inner.Rows.Select(r => string.Join(" ", r.Cells.Select(c => CellText(c.Blocks, header))))),
        _ => Escaped(b.PlainText),
    }).Where(t => t.Length > 0)).Replace("\n", "<br>", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal);

    /// <param name="bold">Ya va en negrita por ser un título o una cabecera: no se marca otra vez.</param>
    private string Text(ImmutableArray<Inline> inlines, bool bold)
    {
        var text = new StringBuilder();
        for (var i = 0; i < inlines.Length; i++)
        {
            switch (inlines[i])
            {
                case { Wrapper: { } wrapper } when wrapper.Is(Wrapper.Deletion):
                case TextRun { Format.Hidden: true }:
                    break;
                case Equation { Latex: var latex } equation when latex.Trim().Length > 0:
                    var mark = equation.Display && inlines.All(x => x is Equation || x.PlainText.Trim().Length == 0) ? "$$" : "$";
                    text.Append(mark).Append(latex.Trim().ReplaceLineEndings(" ")).Append(mark);
                    break;
                case Image image:
                    text.Append(Picture(image.ResourceId));
                    break;
                case Note note:
                    _notes.Add(string.Empty);
                    var number = _notes.Count;
                    _notes[number - 1] = string.Join("\n    ", note.Blocks.Select(b => b is Paragraph p ? Text(p.Inlines, false).Trim().Replace("\n", "\n    ", StringComparison.Ordinal) : Escaped(b.PlainText)).Where(t => t.Length > 0));
                    text.Append(CultureInfo.InvariantCulture, $"[^{number}]");
                    break;
                case TextRun first:
                    // Los trozos seguidos con el mismo aspecto van bajo las mismas marcas.
                    var run = new StringBuilder(first.Text);
                    var (look, target) = (Look(first.Format, bold), LinkOf(first.Wrapper));
                    while (i + 1 < inlines.Length && inlines[i + 1] is TextRun next && next.Wrapper?.Is(Wrapper.Deletion) != true && Look(next.Format, bold) == look && LinkOf(next.Wrapper) == target)
                    {
                        run.Append(next.Text);
                        i++;
                    }

                    text.Append(Marked(run.ToString(), look, target));
                    break;
                case PreservedInline { Shape: null, Text.Length: > 0 } preserved:
                    text.Append(Escaped(preserved.Text));
                    break;
            }
        }

        return text.ToString();
    }

    private static (bool Bold, bool Italic, bool Strike, bool Code, bool Underline, ScriptPosition Script, bool Hidden) Look(RunFormat format, bool bold) =>
        (format.Bold && !bold, format.Italic, format.Strike, IsCode(format), format.Underline, format.Script, format.Hidden);

    private static string? LinkOf(Wrapper? wrapper) =>
        wrapper is null ? null : wrapper is { Kind: Wrapper.Link, Target: { Length: > 0 } target } && target[0] != '#' ? target : LinkOf(wrapper.Outer);

    private static string Marked(string text, (bool Bold, bool Italic, bool Strike, bool Code, bool Underline, ScriptPosition Script, bool Hidden) look, string? target)
    {
        // Los espacios van fuera de las marcas: «** así **» no es negrita.
        var body = text.Trim();
        if (look.Hidden || body.Length == 0)
        {
            return look.Hidden ? string.Empty : text;
        }

        var start = text.IndexOf(body, StringComparison.Ordinal);
        var (before, after) = (text[..start], text[(start + body.Length)..]);
        if (look.Code)
        {
            var ticks = new string('`', Longest(body) + 1);
            var pad = body[0] == '`' || body[^1] == '`' ? " " : string.Empty;
            body = ticks + pad + body.Replace('\n', ' ') + pad + ticks;
        }
        else
        {
            body = body == target ? body : target is null ? Escaped(body) : Escaped(body).Replace("]", "\\]", StringComparison.Ordinal);
        }

        body = look.Script switch { ScriptPosition.Superscript => $"<sup>{body}</sup>", ScriptPosition.Subscript => $"<sub>{body}</sub>", _ => body };
        body = look.Underline && target is null ? $"<u>{body}</u>" : body;
        body = look.Strike ? $"~~{body}~~" : body;
        var mark = new string('*', (look.Bold ? 2 : 0) + (look.Italic ? 1 : 0));
        body = mark + body + mark;
        body = target is null ? body : body == target ? $"<{target}>" : $"[{body}]({(target.AsSpan().IndexOfAny(" ()") >= 0 ? $"<{target}>" : target)})";
        return before + body + after;
    }

    private static string Escaped(string text)
    {
        var escaped = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var inWord = c == '_' && i > 0 && i + 1 < text.Length && char.IsLetterOrDigit(text[i - 1]) && char.IsLetterOrDigit(text[i + 1]);
            if (c is '\\' or '`' or '*' or '[' or '<' or '$' or '~' || (c == '_' && !inWord) || (c == '&' && text.IndexOf(';', i) is var end and > 0 && end - i < 12))
            {
                escaped.Append('\\');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }

    /// <summary>Un párrafo que empieza como un título, una lista o una cita sin serlo lleva una barra delante.</summary>
    private static string Started(string text)
    {
        if (text[0] is '#' or '>' or '=' || (text[0] is '-' or '+' && (text.Length == 1 || text[1] is ' ' or '-')))
        {
            return "\\" + text;
        }

        var digits = text.TakeWhile(char.IsAsciiDigit).Count();
        return digits is > 0 and < 10 && digits < text.Length && text[digits] is '.' or ')' && digits + 1 < text.Length && text[digits + 1] == ' '
            ? text.Insert(digits, "\\")
            : text;
    }

    private string Picture(string id)
    {
        if (_pictures.TryGetValue(id, out var known))
        {
            return known;
        }

        if (clipping.Resources.Find(id) is not { } resource)
        {
            return _pictures[id] = string.Empty;
        }

        var extension = resource.ContentType switch { "image/png" => "png", "image/jpeg" => "jpg", "image/gif" => "gif", "image/svg+xml" => "svg", _ => null };
        ReadOnlyMemory<byte>? bytes = extension is not null ? resource.Bytes : png?.Invoke(resource) is { } drawn ? drawn : null;
        if (bytes is not { } content)
        {
            return _pictures[id] = string.Empty;
        }

        var path = $"{figureFolder}/imagen{_figures.Count + 1}.{extension ?? "png"}";
        _figures.Add(new MarkdownFigure(path, content));
        return _pictures[id] = $"![Imagen {_figures.Count}]({(path.Contains(' ', StringComparison.Ordinal) ? $"<{path}>" : path)})";
    }
}
