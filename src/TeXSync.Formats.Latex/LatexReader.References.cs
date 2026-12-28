using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Lo que LaTeX numera y cita: etiquetas, referencias, leyendas, teoremas, notas, citas e índices. Lo que se ve sale del
// modelo (campos); en el archivo son elementos sin ancho, así que nunca lo cambian.
internal sealed partial class LatexReader
{
    /// <summary>Teorema declarado con <c>\newtheorem</c>.</summary>
    /// <param name="Title">Cómo se llama.</param>
    /// <param name="Counter">Secuencia que lo numera, que puede ser la de otro; <c>null</c> si no se numera.</param>
    /// <param name="Within">Título que reinicia la cuenta, o vacío.</param>
    /// <param name="Italic">Su texto va en cursiva.</param>
    private sealed record Theorem(string Title, string? Counter, string Within, bool Italic);

    /// <summary>Etiqueta leída que aún no tiene sitio. <paramref name="Here"/>: marca su propio párrafo, no lo último numerado.</summary>
    private readonly record struct PendingLabel(string Key, bool Here);

    // Clases de los trozos de una referencia cuyo texto depende de a qué apunta.
    private const string CapitalReference = "refName";
    private const string LowerReference = "refname";
    private const string OpenReference = "ref(";
    private const string CloseReference = "ref)";

    private readonly List<PendingLabel> _labels = [];

    /// <summary>Subfiguras: su letra y la leyenda de la figura que las contiene.</summary>
    private readonly Dictionary<string, (string Letter, SourceBlock? Caption)> _subLabels = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Prefijo (<c>Teorema 1.</c>) del próximo párrafo.</summary>
    private List<Inline>? _prefix;

    /// <summary>Lo último que LaTeX numeró en el grupo actual: a eso apunta <c>\label</c>.</summary>
    private SourceBlock? _numbered;

    private int _subEquation; // 0: fuera de subequations; n: la siguiente es la n-ésima.
    private string? _subEquationLabel;
    private string _equationWithin = string.Empty;
    private int _contentsDepth = 3;
    private int _marks;

    private LatexWords Words => field ??= LatexWords.For(_language);

    private string Word(string macro, string standard) =>
        _macros.TryGetValue(macro, out var own) ? LatexLexer.PlainText(own.Body, 0, own.Body.Length) : standard;

    private string FigureName => Word("figurename", Words.Figure);

    private string TableName => Word("tablename", _s.Contains("es-tabla", StringComparison.Ordinal) ? "Tabla" : Words.Table);

    private string BibliographyTitle => _source.HeadingCommands[0] == "chapter" ? Word("bibname", Words.Bibliography) : Word("refname", Words.References);

    /// <summary>Nivel de título del modelo que corresponde a un contador (<c>section</c>); 0 si no es de un título.</summary>
    private int LevelOf(string counter) => Array.IndexOf(_source.HeadingCommands, counter) + 1;

    /// <summary>Inserta en un párrafo ya leído elementos que no están escritos en el archivo.</summary>
    private void Insert(SourceBlock block, int index, int position, params ReadOnlySpan<Inline> nodes)
    {
        foreach (var node in nodes)
        {
            var item = new SourceInline { Node = node, Scope = null, Start = position, End = position, Ambient = block.Ambient, Siblings = block.Inlines };
            item.Node = _source.Register(node, item);
            block.Inlines.Insert(index++, item);
        }

        for (var i = 0; i < block.Inlines.Count; i++)
        {
            block.Inlines[i].Index = i;
        }

        var paragraph = (Paragraph)block.Node with { Inlines = [.. block.Inlines.Select(i => (Inline)i.Node)] };
        block.Node = paragraph with { Origin = new Origin(block.Node.Origin!.Key, paragraph.Fingerprint) };
    }

    /// <summary>Termina un párrafo recién leído: su prefijo, si es lo último numerado, y las etiquetas que esperaban.</summary>
    private void Complete(SourceBlock block, bool numbered)
    {
        if (_prefix is { } prefix && block.Node is Paragraph)
        {
            Insert(block, 0, block.Start, [.. prefix]);
            numbered |= prefix.Exists(p => p.Field is not null);
            _prefix = null;
        }

        _numbered = numbered ? block : _numbered;
        foreach (var label in _labels)
        {
            Attach(label.Key, label.Here ? block : _numbered ?? block);
        }

        _labels.Clear();
    }

    /// <summary>Marca con una etiqueta el número de un párrafo (el de su leyenda o teorema) o el párrafo entero.</summary>
    private void Attach(string key, SourceBlock block)
    {
        if (key.Length == 0 || block.Node is not Paragraph paragraph || paragraph.Inlines.Length != block.Inlines.Count)
        {
            return;
        }

        var items = block.Inlines;
        bool Counts(SourceInline item, bool heading) =>
            item.Start == item.End && FieldCode.Parse(((Inline)item.Node).Field)?.Name is var name && (name == "SEQ" || (heading && name == "STYLEREF"));
        var first = items.FindIndex(i => Counts(i, heading: true));
        var last = items.FindLastIndex(i => Counts(i, heading: false));
        if (first < 0 || last < 0)
        {
            (first, last) = (0, items.Count - 1);
        }

        // El texto de un título está donde se define, y no en su \maketitle.
        var start = block.Remote is { } range ? items.Count > 0 ? items[0].Start : LatexLexer.Blank(_s, range.Start.Value, range.End.Value) : block.Start;
        var end = block.Remote is null ? Math.Max(block.Start, block.End) : items.Count > 0 ? items[^1].End : start;
        Insert(block, last + 1, last == items.Count - 1 ? end : items[last].End, new Bookmark(key, IsEnd: true));
        Insert(block, first, first == 0 ? start : items[first].Start, new Bookmark(key));
    }

    /// <summary>Un número contado: el campo de la secuencia, con el del título que la reinicia delante.</summary>
    private static List<Inline> Number(string sequence, int within, RunFormat format)
    {
        if (within <= 0)
        {
            return [new TextRun(string.Empty, format) { Field = $"SEQ {sequence} \\* ARABIC" }];
        }

        var level = within.ToString(CultureInfo.InvariantCulture);
        return
        [
            new TextRun(string.Empty, format) { Field = $"STYLEREF {level} \\s" },
            new PreservedInline("number", ".") { Format = format },
            new TextRun(string.Empty, format) { Field = $"SEQ {sequence} \\* ARABIC \\s {level}" },
        ];
    }

    /// <summary>Nombre de una secuencia en un campo: una sola palabra.</summary>
    private static string Sequence(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    /// <summary>«Figura 1: » delante de una leyenda, según el flotante donde está; «(a) » en una subfigura.</summary>
    private List<Inline> CaptionPrefix(string kind, string? letter)
    {
        if (letter is not null)
        {
            return [new PreservedInline("caption", $"({letter}) ")];
        }

        var name = kind.Contains("table", StringComparison.Ordinal) ? TableName : FigureName;
        var look = new RunFormat(Bold: _captionLabelBold, Italic: _captionLabelItalic);
        var separator = CaptionSeparator().Match(_s) is { Success: true } match
            ? match.Groups[1].Value switch { "period" => ". ", "space" => " ", "quad" => "\u2003", "endash" => " – ", _ => ": " }
            : ": ";
        return
        [
            new PreservedInline("caption", name + " ") { Format = look },
            .. Number(Sequence(name), _source.HeadingCommands[0] == "chapter" ? 1 : 0, look),
            new PreservedInline("caption", separator) { Format = look },
        ];
    }

    [GeneratedRegex(@"labelsep\s*=\s*(\w+)")]
    private static partial Regex CaptionSeparator();

    private List<Inline> TheoremPrefix(Theorem theorem, string name)
    {
        var bold = new RunFormat(Bold: true);
        var ams = LatexWriter.IsLoaded(_s, "amsthm") || LatexWriter.IsLoaded(_s, "ntheorem");
        var prefix = new List<Inline> { new PreservedInline("theorem", theorem.Title + (theorem.Counter is null ? string.Empty : " ")) { Format = bold } };
        if (theorem.Counter is { } counter)
        {
            prefix.AddRange(Number(Sequence(counter), LevelOf(theorem.Within), bold));
        }

        if (name.Length > 0)
        {
            prefix.Add(new PreservedInline("theorem", $" ({name})") { Format = ams ? default : bold });
        }

        prefix.Add(new PreservedInline("theorem", ams ? ". " : " ") { Format = bold });
        return prefix;
    }

    // ---------------------------------------------------------------- Referencias, citas y notas en el texto

    /// <summary>
    /// Una orden que muestra campos o una nota. El elemento <paramref name="owner"/> se queda con su texto en el archivo.
    /// Vacío si <paramref name="name"/> no es una de ellas.
    /// </summary>
    private List<Inline> Fielded(string name, ref int next, int end, RunFormat format, out int owner)
    {
        owner = 0;
        var nodes = new List<Inline>();
        PreservedInline Text(string kind, string text) => new(kind, text) { Format = format };
        TextRun Run(string field) => new(string.Empty, format) { Field = field };
        string[] Keys(Range? range) => range is { } r ? _s[r].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [];

        switch (name)
        {
            case "pageref" when LatexLexer.Is(_s, next, end, "{LastPage}"):
                next += "{LastPage}".Length;
                return [new TextRun("1", format) { Field = "NUMPAGES" }];

            case "PreviousTotalPages":
                next = AfterCommand(next, end);
                return [new TextRun("1", format) { Field = "NUMPAGES" }];

            case "sectionpages":
                LatexLexer.Arguments(_s, ref next, end, "m");
                return [new TextRun("1", format) { Field = "SECTIONPAGES" }];

            case "romannumeral" when LatexLexer.Is(_s, next, end, "\\PreviousTotalPages") || LatexLexer.Is(_s, next, end, "\\sectionpages"):
                var total = LatexLexer.Command(_s, next, end, out next);
                return [Fielded(total, ref next, end, format, out _)[0] with { Field = (total == "sectionpages" ? "SECTIONPAGES" : "NUMPAGES") + " \\* roman" }];

            case "arabic" or "roman" or "Roman" or "alph" or "Alph" when LatexLexer.Is(_s, next, end, "{page}"):
                next += "{page}".Length;
                return [new TextRun("1", format) { Field = "PAGE \\* " + name switch { "arabic" => "Arabic", "roman" => "roman", "Roman" => "ROMAN", "alph" => "alphabetic", _ => "ALPHABETIC" } }];

            case "ref" or "pageref" or "nameref" or "eqref" or "autoref" or "cref" or "Cref" or "vref" or "cpageref" or "autopageref":
                var keys = Keys(LatexLexer.Arguments(_s, ref next, end, "*m")[1]);
                var clever = name is "cref" or "Cref";
                var page = name is "pageref" or "cpageref" or "autopageref";
                for (var i = 0; i < (clever || name == "cpageref" ? keys.Length : Math.Min(1, keys.Length)); i++)
                {
                    if (i > 0)
                    {
                        nodes.Add(Text("ref", i == keys.Length - 1 ? $" {Words.And} " : ", "));
                    }
                    else if (name is "autoref" or "vref" || clever)
                    {
                        nodes.Add(Text(name is "Cref" or "autoref" ? CapitalReference : LowerReference, string.Empty));
                    }
                    else if (name is "cpageref" or "autopageref")
                    {
                        nodes.Add(Text("ref", Words.Page + "\u00A0"));
                    }

                    if (name == "eqref" || clever)
                    {
                        nodes.Add(clever ? Text(OpenReference, string.Empty) : Text("ref", "("));
                    }

                    owner = i == 0 ? nodes.Count : owner;
                    nodes.Add(Run(page ? $"PAGEREF {keys[i]} \\h" : $"REF {keys[i]} {(name == "nameref" ? string.Empty : "\\r ")}\\h"));
                    if (name == "eqref" || clever)
                    {
                        nodes.Add(clever ? Text(CloseReference, string.Empty) : Text("ref", ")"));
                    }
                }

                return nodes.Count > 0 ? nodes : [Text("ref", "??")];

            case "renewcommand" or "addtocounter" or "refstepcounter" or "stepcounter":
                // Cambian lo que viene después; la orden se conserva como cualquier otra.
                var after = next;
                var counter = LatexLexer.Arguments(_s, ref after, end, name == "renewcommand" ? "*mom" : "m");
                if (name == "renewcommand" && counter[1] is { } command && _s[command].Trim() == "\\thefootnote")
                {
                    _noteMark = counter[3] is { } symbol ? _s[symbol] : null;
                }
                else if (name == "addtocounter" && counter[0] is { } reset && _s[reset] == "footnote")
                {
                    _noteMark = null;
                }
                else if (name.EndsWith("stepcounter", StringComparison.Ordinal))
                {
                    _stepped = counter[0] is { } own ? _s[own].Trim() : null;
                }

                return nodes;

            case "arabic" when _stepped is { } stepped && LatexLexer.Is(_s, next, end, "{" + stepped + "}"):
                next += stepped.Length + 2;
                _stepped = null;
                return [Run($"SEQ {stepped} \\* ARABIC")];

            case ['t', 'h', 'e', .. var shown] when shown.Length > 0 && shown == _stepped:
                _stepped = null;
                return [Run($"SEQ {shown} \\* ARABIC")];

            case ['t', 'h', 'e', .. var title] when Array.IndexOf(_source.HeadingCommands, title) is >= 0 and var level:
                return [Run(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"STYLEREF {level + 1} \\s"))];

            case "footnotetext":
                LatexLexer.Arguments(_s, ref next, end, "om");
                return [Text(name, string.Empty)]; // Su texto está en la llamada, \footnotemark.

            case "footnote" or "thanks" or "footnotemark" or "endnote":
                var note = LatexLexer.Arguments(_s, ref next, end, name == "footnotemark" ? "o" : "om");
                var content = name == "footnotemark" ? NoteText(next, note[0]) : note[1];
                if (name == "footnotemark" && content is null && note[0] is { } repeated)
                {
                    // La llamada a una nota que ya está en otro sitio.
                    var mark = _s[repeated].Trim();
                    return [Text(name, _marks > 0 && int.TryParse(mark, out var n) && n > 0 ? Mark(n - 1) : Superscript(mark))];
                }

                return
                [
                    new Note([new Paragraph("FootnoteText", content is { } range ? Nested(range) : [])], AtEnd: name == "endnote")
                    {
                        Mark = name == "thanks" || (_noteMark?.Contains("\\fnsymbol", StringComparison.Ordinal) ?? false) ? Mark(_marks++)
                            : _noteMark is { } hand && !hand.Contains("{footnote}", StringComparison.Ordinal) ? LatexLexer.PlainText(hand, 0, hand.Length) : null,
                    },
                ];
        }

        if (!name.Contains("cite", StringComparison.OrdinalIgnoreCase) || LatexCommands.Invisible.ContainsKey(name))
        {
            return nodes;
        }

        var cite = LatexLexer.Arguments(_s, ref next, end, "*oom");
        var cited = Keys(cite[3]);
        if (AuthorYear && AuthorYearCitation(name, cite[0] is not null, cite[1], cite[2], cited) is { } said)
        {
            return [Text(PreservedInline.Citation, said)];
        }

        nodes.Add(Text(PreservedInline.Citation, "["));
        for (var i = 0; i < cited.Length; i++)
        {
            if (i > 0)
            {
                nodes.Add(Text(PreservedInline.Citation, ", "));
            }

            owner = i == 0 ? nodes.Count : owner;
            // Con lista propia, una clave que no está en ella se ve «??» como en LaTeX, y se escribe igual.
            nodes.Add(_references.Contains(cited[i]) || _references.Count > 0 ? Run($"REF {cited[i]} \\r \\h") : Text(PreservedInline.Citation, cited[i]));
        }

        if ((cite[2] ?? cite[1]) is { } detail)
        {
            nodes.Add(Text(PreservedInline.Citation, ", " + LatexLexer.PlainText(_s, detail.Start.Value, detail.End.Value)));
        }

        nodes.Add(Text(PreservedInline.Citation, "]"));
        return nodes;
    }

    /// <summary>
    /// Una cita de natbib en autor y año, como la pone LaTeX: <c>\citet</c> «Pérez et al. (2010)», <c>\citep</c>
    /// «(Pérez et al., 2010)», <c>\citealt</c>, <c>\citealp</c>, <c>\citeauthor</c>, <c>\citeyear</c> y
    /// <c>\citeyearpar</c>; con asterisco, la lista entera de autores, y con mayúscula, el primer autor también. <c>null</c>
    /// si es otra orden o falta la etiqueta de alguna clave: se cita con números.
    /// </summary>
    private string? AuthorYearCitation(string name, bool star, Range? first, Range? second, string[] keys)
    {
        var kind = name.ToLowerInvariant();
        if (kind is not ("cite" or "citet" or "citep" or "citealt" or "citealp" or "citeauthor" or "citeyear" or "citeyearpar") || keys.Length == 0)
        {
            return null;
        }

        var entries = new List<(string Author, string Year)>();
        foreach (var key in keys)
        {
            if (!_bibLabels.TryGetValue(key, out var label) || NatbibLabel().Match(label) is not { Success: true } parts)
            {
                return null;
            }

            var author = star && parts.Groups["long"].Value.Trim() is { Length: > 0 } whole ? whole : parts.Groups["short"].Value.Trim();
            entries.Add((author, parts.Groups["year"].Value.Trim()));
        }

        if (char.IsUpper(name[0]))
        {
            entries[0] = (string.Concat(entries[0].Author[..1].ToUpper(CultureInfo.CurrentCulture), entries[0].Author.AsSpan(1)), entries[0].Year);
        }

        string? Plain(Range? range) => range is { } r && LatexLexer.PlainText(_s, r.Start.Value, r.End.Value).Trim() is { Length: > 0 } text ? text : null;
        var (pre, post) = second is not null ? (Plain(first), Plain(second)) : (null, Plain(first));
        var parenthesis = kind is "citep" or "citeyearpar";
        var cited = entries.Select((e, i) => kind switch
        {
            "citeauthor" => e.Author,
            "citeyear" or "citeyearpar" => e.Year,
            "citep" or "citealp" => e.Author + ", " + e.Year,
            "citealt" => e.Author + " " + e.Year,

            // \citet: la nota va dentro del paréntesis del último año.
            _ => e.Author + " (" + e.Year + (i == entries.Count - 1 && post is not null ? ", " + post : string.Empty) + ")",
        });
        var text = (pre is null ? string.Empty : pre + " ") + string.Join("; ", cited)
            + (post is not null && kind is not ("cite" or "citet") ? ", " + post : string.Empty);
        return parenthesis ? "(" + text + ")" : text;
    }

    /// <summary>Etiqueta de natbib: corta, año entre paréntesis y, opcional, la lista entera de autores.</summary>
    [GeneratedRegex(@"^(?<short>[^()]*)\((?<year>[^()]*)\)(?<long>.*)$", RegexOptions.Singleline)]
    private static partial Regex NatbibLabel();

    /// <summary>La entrada de <c>\index{clave@término!subtérmino|formato}</c>; <c>null</c> si abre o cierra un intervalo de páginas.</summary>
    private IndexEntry? IndexTerm(string text)
    {
        var levels = new List<string>();
        var level = new System.Text.StringBuilder();
        var (depth, i) = (0, 0);
        for (; i < text.Length && (text[i] != '|' || depth > 0); i++)
        {
            var c = text[i];
            depth += c == '{' ? 1 : c == '}' ? -1 : 0;
            if (c == '\\' && i + 1 < text.Length)
            {
                level.Append(c).Append(text[++i]);
            }
            else if (c == '"' && i + 1 < text.Length)
            {
                level.Append(text[++i]);
            }
            else if (c == '@' && depth == 0)
            {
                level.Clear(); // Lo anterior es la clave con que se ordena.
            }
            else if (c == '!' && depth == 0)
            {
                levels.Add(level.ToString());
                level.Clear();
            }
            else
            {
                level.Append(c);
            }
        }

        levels.Add(level.ToString());
        var place = i < text.Length ? text[(i + 1)..].Trim() : string.Empty;
        var term = string.Join(':', levels.Select(l => LatexLexer.PlainText(l, 0, l.Length).Trim()));
        if (place is ['(' or ')', ..] || term.Trim(':').Length == 0)
        {
            return null;
        }

        var see = place.StartsWith("see{", StringComparison.Ordinal) && LatexLexer.CloseBrace(place, 3, place.Length) is > 0 and var close ? LatexLexer.PlainText(place, 4, close) : null;
        return new IndexEntry(term) { See = see is null ? null : Words.See + " " + see, BoldPage = place == "textbf", ItalicPage = place == "textit" };
    }

    /// <summary>Lo que <c>\thefootnote</c> pone en lugar del número.</summary>
    private string? _noteMark;

    /// <summary>Contador que se acaba de avanzar y aún no se ha escrito.</summary>
    private string? _stepped;

    /// <summary>Marcas de <c>\thanks</c>: asterisco, cruz, cruz doble...</summary>
    private static string Mark(int n) => ((string[])["*", "†", "‡", "§", "¶", "‖"])[n % 6];

    private ImmutableArray<Inline> Nested(Range range) =>
        [.. ReadInlines(LatexLexer.Blank(_s, range.Start.Value, range.End.Value), range.End.Value, default, single: true).Inlines.Select(i => (Inline)i.Node)];

    /// <summary>Texto que <c>\footnotetext</c> da a la llamada que está antes de él.</summary>
    private Range? NoteText(int at, Range? number)
    {
        const string command = "\\footnotetext";
        at = _s.IndexOf(command, at, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        at += command.Length;
        var text = LatexLexer.Arguments(_s, ref at, _s.Length, "om");
        return number is null || (text[0] is { } own && _s[own].Trim() == _s[number.Value].Trim()) ? text[1] : NoteText(at, number);
    }

    // ---------------------------------------------------------------- Números de las ecuaciones

    /// <summary>Números de los renglones de una fórmula de bloque: el contado, la marca de <c>\tag</c> o ninguno.</summary>
    private ImmutableArray<EquationNumber?> EquationNumbers(string? environment, int at, int end)
    {
        var numbered = environment is not null && !environment.EndsWith('*') && environment is not ("displaymath" or "math");
        var text = Expand(_s[at..end], 0); // \newcommand\numberthis{\addtocounter{equation}{1}\tag{\theequation}}
        if (!numbered && !text.Contains("\\tag", StringComparison.Ordinal) && !text.Contains("eqno", StringComparison.Ordinal))
        {
            return [];
        }

        var each = environment is not null && LatexCommands.Formulas[environment] is not null && !environment.StartsWith("multline", StringComparison.Ordinal);
        ImmutableArray<EquationNumber?> numbers = each ? [.. Equation.RowsOf(text).Select(row => EquationNumberOf(row, numbered))] : [EquationNumberOf(text, numbered)];
        return numbers.Any(n => n is not null) ? numbers : [];
    }

    private EquationNumber? EquationNumberOf(string row, bool numbered)
    {
        string? label = null;
        string? tag = null;
        for (var i = 0; i < row.Length;)
        {
            if (row[i] != '\\')
            {
                i = row[i] == '%' ? LatexLexer.Comment(row, i, row.Length) : i + 1;
                continue;
            }

            switch (LatexLexer.Command(row, i, row.Length, out i))
            {
                case "label":
                    label ??= LatexLexer.Arguments(row, ref i, row.Length, "m")[0] is { } key ? row[key].Trim() : null;
                    break;
                case "tag":
                    tag = LatexLexer.Arguments(row, ref i, row.Length, "*m")[1] is { } mark ? LatexLexer.PlainText(row, mark.Start.Value, mark.End.Value) : null;
                    if (tag?.Length == 0 && row.Contains("\\theequation", StringComparison.Ordinal))
                    {
                        (tag, numbered) = (null, true); // El número que tocaba.
                    }

                    break;
                case "eqno" or "leqno":
                    tag = LatexLexer.PlainText(row, i, row.Length).Trim('(', ')', ' ');
                    i = row.Length;
                    break;
                case "nonumber" or "notag":
                    numbered = false;
                    break;
            }
        }

        if (tag is not null)
        {
            return new EquationNumber(tag, label) { Automatic = false };
        }

        if (!numbered)
        {
            return null;
        }

        var number = new EquationNumber(string.Empty, label) { Within = LevelOf(_equationWithin), Part = _subEquation, Group = _subEquationLabel };
        _subEquation += _subEquation > 0 ? 1 : 0;
        _subEquationLabel = null;
        return number;
    }

    // ---------------------------------------------------------------- Al terminar de leer

    /// <summary>
    /// Con todo leído ya se sabe a qué apunta cada referencia: decide cómo se cita, pone el nombre que usan
    /// <c>\autoref</c> y <c>\cref</c> y calcula los números y el índice.
    /// </summary>
    private Document Resolve(Document document)
    {
        var index = new ReferenceIndex(document, live: true);
        document = document with { Blocks = [.. document.Blocks.Select(b => Resolve(b, index))], LiveFields = true };
        return Fields.Update(document).Document;
    }

    private Block Resolve(Block block, ReferenceIndex index)
    {
        switch (block)
        {
            case Table table:
                return table with { Rows = [.. table.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c with { Blocks = [.. c.Blocks.Select(b => Resolve(b, index))] })] })] };

            case Paragraph paragraph when paragraph.Inlines.Any(i => i is Note || i.Field?.StartsWith("REF", StringComparison.Ordinal) == true):
                var inlines = paragraph.Inlines.ToBuilder();
                for (var i = 0; i < inlines.Count; i++)
                {
                    if (inlines[i] is Note note)
                    {
                        inlines[i] = note with { Blocks = [.. note.Blocks.Select(b => Resolve(b, index))] };
                    }
                    else if (inlines[i] is TextRun { Field: { } field } run && FieldCode.Parse(field) is { Name: "REF", ByNumber: true } code)
                    {
                        Resolve(inlines, i, run, code.Argument, index);
                    }
                }

                return paragraph with { Inlines = inlines.ToImmutable() };

            default:
                return block;
        }
    }

    /// <summary>Decide cómo se ve la referencia del elemento <paramref name="i"/> y los trozos que la rodean.</summary>
    private void Resolve(ImmutableArray<Inline>.Builder inlines, int i, TextRun run, string label, ReferenceIndex index)
    {
        if (_subLabels.TryGetValue(label, out var sub))
        {
            var number = index.Captions.Values.SelectMany(c => c).FirstOrDefault(c => c.Paragraph.Origin is { } origin && origin.Key == sub.Caption?.Node.Origin?.Key)?.Number;
            inlines[i] = new PreservedInline("ref", number + sub.Letter) { Format = run.Format, Origin = run.Origin, Wrapper = run.Wrapper };
        }

        if (index.Targets.GetValueOrDefault(label) is not { } target)
        {
            return;
        }

        if (target.Number is not null && inlines[i] is TextRun)
        {
            inlines[i] = run with { Field = $"REF {label} \\h" };
        }

        for (var p = Math.Max(0, i - 2); p < Math.Min(inlines.Count, i + 2); p++)
        {
            if (inlines[p] is PreservedInline { Text.Length: 0 } word)
            {
                inlines[p] = word.Kind switch
                {
                    CapitalReference when p < i => word with { Text = NameOf(target) + "\u00A0" },
                    LowerReference when p < i => word with { Text = NameOf(target).ToLowerInvariant() + "\u00A0" },
                    OpenReference when p < i && target.IsEquation => word with { Text = "(" },
                    CloseReference when p > i && target.IsEquation => word with { Text = ")" },
                    _ => word,
                };
            }
        }
    }

    private string NameOf(ReferenceTarget target)
    {
        if (target.IsEquation)
        {
            return Words.Equation;
        }

        if (target.Number is not null)
        {
            // El nombre que lleva delante: «Figura 1», «Teorema 2».
            return target.Paragraph.Inlines.FirstOrDefault(i => i is PreservedInline { Kind: "caption" or "theorem" })?.PlainText.Trim() ?? Words.Theorem;
        }

        return target.Paragraph.StyleId?.StartsWith("Heading", StringComparison.Ordinal) == true ? Words.Section : Words.Item;
    }
}
