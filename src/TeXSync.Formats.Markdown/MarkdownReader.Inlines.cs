using System.Collections.Immutable;
using System.Net;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Markdown;

/// <summary>El texto dentro de un párrafo: negrita, cursiva, código, vínculos, imágenes, notas y fórmulas.</summary>
internal sealed partial class MarkdownReader
{
    private const string Escapable = "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~";

    /// <summary>Notas que se están leyendo, para que una que se cite a sí misma no sea infinita.</summary>
    private readonly HashSet<string> _reading = new(StringComparer.OrdinalIgnoreCase);

    private ImmutableArray<Inline> Inlines(string text, RunFormat format = default)
    {
        var inlines = ImmutableArray.CreateBuilder<Inline>();
        Inlines(text, format, null, inlines, 0);
        return inlines.ToImmutable();
    }

    private void Inlines(string text, RunFormat format, Wrapper? link, ImmutableArray<Inline>.Builder into, int depth)
    {
        var plain = new StringBuilder();
        var unclosed = new HashSet<string>(StringComparer.Ordinal); // Lo que ya se buscó y no se cierra: no se busca en cada signo.
        void Flush()
        {
            if (plain.Length > 0)
            {
                into.Add(new TextRun(plain.ToString(), format) { Wrapper = link });
                plain.Clear();
            }
        }

        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                if (text[i + 1] is '(' or '[' && text.IndexOf(text[i + 1] == '(' ? "\\)" : "\\]", i + 2, StringComparison.Ordinal) is var formula and > 0 && text.AsSpan((i + 2)..formula).IndexOfAny("\\^_=+") >= 0) // «\[Nombre\]» son corchetes.
                {
                    Flush();
                    into.Add(new Equation(text[(i + 2)..formula].Trim(), text[i + 1] == '['));
                    i = formula + 2;
                    continue;
                }

                var escapes = Escapable.Contains(text[i + 1], StringComparison.Ordinal);
                plain.Append(escapes ? text[i + 1] : c);
                i += escapes ? 2 : 1;
                continue;
            }

            var run = RunAt(text, i);
            if (c == '`')
            {
                var close = Backticks(text, i + run, run);
                if (close < 0)
                {
                    plain.Append(c, run);
                    i += run;
                    continue;
                }

                Flush();
                var code = text[(i + run)..close].Replace('\n', ' ');
                code = code.Length > 2 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0 ? code[1..^1] : code;
                into.Add(new TextRun(code, format with { Font = CodeFont }) { Wrapper = link });
                i = close + run;
                continue;
            }

            if (c == '$' && Formula(text, i) is var (latex, after, display))
            {
                Flush();
                into.Add(new Equation(latex, display));
                i = after;
                continue;
            }

            if (c is '*' or '_' or '~' && depth < Deepest && Opens(text, i, run))
            {
                var size = c == '~' ? 2 : Math.Min(run, 3);
                var mark = new string(c, size);
                if (run >= size && !unclosed.Contains(mark))
                {
                    if (Closing(text, i + run, c, size) is var close and > 0)
                    {
                        plain.Append(c, run - size);
                        Flush();
                        var inner = c == '~' ? format with { Strike = true } : format with { Bold = format.Bold || size > 1, Italic = format.Italic || size != 2 };
                        Inlines(text[(i + run)..close], inner, link, into, depth + 1);
                        i = close + size;
                        continue;
                    }

                    unclosed.Add(mark);
                }

                plain.Append(c, run);
                i += run;
                continue;
            }

            if ((c == '[' || (c == '!' && i + 1 < text.Length && text[i + 1] == '[')) && depth < Deepest && !unclosed.Contains("["))
            {
                var open = c == '!' ? i + 1 : i;
                var close = Bracket(text, open, '[', ']');
                if (close < 0)
                {
                    unclosed.Add("[");
                }
                else if (Linked(text, open, close, c == '!') is var (target, next))
                {
                    Flush();
                    var label = text[(open + 1)..close];
                    if (c == '!')
                    {
                        AddPicture(target, Unescape(label), format, link, into);
                    }
                    else if (target.StartsWith('^') && !_targets.ContainsValue(target))
                    {
                        AddNote(target[1..], into);
                    }
                    else
                    {
                        Inlines(label, format, link ?? LinkTo(target), into, depth + 1);
                    }

                    i = next;
                    continue;
                }

                plain.Append(c);
                i++;
                continue;
            }

            if (c == '<' && text.IndexOf('>', i) is var end and > 0)
            {
                var tag = text[(i + 1)..end];
                if (IsAddress(tag))
                {
                    Flush();
                    into.Add(new TextRun(tag, format) { Wrapper = link ?? LinkTo(tag) });
                    i = end + 1;
                    continue;
                }

                if (tag.TrimEnd(' ', '/').Equals("br", StringComparison.OrdinalIgnoreCase))
                {
                    plain.Append('\n');
                    i = end + 1;
                    continue;
                }

                if (tag.StartsWith("!--", StringComparison.Ordinal) && text.IndexOf("-->", i + 4, StringComparison.Ordinal) is var comment and > 0)
                {
                    i = comment + 3;
                    continue;
                }

                if (tag is "u" or "sub" or "sup" && depth < Deepest && text.IndexOf($"</{tag}>", end, StringComparison.Ordinal) is var closing and > 0)
                {
                    Flush();
                    Inlines(text[(end + 1)..closing], tag switch
                    {
                        "u" => format with { Underline = true },
                        "sub" => format with { Script = ScriptPosition.Subscript },
                        _ => format with { Script = ScriptPosition.Superscript },
                    }, link, into, depth + 1);
                    i = closing + tag.Length + 3;
                    continue;
                }
            }

            if (c == 'h' && link is null && (i == 0 || !char.IsLetterOrDigit(text[i - 1])) && (At("http://") || At("https://")))
            {
                var stop = i;
                while (stop < text.Length && !char.IsWhiteSpace(text[stop]) && text[stop] is not ('<' or '*' or '`' or '|'))
                {
                    stop++;
                }

                while (text[stop - 1] is '.' or ',' or ';' or ':' or '!' or '?' or '"' or '\'' || (text[stop - 1] == ')' && text[i..stop].Count(x => x == '(') < text[i..stop].Count(x => x == ')')))
                {
                    stop--;
                }

                Flush();
                into.Add(new TextRun(text[i..stop], format) { Wrapper = LinkTo(text[i..stop]) });
                i = stop;
                continue;
            }

            if (c == '&' && text.IndexOf(';', i) is var entity and > 0 && entity - i < 12 && WebUtility.HtmlDecode(text[i..(entity + 1)]) is { Length: <= 2 } decoded)
            {
                plain.Append(decoded);
                i = entity + 1;
                continue;
            }

            plain.Append(c);
            i++;

            bool At(string start) => text.AsSpan(i).StartsWith(start, StringComparison.OrdinalIgnoreCase);
        }

        Flush();
    }

    private static Wrapper? LinkTo(string target) => target.Length == 0 ? null : new Wrapper(Wrapper.Link) { Target = target.Contains('@', StringComparison.Ordinal) && !target.Contains(':', StringComparison.Ordinal) && !target.Contains('/', StringComparison.Ordinal) ? "mailto:" + target : target };

    private static bool IsAddress(string text) => !text.Contains(' ', StringComparison.Ordinal)
        && (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            || (text.IndexOf('@', StringComparison.Ordinal) is var at and > 0 && text.IndexOf('.', at) > at + 1));

    private static int RunAt(string text, int at)
    {
        var end = at + 1;
        while (end < text.Length && text[end] == text[at])
        {
            end++;
        }

        return end - at;
    }

    private static int Backticks(string text, int from, int size)
    {
        for (var i = from; (i = text.IndexOf('`', i)) >= 0;)
        {
            var run = RunAt(text, i);
            if (run == size)
            {
                return i;
            }

            i += run;
        }

        return -1;
    }

    /// <summary>El signo va pegado a lo que sigue; un guion bajo, además, al principio de una palabra.</summary>
    private static bool Opens(string text, int at, int run) =>
        at + run < text.Length && !char.IsWhiteSpace(text[at + run]) && (text[at] != '_' || at == 0 || !char.IsLetterOrDigit(text[at - 1]));

    private static int Closing(string text, int from, char mark, int size)
    {
        for (var i = from; i < text.Length;)
        {
            if (text[i] == '\\')
            {
                i += 2;
                continue;
            }

            var run = RunAt(text, i);
            if (text[i] == '`' && Backticks(text, i + run, run) is var code and >= 0)
            {
                i = code + run;
                continue;
            }

            if (text[i] == '$' && Formula(text, i) is { } formula)
            {
                i = formula.After;
                continue;
            }

            if (text[i] == mark)
            {
                var fits = run == size || (run > size && run != 2);
                if (fits && i > from && !char.IsWhiteSpace(text[i - 1]) && (mark != '_' || i + run == text.Length || !char.IsLetterOrDigit(text[i + run])))
                {
                    return i + run - size;
                }

                i += run;
                continue;
            }

            i++;
        }

        return -1;
    }

    /// <summary>Una fórmula entre <c>$</c> o <c>$$</c>. «Cuesta $5 o $10» no lo es: el cierre va pegado y no le sigue un número.</summary>
    private static (string Latex, int After, bool Display)? Formula(string text, int at)
    {
        var mark = RunAt(text, at) >= 2 ? 2 : 1;
        var start = at + mark;
        if (start >= text.Length || (mark == 1 && char.IsWhiteSpace(text[start])))
        {
            return null;
        }

        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '$')
            {
                var closes = mark == 2 ? i + 1 < text.Length && text[i + 1] == '$' : !char.IsWhiteSpace(text[i - 1]) && (i + 1 == text.Length || !char.IsAsciiDigit(text[i + 1]));
                return closes && text[start..i].Trim() is { Length: > 0 } latex ? (latex, i + mark, mark == 2) : null;
            }
        }

        return null;
    }

    private static int Bracket(string text, int open, char left, char right)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == left)
            {
                depth++;
            }
            else if (text[i] == right && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>A dónde lleva lo que hay entre corchetes y dónde acaba; <c>null</c> si no es un vínculo.</summary>
    private (string Target, int Next)? Linked(string text, int open, int close, bool image)
    {
        var label = text[(open + 1)..close];
        if (close + 1 < text.Length && text[close + 1] == '(' && Bracket(text, close + 1, '(', ')') is var end and > 0)
        {
            return (Target(text[(close + 2)..end]), end + 1);
        }

        if (!image && label.StartsWith('^') && _notes.ContainsKey(label[1..]))
        {
            return (label, close + 1);
        }

        if (close + 1 < text.Length && text[close + 1] == '[' && text.IndexOf(']', close + 2) is var second and > 0)
        {
            var name = text[(close + 2)..second];
            return _targets.TryGetValue(name.Length > 0 ? name : label, out var named) ? (named, second + 1) : null;
        }

        return _targets.TryGetValue(label, out var target) ? (target, close + 1) : null;
    }

    private void AddNote(string id, ImmutableArray<Inline>.Builder into)
    {
        if (_reading.Add(id))
        {
            into.Add(new Note([.. _notes[id].Split('\n').Select(l => new Paragraph(null, Inlines(l)))]));
            _reading.Remove(id);
        }
    }

    private void AddPicture(string target, string alt, RunFormat format, Wrapper? link, ImmutableArray<Inline>.Builder into)
    {
        if (picture?.Invoke(target) is not { } found)
        {
            into.Add(new TextRun(alt.Length > 0 ? alt : target, format) { Wrapper = link ?? LinkTo(target) });
            return;
        }

        (_resources, var id) = _resources.Add(found.Resource, found.Resource.ContentType switch { "image/jpeg" => "jpg", "image/svg+xml" => "svg", var type => type.Split('/')[^1] });
        into.Add(new Image(id, found.Width, found.Height));
    }

    private static string Unescape(string text)
    {
        var plain = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            i += text[i] == '\\' && i + 1 < text.Length && Escapable.Contains(text[i + 1], StringComparison.Ordinal) ? 1 : 0;
            plain.Append(text[i]);
        }

        return plain.ToString();
    }
}
