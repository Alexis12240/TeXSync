using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Lo que se cita y se calcula: etiquetas, referencias, citas, vínculos, notas, leyendas, ecuaciones numeradas, índices y
// bibliografía. Se escriben con las órdenes de LaTeX que los calculan, no con el texto que mostraban.
internal sealed partial class LatexWriter
{
    private static readonly HashSet<string> FigureNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Figure", "Figura", "Fig", "Fig.", "Abbildung", "Ilustración", "Illustration", "Illustrazione", "Ilustração", "Il·lustració", "Imagen", "Image",
    };

    private static readonly HashSet<string> TableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Table", "Tabla", "Cuadro", "Tabelle", "Tableau", "Tabella", "Tabela", "Taula", "Táboa",
    };

    private ReferenceIndex? _index;
    private HashSet<string>? _referenced;

    /// <summary>Elementos de lista que van en <c>thebibliography</c>, con su clave.</summary>
    private readonly Dictionary<Paragraph, string> _bibliography = new(ReferenceEqualityComparer.Instance);

    /// <summary>Órdenes del preámbulo y del principio del cuerpo que piden las piezas ya escritas.</summary>
    private readonly List<string> _definitions = [];
    private readonly List<string> _opening = [];

    private bool _numbersHeadings;
    private bool _hasHeadings;
    private bool _hasContents;
    private int _headingSequence = int.MinValue;

    private ReferenceIndex Index => _index ??= new ReferenceIndex(_document, live: false);

    /// <summary>Lo que hay que saber del documento entero antes de escribirlo.</summary>
    private void Survey()
    {
        var deepest = 0;
        for (var i = 0; i < _document.Blocks.Length; i++)
        {
            if (_document.Blocks[i] is not Paragraph paragraph)
            {
                continue;
            }

            _hasContents |= IsContents(paragraph);
            if (_styles.Resolve(paragraph) is { HeadingLevel: { } level } style)
            {
                _hasHeadings |= style.UnlistedLevel is null && !paragraph.Unlisted;
                if (IsNumbered(paragraph))
                {
                    _numbersHeadings = true;
                    deepest = Math.Max(deepest, Math.Min(level, 5));
                }
            }

            // Una lista «[1]» tras su título es la bibliografía.
            if (IsReference(paragraph) && i > 0 && _document.Blocks[i - 1] is Paragraph title && HeadingOf(title) is not null && !IsNumbered(title) && title.PlainText.Trim().Length > 0)
            {
                var list = _styles.ListOf(paragraph)!.Value.List;
                for (; i < _document.Blocks.Length && _document.Blocks[i] is Paragraph item && IsReference(item) && _styles.ListOf(item)!.Value.List == list; i++)
                {
                    var key = item.Inlines.OfType<Bookmark>().Where(b => !b.IsEnd).Select(b => b.Name).OrderByDescending(Referenced.Contains).FirstOrDefault();
                    _bibliography[item] = key is null ? Invariant($"ref{_bibliography.Count + 1}") : LabelName(key);
                }

                i--;
            }
        }

        if (_hasHeadings && !_numbersHeadings)
        {
            // Ningún título lleva número: así siguen siendo títulos del índice, no \section*.
            Define("\\setcounter{secnumdepth}{0}");
        }
        else if (deepest > 3)
        {
            Define(Invariant($"\\setcounter{{secnumdepth}}{{{deepest}}}"));
        }
    }

    private bool IsNumbered(Paragraph paragraph) =>
        _styles.ListOf(paragraph) is { } item && (_styles.Lists.GetValueOrDefault(item.List)?.IsNumbered(item.Level) ?? false);

    /// <summary>Elemento de una lista numerada «[1]», como las de bibliografía.</summary>
    private bool IsReference(Paragraph paragraph) =>
        _styles.ListOf(paragraph) is { Level: 0 } item && _styles.Lists.GetValueOrDefault(item.List)?.Level(0) is { Text: "[%1]", Format: NumberFormat.Arabic };

    private static bool IsContents(Block block) => FieldCode.Parse(block.Field) is { IsList: true };

    /// <summary>Nivel de un título, salga o no en el índice.</summary>
    private int? HeadingOf(Paragraph paragraph)
    {
        var style = _styles.Resolve(paragraph);
        return (style.HeadingLevel ?? style.UnlistedLevel) is >= 1 and <= 5 and var level ? level : null;
    }

    // ---------------------------------------------------------------- Etiquetas

    /// <summary>Marcadores que cita el documento fuera de sus índices.</summary>
    private HashSet<string> Referenced
    {
        get
        {
            if (_referenced is null)
            {
                _referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Collect(_document.Blocks);
            }

            return _referenced;

            void Collect(IEnumerable<Block> blocks)
            {
                foreach (var block in blocks)
                {
                    if (block is Table table)
                    {
                        Collect(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks));
                    }
                    else if (block is Paragraph paragraph && !IsContents(block))
                    {
                        foreach (var inline in paragraph.Inlines)
                        {
                            if (FieldCode.Parse(inline.Field) is { Name: "REF" or "PAGEREF" } code)
                            {
                                _referenced!.Add(code.Argument);
                            }

                            if (LinkTarget(inline) is ['#', .. var mark])
                            {
                                _referenced!.Add(mark);
                            }

                            if (inline is Note note)
                            {
                                Collect(note.Blocks);
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>A dónde lleva un elemento, por su vínculo o por el campo <c>HYPERLINK</c> que lo contiene.</summary>
    private static string? LinkTarget(Inline inline)
    {
        for (var wrapper = inline.Wrapper; wrapper is not null; wrapper = wrapper.Outer)
        {
            if (wrapper.Target is { Length: > 1 } target)
            {
                return target;
            }
        }

        return FieldCode.Parse(inline.Field) is { Name: "HYPERLINK" } code
            ? code.Argument.Length > 0 ? code.Argument : code.Value('l') is { Length: > 0 } mark ? "#" + mark : null
            : null;
    }

    private static string LabelName(string name) => string.Concat(name.Select(c => c is '\\' or '{' or '}' or '%' or '#' or '~' or '$' or '&' or '^' or ',' or ' ' ? '-' : c));

    /// <summary>Un marcador se escribe si se cita o si tiene nombre propio: los que Word pone solo (<c>_Toc…</c>) no.</summary>
    private bool IsWanted(string name) => Referenced.Contains(name) || !name.StartsWith('_');

    /// <summary>Las etiquetas de los marcadores que se abren en un título, una leyenda o un elemento numerado.</summary>
    private string Labels(IEnumerable<Inline> inlines) =>
        string.Concat(inlines.OfType<Bookmark>().Where(b => !b.IsEnd && IsWanted(b.Name)).Select(b => "\\label{" + LabelName(b.Name) + "}"));

    private static ImmutableArray<Inline> WithoutMarks(ImmutableArray<Inline> inlines) => inlines.Any(i => i is Bookmark or IndexEntry) ? [.. inlines.Where(i => i is not (Bookmark or IndexEntry))] : inlines;

    private string Anchor(Bookmark bookmark)
    {
        if (bookmark.IsEnd || !IsWanted(bookmark.Name))
        {
            return string.Empty;
        }

        UseLinks();
        return "\\phantomsection\\label{" + LabelName(bookmark.Name) + "}";
    }

    private void UseLinks() => Use("hyperref", "hidelinks");

    // ---------------------------------------------------------------- Campos

    /// <summary>La orden que calcula el campo de <paramref name="run"/>; <c>null</c> si no la hay y se escribe su texto.</summary>
    /// <param name="text">Su resultado completo, que puede ir en varios fragmentos.</param>
    private string? Field(TextRun run, string text, string tab, bool heading)
    {
        var code = FieldCode.Parse(run.Field);
        switch (code?.Name)
        {
            case "PAGE":
                return code.Format is { } format ? PageCounter(format) : "\\thepage{}";
            case "NUMPAGES":
                return PageTotal(section: false, code.Format);
            case "SECTIONPAGES" when WritesSections:
                return PageTotal(section: true, code.Format);
            case "PAGEREF" when Index.Targets.ContainsKey(code.Argument):
                return "\\pageref{" + LabelName(code.Argument) + "}";
            case "REF" when Index.Targets.TryGetValue(code.Argument, out var target):
                return Reference(code, target, text, tab, heading);
            case "STYLEREF" when code.Has('s') && int.TryParse(code.Argument, out var level) && level is >= 1 and <= 5 && _numbersHeadings:
                return "\\the" + HeadingCommand(level) + "{}";
            case "SEQ" when code.Argument.Length > 0 && Source is null:
                return Counted(code);
            case CitationRequest.FieldName when CitationRequest.Parse(run.Field) is { } request:
                return Cite(request);
            default:
                return null;
        }
    }

    private string Reference(FieldCode code, ReferenceTarget target, string text, string tab, bool heading)
    {
        var label = LabelName(code.Argument);
        if (target.IsEquation)
        {
            Use("amsmath");
            return text.TrimStart().StartsWith('(') ? "\\eqref{" + label + "}" : "\\ref{" + label + "}";
        }

        if (_bibliography.TryGetValue(target.Paragraph, out var key))
        {
            return "\\cite{" + key + "}";
        }

        if (Source is not null && IsReference(target.Paragraph))
        {
            return "\\cite{" + label + "}";
        }

        if (code.ByNumber && target.Label is not null)
        {
            return "\\ref{" + label + "}";
        }

        // «Figura 2» con el número de la leyenda: la palabra queda como texto.
        if (target.Number is { Length: > 0 } number && text.Length <= number.Length + 30 && text.LastIndexOf(number, StringComparison.Ordinal) is >= 0 and var at)
        {
            return Text(text[..at], tab, heading) + "\\ref{" + label + "}" + Text(text[(at + number.Length)..], tab, heading);
        }

        if (text.Length == 0 || heading)
        {
            return Text(text, tab, heading);
        }

        UseLinks();
        return "\\hyperref[" + label + "]{" + Text(text, tab, heading) + "}";
    }

    private string HeadingCommand(int level) => (Source?.HeadingCommands ?? SectionCommands)[level - 1];

    /// <summary>Un número de una secuencia propia (teoremas, listados...), con su contador.</summary>
    private string Counted(FieldCode code)
    {
        // Los contadores de LaTeX solo llevan letras: las cifras del nombre se pasan a letras.
        var counter = string.Concat(code.Argument.Normalize(NormalizationForm.FormD).Where(char.IsAsciiLetterOrDigit).Select(c => char.IsAsciiDigit(c) ? (char)('a' + c - '0') : char.ToLowerInvariant(c)));
        counter = counter.StartsWith("seq", StringComparison.Ordinal) ? counter : "seq" + counter; // Nunca el de una orden de LaTeX.
        if (!_definitions.Exists(d => d.StartsWith("\\newcounter{" + counter + "}", StringComparison.Ordinal)))
        {
            var within = int.TryParse(code.Value('s'), out var level) && level is >= 1 and <= 5 && _numbersHeadings ? "[" + HeadingCommand(level) + "]" : string.Empty;
            Define("\\newcounter{" + counter + "}" + within);
            if (within.Length > 0)
            {
                // Al citarlo, el número lleva delante el de su título, como en el texto.
                Define("\\makeatletter\\renewcommand{\\p@" + counter + "}{\\the" + HeadingCommand(level) + ".}\\makeatother");
            }
        }

        if (code.Has('c'))
        {
            return "\\arabic{" + counter + "}";
        }

        var restart = int.TryParse(code.Value('r'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var first) ? Invariant($"\\setcounter{{{counter}}}{{{first - 1}}}") : string.Empty;
        return restart + "\\refstepcounter{" + counter + "}\\arabic{" + counter + "}";
    }

    // ---------------------------------------------------------------- Vínculos y notas

    /// <summary>Un vínculo con el contenido ya escrito.</summary>
    private string Link(string target, string content, string text)
    {
        if (target[0] == '#')
        {
            // Una referencia ya es un vínculo a lo que cita.
            if (!Index.Targets.ContainsKey(target[1..]) || ReferenceCommand().IsMatch(content))
            {
                return content;
            }

            UseLinks();
            return "\\hyperref[" + LabelName(target[1..]) + "]{" + content + "}";
        }

        UseLinks();
        if (text == target && target.All(c => char.IsAscii(c) && c is not ('\\' or '{' or '}' or '%' or '#' or '^' or '~' or ' ')))
        {
            return "\\url{" + target + "}";
        }

        var address = new StringBuilder();
        foreach (var c in target)
        {
            address.Append(c switch
            {
                '%' or '#' or '&' or '_' => "\\" + c,
                '\\' => "/",
                '{' => "\\%7B",
                '}' => "\\%7D",
                ' ' => "\\%20",
                '^' => "\\%5E",
                '~' => "\\%7E",
                _ => c.ToString(),
            });
        }

        return "\\href{" + address + "}{" + content + "}";
    }

    [GeneratedRegex(@"\\(?:ref|eqref|pageref|cite)\{|\\hyperref\[")]
    private static partial Regex ReferenceCommand();

    private string Footnote(Note note, bool heading)
    {
        if (note.AtEnd)
        {
            Warn("nota al final: se escribe al pie de la página");
        }

        var inner = new StringBuilder();
        _surrounding = note.Blocks.OfType<Paragraph>().FirstOrDefault() is { } first ? _styles.Resolve(first).FontSize : null; // \footnotesize ya es más pequeña.
        WriteBlocks(inner, note.Blocks, inTable: true, _textWidth);
        _surrounding = null;
        var paragraphs = inner.ToString().Trim().Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var text = (heading ? "\\protect" : string.Empty) + "\\footnote{" + string.Join("\\par\n", paragraphs) + "}";
        return note.Mark is { } mark
            ? "{\\renewcommand{\\thefootnote}{" + Escape(mark) + "}" + text + "\\addtocounter{footnote}{-1}}"
            : text;
    }

    /// <summary>
    /// Lo que va al índice de un título o una leyenda, si no es todo su contenido: las notas y los vínculos no pasan a él.
    /// <c>null</c> si vale el mismo.
    /// </summary>
    private string? Short(IReadOnlyList<Inline> inlines, ParagraphStyle style, double available) =>
        inlines.Any(i => i is Note || LinkTarget(i) is not null)
            ? WriteInlines([.. inlines.Where(i => i is TextRun or Equation).Select(i => i with { Wrapper = null })], style, heading: true, available, " ").Trim()
            : null;

    // ---------------------------------------------------------------- Títulos

    private void WriteHeading(StringBuilder tex, Paragraph paragraph, ParagraphStyle style, int level, double available)
    {
        var content = Inlines(WithoutMarks(paragraph.Inlines), style, heading: true, available).Trim();
        var command = HeadingCommand(level);
        var listed = style.UnlistedLevel is null && !paragraph.Unlisted;
        var numbered = IsNumbered(paragraph);
        if (numbered && Source is null)
        {
            Restyle(tex, paragraph);
        }

        var starred = !numbered && (!listed || _numbersHeadings);
        var plain = Short(paragraph.Inlines, style, available);
        tex.Append('\\').Append(command).Append(starred ? "*" : plain is null ? string.Empty : "[{" + plain + "}]").Append('{').Append(content).Append('}');
        var labels = Labels(paragraph.Inlines);
        var entry = listed && (_hasContents || Source is null); // Un título sin número que sí va en el índice.
        if (starred && (entry || labels.Length > 0))
        {
            UseLinks();
            tex.Append("\\phantomsection");
            if (entry)
            {
                tex.Append("\\addcontentsline{toc}{").Append(command).Append("}{").Append(plain ?? content).Append('}');
            }
        }

        tex.Append(labels).Append("\n\n");

        // Un cuadro anclado en el título va después: dentro de una sección se repetiría en el índice.
        var shapes = paragraph.Inlines.Where(i => i is PreservedInline { Shape: not null }).ToList();
        if (shapes.Count > 0 && WriteInlines(shapes, Normal, heading: false, available, "\\quad{}").Trim() is { Length: > 0 } drawings)
        {
            var layered = shapes.TrueForAll(i => i is PreservedInline { Shape.Floating.Wrap: TextWrap.InFrontOfText or TextWrap.BehindText });
            tex.Append("\\noindent ").Append(drawings).Append(layered ? "\\par\\nopagebreak\\vspace{-\\baselineskip}" : string.Empty).Append("\n\n");
        }
    }

    /// <summary>La forma del número de los títulos cuando no es la de LaTeX, y el apéndice cuando empieza otra lista con letras.</summary>
    private void Restyle(StringBuilder tex, Paragraph paragraph)
    {
        var definition = _styles.Lists[_styles.ListOf(paragraph)!.Value.List];
        if (definition.Sequence == _headingSequence)
        {
            return;
        }

        var first = _headingSequence == int.MinValue;
        _headingSequence = definition.Sequence;
        var appendix = !first && definition.Level(0)?.Format == NumberFormat.UpperLetter;
        if (!first)
        {
            tex.Append(appendix ? "\\appendix\n" : "\\setcounter{section}{0}\n");
        }

        for (var depth = 0; depth < Math.Min(5, definition.Levels.Length); depth++)
        {
            var name = SectionCommands[depth];
            var usual = (depth == 0 ? string.Empty : "\\the" + SectionCommands[depth - 1] + ".") + (depth == 0 && appendix ? "\\Alph{" : "\\arabic{") + name + "}";
            if (HeadingNumber(definition, depth) is { Length: > 0 } number && number != usual)
            {
                tex.Append("\\renewcommand{\\the").Append(name).Append("}{").Append(number).Append("}\n");
            }
        }
    }

    private static string HeadingNumber(ListDefinition definition, int depth)
    {
        var level = definition.Level(depth)!;
        if (level.Format == NumberFormat.Bullet)
        {
            return string.Empty;
        }

        var pattern = level.Text.TrimEnd('.', ' ');
        var number = new StringBuilder();

        // El número del título que lo contiene, si va entero delante.
        if (depth > 0 && !level.Legal && definition.Level(depth - 1)!.Text.TrimEnd('.', ' ') is { Length: > 0 } above && pattern.StartsWith(above + ".", StringComparison.Ordinal))
        {
            number.Append("\\the").Append(SectionCommands[depth - 1]).Append('.');
            pattern = pattern[(above.Length + 1)..];
        }

        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '%' && i + 1 < pattern.Length && pattern[i + 1] is >= '1' and <= '5')
            {
                var at = pattern[++i] - '1';
                number.Append(Counter(level.Legal ? NumberFormat.Arabic : definition.Level(at)?.Format ?? NumberFormat.Arabic, SectionCommands[at]));
            }
            else
            {
                number.Append(Escape(pattern[i].ToString()));
            }
        }

        return number.ToString();
    }

    // ---------------------------------------------------------------- Leyendas

    /// <summary>Una leyenda numerada de figura o tabla, con la orden que la numera y la lleva a su índice.</summary>
    private bool WriteCaption(StringBuilder tex, IReadOnlyList<Block> blocks, int block, ParagraphStyle style, double available)
    {
        var paragraph = (Paragraph)blocks[block];
        var at = -1;
        for (var i = 0; i < paragraph.Inlines.Length && at < 0; i++)
        {
            at = FieldCode.Parse(paragraph.Inlines[i].Field) is { Name: "SEQ" } ? i : at;
        }

        var code = at < 0 ? null : FieldCode.Parse(paragraph.Inlines[at].Field);
        var kind = code is null ? null : FigureNames.Contains(code.Argument) ? "figure" : TableNames.Contains(code.Argument) ? "table" : null;
        if (kind is null)
        {
            return false;
        }

        // Antes del número solo va la palabra: si hay más, la secuencia está en medio de un texto y no es una leyenda.
        var lead = paragraph.Inlines[..at];
        var named = lead.TakeWhile(i => i.Field is null).ToList();
        var word = string.Concat(named.Select(i => i.PlainText)).Trim();
        if (word.Length > 20 || lead.Any(i => i is not (TextRun or Bookmark or IndexEntry or PreservedInline { Shape: null })))
        {
            return false;
        }

        // Tras él, los demás fragmentos del mismo resultado y el separador.
        var rest = paragraph.Inlines.Skip(at + 1).SkipWhile(i => i.Field is not null && i.Field == paragraph.Inlines[at].Field).ToList();
        var start = rest.FindIndex(i => i.PlainText.Length > 0 || i is Equation or Image or Note);
        var separator = string.Empty;
        if (start >= 0 && rest[start].Field is null && rest[start] is TextRun or PreservedInline)
        {
            var text = rest[start].PlainText;
            separator = CaptionSeparator().Match(text).Value;
            rest[start] = new TextRun(text[CaptionSeparator().Match(text).Length..], (rest[start] as TextRun)?.Format ?? default) { Wrapper = rest[start].Wrapper };
        }

        Opening("\\renewcommand{\\" + kind + "name}", "{" + Escape(word) + "}");
        if (int.TryParse(code!.Value('s'), out var within) && within is >= 1 and <= 5 && _numbersHeadings)
        {
            var section = HeadingCommand(within);
            Define("\\counterwithin{" + kind + "}{" + section + "}");
            var joint = string.Concat(lead.Skip(named.Count).Where(i => i.Field is null).Select(i => i.PlainText)).Trim();
            if (joint.Length == 1 && joint != ".")
            {
                Define("\\renewcommand{\\the" + kind + "}{\\the" + section + Escape(joint) + "\\arabic{" + kind + "}}");
            }
        }

        // Fuera de un objeto flotante, \caption no sabe qué numera.
        Define("\\makeatletter\\providecommand{\\captionof}[1]{\\def\\@captype{#1}\\caption}\\makeatother");
        if (ImitatesWord)
        {
            StyleCaptions(kind, Uniform(paragraph), AlignmentOf(paragraph), (named.OfType<TextRun>().FirstOrDefault(r => r.Text.Trim().Length > 0) ?? paragraph.Inlines[at] as TextRun)?.Format ?? default, separator);
            Approach(tex, blocks, block);
        }

        var content = Inlines([.. rest.Where(i => i is not Bookmark)], style with { Bold = false, Italic = false, Color = null }, heading: false, available).Trim();
        tex.Append("\\captionof{").Append(kind).Append('}').Append(Short(rest, style, available) is { } plain ? "[{" + plain + "}]" : string.Empty)
            .Append('{').Append(content).Append('}').Append(Labels(paragraph.Inlines)).Append("\n\n");
        tex.Append(ImitatesWord && style.KeepWithNext ? "\\nopagebreak\n" : string.Empty);
        return true;
    }

    /// <summary>Si el paquete caption no está, las leyendas salen como las de LaTeX.</summary>
    private const string CaptionFallback = "\\IfFileExists{caption.sty}{\\usepackage{caption}}{\\providecommand{\\captionsetup}[2][]{}\\providecommand{\\DeclareCaptionFont}[2]{}\\providecommand{\\DeclareCaptionLabelSeparator}[2]{}}";

    /// <summary>El aspecto de las leyendas, tomado de la primera; las de otro tipo dicen el suyo si es distinto.</summary>
    private void StyleCaptions(string kind, ParagraphStyle style, ParagraphAlignment alignment, RunFormat label, string separator)
    {
        if (!_captionKinds.Add(kind))
        {
            return;
        }

        Define(CaptionFallback);
        var font = Invariant($"\\fontsize{{{Number(style.FontSize)}bp}}{{{Number(LinePitch(style) / _stretch)}bp}}\\selectfont") + FontCommand(style.FontFamily)
            + (style.Bold ? "\\bfseries" : string.Empty) + (style.Italic ? "\\itshape" : string.Empty);
        if (style.Color is { } color && IsColor(color) && color != "000000")
        {
            Use("xcolor");
            font += "\\color[HTML]{" + color.ToUpperInvariant() + "}";
        }

        var name = _captionFont is null || _captionFont == font ? "leyenda" : "leyenda" + kind;
        _captionFont ??= font;
        Define("\\DeclareCaptionFont{" + name + "}{" + font + "}");
        var between = separator switch { ". " => "period", ": " => "colon", " " => "space", "" => "none", _ => "leyenda" };
        if (between == "leyenda")
        {
            Define("\\DeclareCaptionLabelSeparator{leyenda}{" + Escape(separator).Replace(" ", "\\ ", StringComparison.Ordinal) + "}");
        }

        var marks = new[] { label.Bold && !style.Bold ? "bf" : null, label.Italic && !style.Italic ? "it" : null }.OfType<string>().ToList();
        var justified = alignment switch { ParagraphAlignment.Center => "centering", ParagraphAlignment.Right => "raggedleft", ParagraphAlignment.Left => "raggedright", _ => "justified" };
        var setup = "{font=" + name + (marks.Count > 0 ? ",labelfont={" + string.Join(',', marks) + "}" : string.Empty) + ",labelsep=" + between + ",justification=" + justified + ",singlelinecheck=false,skip=0pt}";
        if (setup != _captionSetup)
        {
            Define("\\captionsetup" + (_captionSetup is null ? string.Empty : "[" + kind + "]") + setup);
            _captionSetup ??= setup;
        }
    }

    private readonly HashSet<string> _captionKinds = new(StringComparer.Ordinal);
    private string? _captionFont, _captionSetup;

    [GeneratedRegex(@"^\s*[:.–—-]?\s*")]
    private static partial Regex CaptionSeparator();

    /// <summary>Las órdenes propias que se usan y no están ya en <paramref name="preamble"/>.</summary>
    public string Definitions(string preamble)
    {
        preamble = preamble.Replace("\r\n", "\n", StringComparison.Ordinal);
        return string.Concat(_definitions.Where(d => !preamble.Contains(d, StringComparison.Ordinal)).Select(d => d + "\n"));
    }

    /// <summary>Las órdenes con nombre propio (<c>\ConMarco</c>, <c>\DelanteDelTexto</c>) que <paramref name="body"/> usa y <paramref name="preamble"/> no define.</summary>
    public IEnumerable<string> OwnCommands(string preamble, string body) =>
        _definitions.Where(d => NewCommand().Matches(d).Any(m => body.Contains(m.Groups["name"].Value + "{", StringComparison.Ordinal) && !preamble.Contains("{" + m.Groups["name"].Value + "}", StringComparison.Ordinal)));

    [GeneratedRegex(@"\\newcommand\{(?<name>\\\w+)\}")]
    private static partial Regex NewCommand();

    private void Define(string definition)
    {
        if (!_definitions.Contains(definition))
        {
            _definitions.Add(definition);
        }
    }

    /// <summary>Una orden al principio del cuerpo, después de las palabras que pone <c>babel</c>; vale la primera.</summary>
    private void Opening(string command, string value)
    {
        if (!_opening.Exists(o => o.StartsWith(command, StringComparison.Ordinal)))
        {
            _opening.Add(command + value);
        }
    }

    // ---------------------------------------------------------------- Ecuaciones

    /// <summary>Ecuación de bloque con sus números.</summary>
    private string Numbered(Equation equation)
    {
        var latex = LatexText.TrimFormula(equation.Latex);
        UseMath(latex);
        var numbers = equation.Numbers;
        if (numbers.FirstOrDefault(n => n is { Automatic: true, Within: > 0 }) is { } within && _numbersHeadings && Source is null)
        {
            Define("\\numberwithin{equation}{" + HeadingCommand(Math.Min(within.Within, 5)) + "}");
        }

        // Las partes 1a, 1b... son un grupo si están todas aquí; si no, cada una lleva su marca.
        var group = numbers.FirstOrDefault(n => n is not null) is { Part: 1 } && numbers.All(n => n is null or { Part: > 0 });
        string Tag(EquationNumber? number) => number is null ? "\\nonumber"
            : (number.Automatic && (number.Part == 0 || group) ? string.Empty : "\\tag{" + Escape(number.Text) + "}")
                + (number.Label is { } label && IsWanted(label) ? "\\label{" + LabelName(label) + "}" : string.Empty);

        string? Rows(string inner, string outer)
        {
            var (open, close) = ("\\begin{" + inner + "}", "\\end{" + inner + "}");
            return numbers.Length > 1 && latex.StartsWith(open, StringComparison.Ordinal) && latex.EndsWith(close, StringComparison.Ordinal)
                && Equation.RowsOf(latex[open.Length..^close.Length]) is var rows && rows.Count == numbers.Length
                ? "\\begin{" + outer + "}\n" + string.Join(" \\\\\n", rows.Zip(numbers, (r, n) => (r.Trim() + " " + Tag(n)).Trim())) + "\n\\end{" + outer + "}"
                : null;
        }

        var body = Rows("aligned", "align") ?? Rows("gathered", "gather")
            ?? "\\begin{equation}" + Tag(numbers.First(n => n is not null)) + "\n" + latex + "\n\\end{equation}";
        if (group)
        {
            var name = numbers.First(n => n is not null)!.Group;
            body = "\\begin{subequations}" + (name is not null && IsWanted(name) ? "\\label{" + LabelName(name) + "}" : string.Empty) + "\n" + body + "\n\\end{subequations}";
        }

        return "\n" + body + "\n";
    }

    /// <summary>
    /// Una ecuación con su número al lado, como se hacía en Word antes de la matriz de ecuación: en el mismo párrafo entre
    /// tabuladores, o en celdas de una tabla. <c>null</c> si hay algo más.
    /// </summary>
    private static Equation? NumberedLine(IEnumerable<Inline> inlines)
    {
        Equation? equation = null;
        var text = new StringBuilder();
        FieldCode? code = null;
        string? label = null;
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Equation { Numbers.IsEmpty: true } own when equation is null:
                    equation = own;
                    break;
                case Bookmark mark:
                    label = mark.IsEnd ? label : mark.Name;
                    break;
                case PreservedInline { Shape: null, Text.Length: 0 }:
                    break;
                case TextRun run when text.Length < 40:
                    text.Append(run.Text);
                    code = FieldCode.Parse(run.Field) is { Name: "SEQ" } sequence ? sequence : code;
                    break;
                default:
                    return null;
            }
        }

        return equation is not null && LineNumber().Match(text.ToString().Trim()) is { Success: true } match
            ? equation with
            {
                Display = true,
                Numbers = [new EquationNumber(match.Groups["number"].Value, label) { Automatic = code is not null, Within = int.TryParse(code?.Value('s'), out var level) ? Math.Clamp(level, 0, 9) : 0 }],
            }
            : null;
    }

    [GeneratedRegex(@"^(?:\((?<number>[0-9A-Za-z.\-–*]{1,10})\)|\[(?<number>[0-9A-Za-z.\-–*]{1,10})\])$", RegexOptions.ExplicitCapture)]
    private static partial Regex LineNumber();

    /// <param name="approach">Escribe lo que va delante, si lo hay.</param>
    private bool WriteNumberedEquation(StringBuilder tex, IEnumerable<Inline> inlines, Action? approach = null)
    {
        if (NumberedLine(inlines) is not { } equation)
        {
            return false;
        }

        approach?.Invoke();

        tex.Append(Numbered(equation).Trim()).Append("\n\n");
        return true;
    }

    private bool WriteNumberedTable(StringBuilder tex, Table table) =>
        table.Rows is [{ Cells.Length: 2 or 3 } row] && row.Cells.All(c => c.Blocks.All(b => b is Paragraph))
        && WriteNumberedEquation(tex, row.Cells.SelectMany(c => c.Blocks).Cast<Paragraph>().SelectMany(p => p.Inlines));

    // ---------------------------------------------------------------- Índices y bibliografía

    /// <summary>Escribe el índice que empieza en <paramref name="at"/>, que pasa a ser su último bloque.</summary>
    private void WriteContents(StringBuilder tex, IReadOnlyList<Block> blocks, ref int at)
    {
        var code = FieldCode.Parse(blocks[at].Field)!;
        var title = blocks[at] is Paragraph first && _styles.Resolve(first) is { UnlistedLevel: not null } or { Name: "TOC Heading" } ? (Paragraph)blocks[at] : null;
        var start = at;
        while (at + 1 < blocks.Count && blocks[at + 1].Field == blocks[at].Field && blocks[at] is not Paragraph { Section: not null })
        {
            at++;
        }

        // Word rodea el índice alfabético de saltos de sección para darle columnas: lo de fuera solo abre o cierra el campo.
        var continues = start > 0 && blocks[start - 1].Field == blocks[at].Field;
        if (title is null && (continues || blocks[at] is Paragraph { Section: not null }) && blocks.Skip(start).Take(at - start + 1).All(b => b.PlainText.Trim().Length == 0))
        {
            return;
        }

        if (code.Name == FieldCode.Index)
        {
            Use("makeidx");
            Define("\\makeindex");
            Define(IndexCommands);
            Opening("\\renewcommand{\\indexname}", "{" + (title is null ? string.Empty : Inlines(WithoutMarks(title.Inlines), _styles.Resolve(title), heading: true, _textWidth).Trim()) + "}");
            tex.Append("\\printindex\n\n");
            return;
        }

        var (file, command, name) = code.Value('c') is not { } sequence ? ("toc", "tableofcontents", "contentsname")
            : TableNames.Contains(sequence) ? ("lot", "listoftables", "listtablename")
            : ("lof", "listoffigures", "listfigurename");
        if (file == "toc" && code.Value('o')?.Split('-') is [.., var last] && int.TryParse(last, NumberStyles.Integer, CultureInfo.InvariantCulture, out var depth) && depth is >= 1 and <= 9 and not 3)
        {
            Define(Invariant($"\\setcounter{{tocdepth}}{{{Math.Min(depth, 5)}}}"));
        }

        if (ImitatesWord)
        {
            if (title is not null && (title.Format.PageBreakBefore ?? _styles.Resolve(title).PageBreakBefore))
            {
                tex.Append(InColumns ? "\\newpage\n" : "\\clearpage\n");
                (_emptyLines, _startsPage) = (0, true);
            }

            StyleContents(file, blocks.Skip(start).Take(at - start + 1).OfType<Paragraph>().Where(p => !ReferenceEquals(p, title)));
            if (title is not null && title.PlainText.Trim().Length > 0)
            {
                var titled = BuiltInHeading(1) is { } first1 && LooksLike(Uniform(title), first1);
                Approach(tex, blocks, start, heading: titled);
                if (!titled)
                {
                    tex.Append(Declared(title, Inlines(WithoutMarks(title.Inlines), Uniform(title), heading: false, _textWidth).Trim(), inTable: false)).Append("\n\n\\nopagebreak\n");
                    title = null;
                }
            }

            // Encima de la primera entrada; su propio espacio ya lo pone ella.
            var from = blocks[start] is Paragraph headed && headed.PlainText.Trim().Length > 0 && _styles.Resolve(headed).Name == "TOC Heading" ? start + 1 : start;
            if (title is null && !_startsPage && from > 0 && from <= at && blocks[from] is Paragraph entry && blocks[from - 1] is Paragraph above)
            {
                var gap = SpaceBetween(blocks, from) + _emptyLines + Shift(Uniform(above), Uniform(entry)) - ParagraphSkip - Uniform(entry).SpaceBefore;
                gap -= HeadingOf(above) is null ? 0 : SpaceUnderHeading(Given(above)) - ParagraphSkip;
                tex.Append(Math.Abs(gap) > Unnoticed ? Invariant($"\\vspace{{{Number(gap)}bp}}\n") : string.Empty);
            }

            (_emptyLines, _startsPage) = (0, false);
            Define("\\AddToHook{cmd/@starttoc/before}{\\vspace{\\parskip}}");
        }

        if (title is null || title.PlainText.Trim().Length == 0)
        {
            if (_isBeamer)
            {
                tex.Append('\\').Append(command).Append("\n\n"); // Beamer nunca se lo pone.
                return;
            }

            // Sin título: LaTeX no tiene una orden pública para eso.
            Define("\\makeatletter\\providecommand{\\starttoc}[1]{\\@starttoc{#1}}\\makeatother");
            tex.Append("\\starttoc{").Append(file).Append("}\n\n");
            return;
        }

        Opening("\\renewcommand{\\" + name + "}", "{" + Inlines(WithoutMarks(title.Inlines), _styles.Resolve(title), heading: true, _textWidth).Trim() + "}");
        tex.Append('\\').Append(command).Append("\n\n");
    }

    private static bool LooksLike(ParagraphStyle a, ParagraphStyle b) =>
        a.FontSize == b.FontSize && a.Bold == b.Bold && a.Italic == b.Italic && a.Color == b.Color && a.Alignment == b.Alignment && a.FontFamily == b.FontFamily;

    /// <summary>
    /// Las entradas de un índice con el aspecto que tienen en Word, con titletoc: su letra, su sangría, el espacio entre ellas, el
    /// hueco del número y los puntos hasta la página.
    /// </summary>
    private void StyleContents(string file, IEnumerable<Paragraph> entries)
    {
        foreach (var entry in entries.Where(p => p.PlainText.Trim().Length > 0).DistinctBy(p => p.StyleId))
        {
            var style = Uniform(entry);
            var level = file == "toc" ? style.Name?.Split(' ') is [_, var digit] && int.TryParse(digit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var own) ? own : 1 : 1;
            if (level > SectionCommands.Length)
            {
                continue;
            }

            Use("titletoc");
            var name = file switch { "lof" => "figure", "lot" => "table", _ => SectionCommands[level - 1] };
            var above = new StringBuilder(Invariant($"\\addvspace{{{Number(style.SpaceBefore)}bp}}\\vspace{{-\\parskip}}\\fontsize{{{Number(style.FontSize)}bp}}{{{Number(LinePitch(style) / _stretch)}bp}}\\selectfont"));
            above.Append(FontCommand(style.FontFamily)).Append(style.Bold ? "\\bfseries" : string.Empty).Append(style.Italic ? "\\itshape" : string.Empty);
            if (style.Color is { } color && IsColor(color) && color != "000000")
            {
                Use("xcolor");
                above.Append("\\color[HTML]{").Append(color.ToUpperInvariant()).Append('}');
            }

            // El número llega hasta la primera parada; si su lista lo separa con un espacio, el título va detrás.
            string label;
            if (file != "toc")
            {
                label = Escape(entry.PlainText.Trim().Split(' ', '\u00A0')[0]) + "\\ \\thecontentslabel" + (_captionSetup?.Contains("labelsep=period", StringComparison.Ordinal) != false ? ".\\ " : ":\\ ");
            }
            else
            {
                var first = entry.PlainText.IndexOf('\t', StringComparison.Ordinal);
                var tabbed = first >= 0 && entry.PlainText.IndexOf('\t', first + 1) >= 0;
                var stop = style.Tabs.FirstOrDefault(t => t.Alignment == TabAlignment.Left && t.Position > style.TextLeft)?.Position ?? style.TextLeft + 36;
                var mark = HeadingMark(level - 1).StartsWith('.') ? "." : string.Empty;
                label = tabbed ? Invariant($"\\makebox[{Number(stop - style.TextLeft)}bp][l]{{\\thecontentslabel{mark}}}") : "\\thecontentslabel" + mark + "\\ ";
            }

            var dots = style.Tabs.LastOrDefault(t => t.Alignment == TabAlignment.Right)?.Leader == TabLeader.Dot;
            Define("\\contentsmargin{0pt}");
            Define("\\titlecontents{" + name + "}[" + Number(style.LeftIndent) + "bp]{" + above + "}{" + label + "}{}{" + (dots ? "\\titlerule*{.}" : "\\hfill") + "\\contentspage}" + Invariant($"[\\addvspace{{{Number(style.SpaceAfter)}bp}}]"));
        }
    }

    /// <summary>El índice alfabético como en Word: a continuación del texto y en sus columnas, no en una página nueva a dos.</summary>
    private const string IndexCommands = """
        \makeatletter
        \renewenvironment{theindex}{\ifx\indexname\@empty\else\section*{\indexname}\vspace{\parskip}\fi\parindent0pt\parskip0pt\relax\let\indexspace\relax\let\item\@idxitem}{\par}
        \makeatother
        """;

    /// <summary>
    /// <c>\index{término!subtérmino}</c>. Un término con acentos lleva delante la clave con que se ordena, sin ellos:
    /// makeindex los pondría al final.
    /// </summary>
    private string IndexCommand(IndexEntry entry)
    {
        if (entry.Levels.IsEmpty)
        {
            return string.Empty;
        }

        Use("makeidx");
        Define("\\makeindex");
        static string Quoted(string text) => IndexSpecial().Replace(text, "\"$0");
        var levels = entry.Levels.Select(level =>
        {
            var key = string.Concat(level.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
            return (key == level ? string.Empty : Quoted(Escape(key)) + "@") + Quoted(Escape(level));
        });
        var place = entry.See is { } see ? "|see{" + Quoted(Escape(SeeWord().Replace(see, string.Empty))) + "}" : entry.BoldPage ? "|textbf" : entry.ItalicPage ? "|textit" : string.Empty;
        return "\\index{" + string.Join('!', levels) + place + "}";
    }

    [GeneratedRegex("[!@|\"]")]
    private static partial Regex IndexSpecial();

    /// <summary>La palabra que <c>\see</c> pone por su cuenta, en el idioma del documento.</summary>
    [GeneratedRegex(@"^(?:véase|ver|see|voir|siehe|vedi|vegeu|véxase)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeeWord();

    /// <summary>El título y las obras de la bibliografía que empieza en <paramref name="at"/>, que pasa a ser su último bloque.</summary>
    private void WriteBibliography(StringBuilder tex, IReadOnlyList<Block> blocks, ref int at)
    {
        var title = (Paragraph)blocks[at];
        var style = _styles.Resolve(title);
        var name = Inlines(WithoutMarks(title.Inlines), style, heading: true, _textWidth).Trim();
        var (sizes, closing) = (string.Empty, string.Empty);
        tex.Append("\\renewcommand{\\refname}{").Append(name).Append("}\n");
        if (_hasContents && style.UnlistedLevel is null && !title.Unlisted)
        {
            UseLinks();
            tex.Append("\\phantomsection\\addcontentsline{toc}{section}{").Append(name).Append("}\n");
        }

        if (ImitatesWord && blocks[at + 1] is Paragraph cited && _styles.Resolve(cited) is var entries)
        {
            // Con la letra de sus fichas; el título lleva la suya.
            Approach(tex, blocks, at);
            tex.Append(Invariant($"{{\\fontsize{{{Number(entries.FontSize)}bp}}{{{Number(LinePitch(entries) / _stretch)}bp}}\\selectfont\n"));
            closing = "}";
            var between = entries.SpaceBefore + entries.SpaceAfter;
            sizes = Invariant($"\\setlength{{\\itemsep}}{{{Number(entries.ContextualSpacing ? 0 : between)}bp}}\\setlength{{\\parsep}}{{0pt}}\n");
        }

        tex.Append("\\begin{thebibliography}{").Append(new string('9', _bibliography.Count.ToString(CultureInfo.InvariantCulture).Length)).Append("}\n").Append(sizes);
        while (at + 1 < blocks.Count && blocks[at + 1] is Paragraph item && _bibliography.TryGetValue(item, out var key))
        {
            tex.Append("\\bibitem{").Append(key).Append("} ").Append(Inlines(WithoutMarks(item.Inlines), _styles.Resolve(item), heading: false, _textWidth - 24).Trim()).Append('\n');
            at++;
        }

        tex.Append("\\end{thebibliography}").Append(closing).Append("\n\n");
    }

    // ---------------------------------------------------------------- Citas y bibliografía de las fuentes

    /// <summary>Nombre del <c>.bib</c> con las fuentes de un documento que no lo tenía.</summary>
    internal const string SourcesFile = "referencias";

    /// <summary>Ya se escribió la bibliografía de las fuentes: sus demás bloques no se escriben.</summary>
    private bool _wroteSources;

    /// <summary>
    /// Una cita de las fuentes: con natbib, <c>\citep[véase][p.~5]{clave}</c> (o <c>\citeyearpar</c>,
    /// <c>\citeauthor</c>); sin él, <c>\cite[p.~5]{clave}</c> con el texto de antes delante.
    /// </summary>
    private string Cite(CitationRequest request)
    {
        var natbib = Source is null || Source.Text.Contains("{natbib}", StringComparison.Ordinal);
        if (Source is null)
        {
            Use("natbib", Citations.IsNumeric(_document.CitationStyle) ? "numbers" : null);
        }

        var pages = request.Pages is { Length: > 0 } p
            ? (p.Contains('-', StringComparison.Ordinal) || p.Contains('–', StringComparison.Ordinal) || p.Contains(',', StringComparison.Ordinal) ? "pp.~" : "p.~") + PlainText(p.Replace("–", "-", StringComparison.Ordinal), heading: false).Replace("-", "--", StringComparison.Ordinal)
            : null;
        var post = string.Join(", ", new[] { pages, request.Suffix is { Length: > 0 } s ? PlainText(s, heading: false) : null }.Where(t => t is not null));
        var pre = request.Prefix is { Length: > 0 } before ? PlainText(before, heading: false) : null;
        var keys = string.Join(",", request.Keys);
        if (!natbib)
        {
            return (pre is null ? string.Empty : pre + "~") + "\\cite" + (post.Length > 0 ? "[" + post + "]" : string.Empty) + "{" + keys + "}";
        }

        var command = request.NoAuthor ? "citeyearpar" : request.NoYear ? "citeauthor" : "citep";
        var options = pre is not null ? "[" + pre + "][" + post + "]" : post.Length > 0 ? "[" + post + "]" : string.Empty;
        return "\\" + command + options + "{" + keys + "}";
    }

    /// <summary>
    /// La bibliografía de las fuentes del documento: la compone BibTeX con el estilo que corresponde y el <c>.bib</c> que
    /// se guarda con él. Su título pasa a <c>\refname</c>.
    /// </summary>
    private void WriteSourcesBibliography(StringBuilder tex, Block block)
    {
        if (_wroteSources)
        {
            return;
        }

        _wroteSources = true;
        if (block is Paragraph { StyleId: not Fields.BibliographyStyle } title && title.PlainText.Trim().Length > 0)
        {
            var name = Inlines(WithoutMarks(title.Inlines), _styles.Resolve(title), heading: true, _textWidth).Trim();
            var (sizes, closing) = (string.Empty, string.Empty);
        tex.Append("\\renewcommand{\\refname}{").Append(name).Append("}\n");
        }

        var file = Source?.BibPath is { } bib ? Path.ChangeExtension(bib, null).Replace('\\', '/') : SourcesFile;
        tex.Append("\\bibliographystyle{").Append(BibFile.BstOf(_document.CitationStyle)).Append("}\n");
        tex.Append("\\bibliography{").Append(file).Append("}\n\n");
        if (Source is null)
        {
            _figures.Add(new LatexFigure(SourcesFile + ".bib", Encoding.UTF8.GetBytes(BibFile.Write(_document.Works))));
        }
    }
}
