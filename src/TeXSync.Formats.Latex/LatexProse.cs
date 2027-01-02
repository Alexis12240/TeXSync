using System.Text;

namespace TeXSync.Formats.Latex;

/// <summary>Un párrafo del código tal como se lee, y de qué trozo del código salió cada una de sus letras.</summary>
public sealed class LatexPassage
{
    private readonly (int Start, int End)[] _from;

    internal LatexPassage(string text, (int Start, int End)[] from) => (Text, _from) = (text, from);

    /// <summary>El texto, con los acentos ya puestos; lo que no es prosa, como una fórmula o una cita, es un <c>_</c>.</summary>
    public string Text { get; }

    /// <summary>El trozo del código donde está escrito un trozo del texto.</summary>
    public (int Start, int Length) InCode(int start, int length) => (_from[start].Start, _from[start + length - 1].End - _from[start].Start);
}

/// <summary>
/// La prosa de un archivo de LaTeX: lo que alguien lee, sin órdenes, fórmulas, comentarios ni código. Lo que no se sabe si es prosa se
/// deja fuera: una falta sin señalar molesta menos que una señal sobre el nombre de una etiqueta.
/// </summary>
public static class LatexProse
{
    /// <summary>La señal de algo que no es prosa: el corrector no mira las palabras pegadas a ella.</summary>
    private const char Mark = '_';

    private const string Begin = "\\begin{document}";

    public static IReadOnlyList<LatexPassage> Of(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var walk = new Walk(code);
        var begin = code.IndexOf(Begin, StringComparison.Ordinal);
        if (begin >= 0)
        {
            // Del preámbulo solo se lee el título.
            var title = code.IndexOf("\\title", 0, begin, StringComparison.Ordinal);
            if (title >= 0 && code.IndexOf('{', title, begin - title) is > 0 and var open && LatexLexer.CloseBrace(code, open, begin) is > 0 and var close)
            {
                walk.Read(open + 1, close);
                walk.EndPassage();
            }

            begin += Begin.Length;
        }
        else if (code.Contains("\\documentclass", StringComparison.Ordinal) || code.Contains("\\ProvidesPackage", StringComparison.Ordinal) || code.Contains("\\ProvidesClass", StringComparison.Ordinal))
        {
            return [];
        }

        begin = Math.Max(begin, 0);
        var end = code.IndexOf("\\end{document}", begin, StringComparison.Ordinal);
        end = end < 0 ? code.Length : end;
        walk.Read(begin, end);
        walk.EndPassage();
        return walk.Passages;
    }

    /// <summary>
    /// Lo que se escribe en vez de un trozo para que diga <paramref name="word"/>. Si el trozo abre o cierra un grupo que acaba o empieza fuera de
    /// él, como <c>ne}gra</c> en <c>\textbf{ne}gra</c>, la llave se queda.
    /// </summary>
    public static string Instead(string written, string word)
    {
        ArgumentNullException.ThrowIfNull(written);
        var (open, close) = (0, 0);
        for (var i = 0; i < written.Length; i++)
        {
            switch (written[i])
            {
                case '\\':
                    i++;
                    break;
                case '{':
                    open++;
                    break;
                case '}' when open > 0:
                    open--;
                    break;
                case '}':
                    close++;
                    break;
            }
        }

        return new string('{', open) + word + new string('}', close);
    }

    private sealed class Walk(string code)
    {
        private readonly StringBuilder _text = new();
        private readonly List<(int Start, int End)> _from = [];

        public List<LatexPassage> Passages { get; } = [];

        public void EndPassage()
        {
            if (_text.Length > 0)
            {
                Passages.Add(new LatexPassage(_text.ToString(), [.. _from]));
            }

            _text.Clear();
            _from.Clear();
        }

        private void Add(string text, int at, int end)
        {
            _text.Append(text);
            _from.AddRange(Enumerable.Repeat((at, end), text.Length));
        }

        /// <summary>Deja la señal y, si sigue un guion como en <c>$n$-ésimo</c>, se lo lleva: lo de detrás no es una palabra suelta.</summary>
        private int Skip(int at, int next, int end)
        {
            Add(Mark.ToString(), at, next);
            return next < end && code[next] == '-' ? next + 1 : next;
        }

        public void Read(int at, int end)
        {
            while (at < end)
            {
                var c = code[at];
                if (c == '$')
                {
                    at = Skip(at, Dollars(at, end), end);
                }
                else if (c is '{' or '}')
                {
                    // Un grupo no corta la palabra: «canci{\'o}n».
                    at++;
                }
                else if (c == '%')
                {
                    at = LatexLexer.Comment(code, at, end);
                }
                else if (c == '\\')
                {
                    at = Command(at, end);
                }
                else if (LatexLexer.TextAtom(code, at, end, out var next, out var atom))
                {
                    Add(atom, at, next);
                    at = next;
                }
                else
                {
                    EndPassage();
                    at = next > at && LatexLexer.IsSpace(c) ? LatexLexer.Spaces(code, at, end, out _) : at + 1;
                }
            }
        }

        private int Dollars(int at, int end)
        {
            var two = at + 1 < end && code[at + 1] == '$';
            for (var i = at + (two ? 2 : 1); i < end; i++)
            {
                if (code[i] == '\\')
                {
                    i++;
                }
                else if (code[i] == '$')
                {
                    return Math.Min(end, i + (two ? 2 : 1));
                }
                else if (!two && code[i] == '\n' && LatexLexer.Spaces(code, i, end, out var paragraph) > i && paragraph)
                {
                    return i; // Sin cerrar: hasta donde LaTeX la daría por acabada.
                }
            }

            return end;
        }

        private int Command(int at, int end)
        {
            var name = LatexLexer.Command(code, at, end, out var next);
            switch (name)
            {
                case "begin" or "end":
                    return Environment(name, at, next, end);
                case "(" or "[":
                    var close = code.IndexOf(name == "(" ? "\\)" : "\\]", next, end - next, StringComparison.Ordinal);
                    return Skip(at, close < 0 ? end : close + 2, end);
                case "-" or "/":
                    return next; // Por dónde se puede partir una palabra.
                case "verb" or "lstinline" or "mintinline":
                    return Skip(at, Literal(name, next, end), end);
                case "item":
                    Add("\n", at, next);
                    return next;
                case "texttt" or "author" or "href" or "url" or "path" or "nolinkurl":
                    return Skip(at, name == "href" ? After(next, end, "om") : Adjacent(next, end), end);
            }

            if (LatexCheck.Prose.Contains(name))
            {
                // Una nota al pie o un título no son parte de la palabra que tienen delante.
                Add("\n", at, next);
                return next < end && code[next] == '*' ? next + 1 : next;
            }

            if (LatexCommands.TextArguments.Contains(name))
            {
                return After(next, end, LatexCommands.BeforeText(name));
            }

            if (LatexLexer.TextAtom(code, at, end, out var after, out var atom))
            {
                if (atom.Length > 1 && char.IsLetter(atom[0]))
                {
                    return Skip(at, after, end); // «\LaTeX» y parecidos.
                }

                Add(atom, at, after);
                return after;
            }

            if (LatexCommands.Declarations.Contains(name))
            {
                return LatexLexer.Spaces(code, Adjacent(next, end), end, out var paragraph) is var spaces && paragraph ? next : spaces;
            }

            return Skip(at, LatexCheck.Skipped.TryGetValue(name, out var signature) || LatexCommands.Invisible.TryGetValue(name, out signature) ? After(next, end, signature) : Adjacent(next, end), end);
        }

        private int After(int at, int end, string signature)
        {
            LatexLexer.Arguments(code, ref at, end, signature);
            return at;
        }

        /// <summary>Pasa los argumentos pegados a una orden que no se conoce.</summary>
        private int Adjacent(int at, int end)
        {
            at += at < end && code[at] == '*' ? 1 : 0;
            while (at < end && code[at] is '{' or '[' && (code[at] == '{' ? LatexLexer.CloseBrace(code, at, end) : LatexLexer.CloseBracket(code, at, end)) is > 0 and var close)
            {
                at = close + 1;
            }

            return at;
        }

        private int Literal(string name, int at, int end)
        {
            if (name != "verb" && at < end && code[at] == '[' && LatexLexer.CloseBracket(code, at, end) is > 0 and var options)
            {
                at = options + 1;
            }

            at = name == "mintinline" ? After(at, end, "m") : at < end && code[at] == '*' ? at + 1 : at;
            if (at >= end)
            {
                return end;
            }

            var close = code[at] == '{' ? LatexLexer.CloseBrace(code, at, end) : code.IndexOf(code[at], at + 1, end - at - 1);
            return close < 0 ? at : close + 1;
        }

        private int Environment(string what, int at, int next, int end)
        {
            var found = LatexLexer.Arguments(code, ref next, end, "m");
            Add("\n", at, next);
            if (what == "end" || found[0] is not { } range)
            {
                return next;
            }

            var name = code[range].Trim();
            if (LatexCommands.Verbatim.Contains(name) || LatexCheck.Mathematical.Contains(name) || LatexCheck.Foreign.Contains(name) || LatexCommands.DrawingEnvironments.Contains(name))
            {
                var close = code.IndexOf($"\\end{{{name}}}", next, end - next, StringComparison.Ordinal);
                return Skip(at, close < 0 ? end : close, end);
            }

            // El nombre de un teorema va entre corchetes y se lee; lo demás son medidas, columnas y opciones.
            return LatexCommands.Tables.TryGetValue(name, out var signature) ? After(next, end, signature + "m")
                : LatexCommands.Transparent.TryGetValue(name, out signature) ? After(next, end, signature)
                : next < end && code[next] == '{' ? Adjacent(next, end)
                : next;
        }
    }
}
