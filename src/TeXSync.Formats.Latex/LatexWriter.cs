using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Traduce el modelo a un <c>.tex</c> legible: títulos a secciones, listas a <c>itemize</c>/<c>enumerate</c>, tablas a
/// <c>longtable</c>/<c>tabular</c>, imágenes a <c>\includegraphics</c> y ecuaciones tal cual, porque el modelo ya las
/// guarda en LaTeX (ADR-0024). El preámbulo solo carga los paquetes que el cuerpo usa. Lo que no tiene equivalente
/// se escribe como texto con un comentario y queda en los avisos.
/// </summary>
internal sealed partial class LatexWriter
{
    private static readonly string[] SectionCommands = LatexCommands.Headings;

    /// <summary>Etiquetas por defecto de <c>enumerate</c> en cada nivel: solo se escribe la etiqueta si es otra.</summary>
    private static readonly string[] DefaultLabels = [@"\arabic*.", @"(\alph*)", @"\roman*.", @"\Alph*."];

    /// <summary>Marca interna de tabulación en encabezados y pies, para repartir el texto en izquierda, centro y derecha.</summary>
    private const string TabMark = "\u0001";

    /// <summary>Tipos de letra del modelo para <c>\texttt</c> y <c>\textsf</c>.</summary>
    internal const string MonospaceFont = "Courier New";
    internal const string SansFont = "Arial";

    private readonly Document _document;
    private readonly StyleSheet _styles;
    private readonly string _figureFolder;

    /// <summary>Página y ancho del texto (el de una columna, si las hay) de la sección que se está escribiendo.</summary>
    private PageSetup _page;
    private double _textWidth;
    private readonly List<(string Name, SortedSet<string> Options)> _packages = [];
    private readonly List<LatexFigure> _figures = [];
    private readonly Dictionary<string, string?> _figurePaths = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, int> _warnings = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Sequence, int Level), int> _counters = [];

    private readonly LatexPainter? _painter;

    public LatexWriter(Document document, string figureFolder, LatexPainter? painter = null)
    {
        var given = document;
        if (document.ArePlaced() && (document.Source is LatexSource || PlacedSlides.HasDesign(document)))
        {
            _placed = new PlacedSlides(document);
            var normal = ParagraphStyle.Default with { FontFamily = _placed.MainFont, FontSize = PlacedSlides.NormalSize, SpaceAfter = 0, Language = document.Styles.DefaultParagraph.Language };
            document = document with { Styles = new StyleSheet(Slides.FlowStyles(normal), ImmutableDictionary<string, BorderSet>.Empty, normal) { Lists = _placed.Lists, AddsParagraphSpacing = true } };
        }

        document = _placed is null ? document.AsFlow() : document; // Sin un diseño que conservar, una presentación de PowerPoint se escribe seguida.
        _fromTop = !ReferenceEquals(given, document);
        _painter = painter;
        _document = document;
        _isBeamer = document.Kind == DocumentKind.Presentation;
        _styles = document.Styles;
        _figureFolder = figureFolder.TrimEnd('/', '\\');
        _page = document.Blocks.OfType<Paragraph>().Select(p => p.Section?.Page).FirstOrDefault(p => p is not null) ?? document.Page ?? PageSetup.Default;
        _textWidth = TextWidthOf(_page);
    }

    /// <summary>
    /// El <c>.tex</c> del que vino el documento, si vino de uno: sus imágenes se citan por su ruta y sus títulos usan las
    /// órdenes de su clase. Los dos siguientes escriben lo que viene de él (véase <see cref="LatexSourceWriter"/>).
    /// </summary>
    public LatexSource? Source
    {
        get;
        init
        {
            field = value;
            _hasStraightQuote = value is null || value.Text.Contains("\\textquotedbl", StringComparison.Ordinal) || IsLoaded(value.Text, "fontenc") || IsLoaded(value.Text, "fontspec");
        }
    }

    public Func<IReadOnlyList<Inline>, ParagraphStyle, bool, double, string>? SourceInlines { get; init; }

    public Func<Block, string?>? SourceBlock { get; init; }

    private readonly bool _hasStraightQuote = true;

    public double TextWidth => _textWidth;

    public ImmutableArray<LatexFigure> Figures => [.. _figures];

    public ImmutableArray<string> Warnings => [.. _warnings.Select(w => w.Value > 1 ? Invariant($"{w.Key} (×{w.Value})") : w.Key)];

    public LatexExport Write()
    {
        Survey();
        var stretch = _stretch = _isBeamer ? 1 : Math.Round(LinePitch(Normal) / BaseLine, 3);
        var body = new StringBuilder(_isBeamer ? string.Empty : OpenDocument());
        if (_placed is not null)
        {
            body.Append(PlacedBody(_placed));
        }
        else
        {
            WriteBlocks(body, _document.Blocks, inTable: false, _textWidth);
        }

        if (_isBeamer)
        {
            CloseSlide(body);
        }
        else
        {
            body.Append(EndsWithBreak(body) ? "\\null\n\n" : string.Empty).Append(CloseDocument());
        }

        var pageStyle = _isBeamer ? string.Empty : PageStyle();

        var tex = new StringBuilder();
        _hasText = body.ToString();
        WritePreamble(tex, stretch);
        tex.Append(pageStyle).Append('\n');
        tex.Append("\\begin{document}\n").AppendJoin('\n', _opening).Append(_opening.Count > 0 ? "\n\n" : "\n").Append(body.ToString().TrimEnd()).Append("\n\n\\end{document}\n");
        return new LatexExport(tex.ToString(), Figures, Warnings);
    }

    // ---------------------------------------------------------------- Piezas sueltas para LatexSourceWriter

    /// <summary>Un bloque con sus órdenes, sin nada alrededor.</summary>
    public string BlockText(Block block, bool inTable)
    {
        var tex = new StringBuilder();
        WriteBlocks(tex, [block], inTable, _textWidth);
        return tex.ToString();
    }

    public string InlineText(Inline inline, ParagraphStyle style, bool heading, double available) => WriteInlines([inline], style, heading, available, "\\quad{}");

    public string PlainText(string text, bool heading) => Text(text, "\\quad{}", heading);

    /// <summary>Lista del párrafo si se escribe como elemento de lista (los títulos numerados no).</summary>
    public ListItem? ItemOf(Paragraph paragraph) =>
        _styles.ListOf(paragraph) is { } item && _styles.Resolve(paragraph).HeadingLevel is null ? item with { Level = Math.Min(item.Level, 3) } : null;

    public void CountItem(Paragraph paragraph)
    {
        if (ItemOf(paragraph) is { } item)
        {
            Count(_styles.Lists.GetValueOrDefault(item.List), item.List, item.Level);
        }
    }

    /// <summary>Apertura y nombre del entorno de un nivel de lista; el elemento que lo abre ya está contado.</summary>
    public (string Open, string Name) ListEnvironment(int list, int level, Paragraph first)
    {
        var definition = _styles.Lists.GetValueOrDefault(list);
        if (!(definition?.IsNumbered(level) ?? false))
        {
            return ("\\begin{itemize}", "itemize");
        }

        var key = (SequenceOf(definition, list), level);
        if (ItemOf(first)?.Level == level && _counters.TryGetValue(key, out var count))
        {
            _counters[key] = count - 1;
            if (count == 1)
            {
                _counters.Remove(key);
            }
        }

        var options = EnumerateOptions(definition, list, level);
        if (ItemOf(first)?.Level == level)
        {
            Count(definition, list, level);
        }

        return ("\\begin{enumerate}" + options, "enumerate");
    }

    /// <summary>Lo que hay que añadir a un preámbulo para lo que se ha escrito.</summary>
    public List<string> MissingPackages(string preamble)
    {
        var missing = new List<string>();
        foreach (var (name, options) in _packages)
        {
            // Con xcolor ya cargado, el sombreado de celdas solo necesita colortbl.
            var loaded = IsLoaded(preamble, name);
            var package = loaded && name == "xcolor" && options.Contains("table") && !IsLoaded(preamble, "colortbl") && !preamble.Contains("table]{xcolor}", StringComparison.Ordinal) ? "colortbl" : name;
            if (!loaded || package != name)
            {
                if (name == "ulem" && !loaded)
                {
                    missing.Add(UlemFallback);
                    continue;
                }

                missing.Add("\\usepackage" + (options.Count > 0 && package == name ? "[" + string.Join(',', options) + "]" : string.Empty) + "{" + package + "}");
            }
        }

        return missing;
    }

    /// <summary>El tachado necesita ulem; sin él, el texto sale sin tachar pero el documento compila.</summary>
    private const string UlemFallback = "\\IfFileExists{ulem.sty}{\\usepackage[normalem]{ulem}}{\\providecommand{\\sout}{}}";

    /// <summary>¿Carga este texto el paquete? Al leer se pregunta de cada párrafo: las listas de paquetes se buscan una vez por texto.</summary>
    internal static bool IsLoaded(string preamble, string package)
    {
        foreach (var names in PackageLists.GetValue(preamble, FindPackageLists))
        {
            for (var at = names.IndexOf(package, StringComparison.Ordinal); at >= 0; at = names.IndexOf(package, at + 1, StringComparison.Ordinal))
            {
                if (!IsWord(names, at - 1) && !IsWord(names, at + package.Length))
                {
                    return true;
                }
            }
        }

        return false;

        static bool IsWord(string text, int at) => at >= 0 && at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] == '_');
    }

    private static readonly ConditionalWeakTable<string, List<string>> PackageLists = [];

    private static List<string> FindPackageLists(string preamble) =>
        [.. PackageList().Matches(preamble).Where(m => !preamble.AsSpan(..m.Index)[(preamble.AsSpan(..m.Index).LastIndexOfAny('\r', '\n') + 1)..].Contains('%')).Select(m => m.Groups[1].Value)];

    [GeneratedRegex(@"\\(?:usepackage|RequirePackage)\s*(?:\[[^\]]*\])?\s*\{([^}]*)\}")]
    private static partial Regex PackageList();

    public void UseMath(string latex)
    {
        Use("amsmath");
        Use("amssymb");
        if (latex.Contains("\\ce{", StringComparison.Ordinal) || latex.Contains("\\pu{", StringComparison.Ordinal))
        {
            Use("mhchem", "version=4");
        }
    }

    // ---------------------------------------------------------------- Preámbulo

    private void WritePreamble(StringBuilder tex, double stretch)
    {
        if (_document.Info is var info && info != DocumentInfo.Empty)
        {
            UseLinks();
            var parts = new[] { ("title", info.Title), ("author", info.Author), ("subject", info.Subject), ("keywords", info.Keywords) }.Where(p => p.Item2.Length > 0);
            Define("\\hypersetup{" + string.Join(",", parts.Select(p => $"pdf{p.Item1}={{{Escape(p.Item2)}}}")) + "}");
        }

        // Los títulos y el interlineado también piden paquetes y fuentes.
        var headings = new StringBuilder();
        if (!_isBeamer)
        {
            WriteHeadingStyles(headings);
        }

        if (headings.Length > 0)
        {
            Use("titlesec");
        }

        var lists = headings.Length;
        if (!_isBeamer)
        {
            WriteListStyles(headings); // La clase tiene las suyas, y enumitem las rompe.
        }

        if (headings.Length > lists)
        {
            Use("enumitem");
        }

        if (stretch != 1)
        {
            Use("setspace");
        }

        tex.Append("% Generado por TeXSync. Compila con LuaLaTeX o XeLaTeX; pdfLaTeX también sirve con texto latino.\n");
        if (_placed is not null)
        {
            tex.Append(BeamerClass(11)); // Cada objeto dice su letra; las de 17 y 20 piden otro paquete.
            WriteFonts(tex);
        }
        else if (_isBeamer)
        {
            tex.Append(BeamerClass(Normal.FontSize));
            tex.Append("\\usepackage{iftex}\n\\ifPDFTeX\n  \\usepackage[T1]{fontenc}\n  \\usepackage[utf8]{inputenc}\n  \\usepackage{lmodern}\n").Append(PdfSymbols()).Append("\\else\n  \\usepackage{fontspec}\n\\fi\n");
        }
        else
        {
            tex.Append(Invariant($"\\documentclass[{ClassSize}pt{(TwoSided ? ",twoside" : string.Empty)}]{{article}}\n"));
            WriteFonts(tex);
        }

        // El idioma solo afecta a la división en sílabas y a las palabras fijas: si la instalación de TeX no lo trae,
        // el documento compila igual sin él.
        if (Babel(Normal.Language ?? _styles.DefaultParagraph.Language) is { } babel)
        {
            tex.Append("\\IfFileExists{").Append(babel.File).Append(".ldf}{\\usepackage[").Append(babel.Options).Append("]{babel}}{}\n");
        }

        tex.Append(_isBeamer ? BeamerSetup() : "\\usepackage[" + Geometry() + "]{geometry}\n");
        // hyperref redefine órdenes de los demás: va el último.
        foreach (var (name, options) in _packages.OrderBy(p => p.Name == "hyperref"))
        {
            if (_isBeamer && (name is "hyperref" or "graphicx" || (name == "xcolor" && !options.Contains("table"))))
            {
                continue; // Los carga la clase.
            }

            if (name == "xcolor" && options.Contains("table"))
            {
                // El sombreado de celdas necesita colortbl; sin él, las celdas salen sin color pero el documento compila.
                tex.Append("\\IfFileExists{colortbl.sty}{\\usepackage[table]{xcolor}}{\\usepackage{xcolor}\\providecommand{\\cellcolor}[2][]{}}\n");
                continue;
            }

            if (name == "ulem")
            {
                tex.Append(UlemFallback).Append('\n');
                continue;
            }

            tex.Append("\\usepackage");
            if (options.Count > 0)
            {
                tex.Append('[').Append(string.Join(',', options)).Append(']');
            }

            tex.Append('{').Append(name).Append("}\n");
        }

        if (!_isBeamer)
        {
            WriteSpacing(tex, stretch);
        }

        tex.Append(headings);
        foreach (var definition in _definitions)
        {
            tex.Append(definition).Append('\n');
        }
    }

    /// <summary>
    /// Opciones de <c>babel</c> para el idioma del documento y el archivo <c>.ldf</c> que las define; <c>null</c> para
    /// inglés (el idioma por defecto de LaTeX) o un idioma sin mapa.
    /// </summary>
    private static (string Options, string File)? Babel(string? language) => language?.Split('-', '_')[0].ToLowerInvariant() switch
    {
        "es" => ("spanish,es-noshorthands,es-lcroman,es-nolayout", "spanish"),
        "fr" => ("french", "french"),
        "de" => ("ngerman", "ngerman"),
        "it" => ("italian", "italian"),
        "pt" => (language.Contains("BR", StringComparison.OrdinalIgnoreCase) ? "brazilian" : "portuguese", "portuges"),
        _ => null,
    };

    // ---------------------------------------------------------------- Bloques

    private void WriteBlocks(StringBuilder tex, IReadOnlyList<Block> blocks, bool inTable, double available)
    {
        var open = new List<bool>(); // Entornos de lista abiertos, por nivel: numerado o de viñetas.
        void Close(int depth)
        {
            while (open.Count > depth)
            {
                tex.Append(open[^1] ? "\\end{enumerate}\n" : "\\end{itemize}\n");
                open.RemoveAt(open.Count - 1);
            }

            if (depth == 0)
            {
                tex.Append(open.Count == 0 && tex.Length > 0 && tex[^1] == '\n' && (tex.Length < 2 || tex[^2] != '\n') ? "\n" : string.Empty);
            }
        }

        // Tras el párrafo que cierra una sección empieza la siguiente, con su página.
        var written = 0;
        void EndSections(int end)
        {
            for (; written < end; written++)
            {
                if (ImitatesWord && !inTable && SectionEndingAt(blocks[written]) is { } section)
                {
                    Close(0);
                    _emptyLines = 0;
                    var next = NextSection(section);
                    _startsPage = Sections[section + 1].Start != SectionStart.Continuous;
                    if (!_startsPage && InColumns && next.IndexOf("\\begin{multicols", StringComparison.Ordinal) is >= 0 and var columns && written + 1 < blocks.Count)
                    {
                        next = next.Insert(columns, ApproachColumns(blocks, written + 1));
                        available = _textWidth;
                    }

                    tex.Append(next);
                    available = _textWidth;
                }
            }
        }

        for (var at = 0; at < blocks.Count; at++)
        {
            EndSections(at);
            var block = blocks[at];
            if (_isBeamer && Source is null && !inTable && (!_inSlide || Slides.StartsSlide(block)))
            {
                Close(0);
                OpenSlide(tex, block);
                available = _textWidth; // La diapositiva anterior pudo acabar en una columna.
                if (block is Paragraph { StyleId: Slides.TitleStyle })
                {
                    continue;
                }
            }

            if (_isBeamer && Source is null && !inTable && block.Column != _openColumn)
            {
                Close(0);
                available = EnterColumn(tex, block.Column);
            }

            var spaced = ImitatesWord && !inTable;
            if (spaced && SkipEmpty(blocks, at))
            {
                continue;
            }

            if (ImitatesWord && inTable && _lastInCell is { } lastText && !ReferenceEquals(block, lastText) && block is Paragraph { Inlines: var inside } && inside.All(i => i is TextRun { Field: null, Text: var blank } && string.IsNullOrWhiteSpace(blank)))
            {
                if (blocks.Skip(at).Contains(lastText, ReferenceEqualityComparer.Instance))
                {
                    tex.Append("\\mbox{}\n\n");
                }

                continue;
            }

            if (Source is null && !inTable && IsContents(block))
            {
                Close(0);
                WriteContents(tex, blocks, ref at);
                continue;
            }

            if (!_document.Works.IsEmpty && FieldCode.Parse(block.Field) is { Name: FieldCode.Bibliography } && !inTable)
            {
                Close(0);
                WriteSourcesBibliography(tex, block);
                continue;
            }

            if (_bibliography.Count > 0 && block is Paragraph before && !_bibliography.ContainsKey(before) && at + 1 < blocks.Count && blocks[at + 1] is Paragraph reference && _bibliography.ContainsKey(reference))
            {
                Close(0);
                WriteBibliography(tex, blocks, ref at);
                continue;
            }

            if (block is Paragraph listed && _styles.ListOf(listed) is { } item && _styles.Resolve(listed).HeadingLevel is null)
            {
                var definition = _styles.Lists.GetValueOrDefault(item.List);
                if (item.Level > 3)
                {
                    Warn("lista con más de cuatro niveles: los niveles hondos se escriben en el cuarto");
                }

                var level = Math.Min(item.Level, 3);
                var numbered = definition?.IsNumbered(item.Level) ?? false;
                if (open.Count > level + 1)
                {
                    Close(level + 1);
                }

                if (open.Count == level + 1 && open[^1] != numbered)
                {
                    Close(level);
                }

                if (spaced)
                {
                    Approach(tex, blocks, at, follows: open.Count == level + 1);
                }

                while (open.Count <= level)
                {
                    var depth = open.Count;
                    var opensItem = depth < level;
                    var isNumbered = depth == level ? numbered : definition?.IsNumbered(depth) ?? false;
                    tex.Append(isNumbered ? "\\begin{enumerate}" + EnumerateOptions(definition, item.List, depth) + "\n" : "\\begin{itemize}" + ItemizeOptions(definition, depth) + "\n");
                    tex.Append(isNumbered ? BeamerStart(definition, item.List, depth) : string.Empty);
                    open.Add(isNumbered);
                    if (opensItem)
                    {
                        tex.Append("\\item[] "); // Nivel intermedio sin elemento propio: LaTeX lo exige para anidar.
                    }
                }

                Count(definition, item.List, level);
                var labels = numbered ? Labels(listed.Inlines) : string.Empty;
                tex.Append("\\item{} ").Append(labels).Append(Declared(listed, Inlines(labels.Length > 0 ? WithoutMarks(listed.Inlines) : listed.Inlines, spaced ? Uniform(listed) : _styles.Resolve(listed), heading: false, available - 24).Trim(), inTable)).Append('\n');
                continue;
            }

            if (open.Count > 0)
            {
                Close(0);
            }

            switch (block)
            {
                case Paragraph paragraph:
                    WriteParagraph(tex, blocks, at, inTable, available);
                    break;
                case Table table when !inTable && Source is null && WriteNumberedTable(tex, table):
                    break;
                case Table table:
                    if (spaced)
                    {
                        ApproachTable(tex, blocks, at);
                    }

                    WriteTable(tex, table, inTable, available);
                    break;
                case var own when SourceBlock?.Invoke(own) is { } original:
                    tex.Append(original).Append("\n\n");
                    break;
                default:
                    var kind = block is PreservedBlock preserved ? preserved.Kind : block.GetType().Name;
                    var hasText = block.PlainText.Trim().Length > 0;
                    if (hasText)
                    {
                        Warn($"bloque sin equivalente en LaTeX ({kind}): se escribe su texto");
                    }

                    // En una celda o un cuadro no se comenta: el comentario se comería la llave que cierra el argumento.
                    if (!inTable)
                    {
                        tex.Append("% TeXSync: bloque sin equivalente en LaTeX (").Append(kind.Replace('\n', ' ')).Append(")\n");
                    }

                    if (hasText)
                    {
                        tex.Append(Text(block.PlainText, tab: "\\quad{}", heading: false)).Append("\n\n");
                    }

                    break;
            }
        }

        if (open.Count > 0)
        {
            Close(0);
        }

        EndSections(blocks.Count);
    }

    /// <summary>Opciones de <c>enumerate</c> (enumitem): la etiqueta si no es la de LaTeX y el número inicial.</summary>
    private string EnumerateOptions(ListDefinition? definition, int list, int depth)
    {
        if (_isBeamer)
        {
            return BeamerLabel(definition, depth);
        }

        var options = new List<string>();
        if (definition is not null && Label(definition, depth) is { } label && label != DefaultLabels[depth])
        {
            options.Add("label={" + label + "}");
        }

        var sequence = SequenceOf(definition, list);
        var start = _counters.TryGetValue((sequence, depth), out var done) ? done + 1 : definition?.Level(depth)?.Start ?? 1;
        if (start != 1)
        {
            options.Add(Invariant($"start={start}"));
        }

        if (options.Count == 0)
        {
            return string.Empty;
        }

        Use("enumitem");
        return "[" + string.Join(',', options) + "]";
    }

    /// <summary>La viñeta de una lista, si no es la que LaTeX pone en ese nivel.</summary>
    private string ItemizeOptions(ListDefinition? definition, int depth)
    {
        if (!ImitatesWord || definition?.Level(depth) is not { Text: [var mark] })
        {
            return string.Empty;
        }

        var bullet = mark switch
        {
            '•' or '●' or '\uF0B7' => "\\textbullet",
            'o' or '◦' or '○' => "\\textopenbullet",
            '▪' or '■' or '\uF0A7' or '\uF06E' => "\\rule[0.2ex]{0.8ex}{0.8ex}",
            '–' or '-' or '—' => "\\textendash",
            _ => null,
        };
        if (bullet is null || (depth == 0 && bullet == "\\textbullet") || (depth == 1 && bullet == "\\textendash"))
        {
            return string.Empty;
        }

        Use("enumitem");
        return "[label={" + bullet + "}]";
    }

    /// <summary>Etiqueta de enumitem a partir del patrón de Word (<c>%1.</c>, <c>%1.%2</c>, <c>(%2)</c>).</summary>
    private static string? Label(ListDefinition definition, int depth)
    {
        if (definition.Level(depth) is not { } level)
        {
            return null;
        }

        var label = new StringBuilder();
        for (var i = 0; i < level.Text.Length; i++)
        {
            if (level.Text[i] == '%' && i + 1 < level.Text.Length && level.Text[i + 1] is >= '1' and <= '9')
            {
                var referenced = level.Text[++i] - '1';
                if (referenced == depth)
                {
                    label.Append(Counter(level.Format, null));
                }
                else if (referenced < depth && referenced < 4 && definition.Level(referenced) is { } parent)
                {
                    label.Append(Counter(level.Legal ? NumberFormat.Arabic : parent.Format, "enum" + new string('i', referenced + 1).Replace("iiii", "iv", StringComparison.Ordinal)));
                }

                continue;
            }

            label.Append(Escape(level.Text[i].ToString()));
        }

        return label.ToString();
    }

    private static string Counter(NumberFormat format, string? counter)
    {
        var command = format switch
        {
            NumberFormat.LowerLetter => "alph",
            NumberFormat.UpperLetter => "Alph",
            NumberFormat.LowerRoman => "roman",
            NumberFormat.UpperRoman => "Roman",
            _ => "arabic",
        };
        return counter is null ? "\\" + command + "*" : "\\" + command + "{" + counter + "}";
    }

    /// <summary>La cuenta que sigue una lista; la que empieza por su propio número lleva la suya.</summary>
    private static int SequenceOf(ListDefinition? definition, int list) =>
        definition is null ? list : definition.Levels.Any(l => l.Restarts) ? -list : definition.Sequence;

    /// <summary>Lleva la cuenta de cada lista como Word: una lista que se retoma sigue donde se quedó.</summary>
    private void Count(ListDefinition? definition, int list, int level)
    {
        var sequence = SequenceOf(definition, list);
        _counters[(sequence, level)] = _counters.GetValueOrDefault((sequence, level)) + 1;
        foreach (var deeper in _counters.Keys.Where(k => k.Sequence == sequence && k.Level > level).ToList())
        {
            _counters.Remove(deeper);
        }
    }

    private void WriteParagraph(StringBuilder tex, IReadOnlyList<Block> blocks, int at, bool inTable, double available)
    {
        var paragraph = (Paragraph)blocks[at];
        var style = _styles.Resolve(paragraph);
        if (_isBeamer && !inTable && WriteSlideText(tex, paragraph, style, available))
        {
            return;
        }

        if (HeadingOf(paragraph) is null && !(ImitatesWord && !inTable))
        {
            Warn(style);
        }

        if (!inTable && (paragraph.Format.PageBreakBefore ?? style.PageBreakBefore))
        {
            tex.Append(InColumns ? "\\newpage\n" : "\\clearpage\n"); // En multicols, \clearpage solo cambia de columna.
            (_emptyLines, _startsPage) = (0, true);
        }

        if (!inTable && Source is null && (WriteCaption(tex, blocks, at, style, available) || WriteNumberedEquation(tex, paragraph.Inlines, ImitatesWord ? () => Approach(tex, blocks, at, display: true) : null)))
        {
            return;
        }

        if (!inTable && HeadingOf(paragraph) is { } level)
        {
            if (paragraph.Inlines.Any(i => i.PlainText.Trim().Length > 0 || i is not (TextRun or Bookmark or IndexEntry or PreservedInline { Shape: null })))
            {
                if (ImitatesWord)
                {
                    Approach(tex, blocks, at);
                }

                WriteHeading(tex, paragraph, style, level, available);
            }

            return;
        }

        if (ImitatesWord)
        {
            var text = Inlines(paragraph.Inlines, Uniform(paragraph), heading: false, available, TabOf(style, available)).Trim();
            text = text.Length == 0 && !inTable && IsFramed(style) ? "\\mbox{}" : text; // Un párrafo vacío con borde es una línea de lado a lado.
            if (text.Length > 0)
            {
                if (!inTable)
                {
                    Approach(tex, blocks, at, display: text.StartsWith("\\[", StringComparison.Ordinal));
                }
                else if (_cell is not null)
                {
                    ApproachInCell(tex, blocks, at);
                }

                if (!inTable && text.StartsWith("\\newpage", StringComparison.Ordinal) && EndsWithBreak(tex))
                {
                    tex.Append("\\null\n"); // Dos saltos seguidos dejan una página en blanco; en LaTeX, solo si tiene algo.
                }

                tex.Append(inTable ? string.Empty : OpenFrame(blocks, at));
                var free = !inTable && Normal.FirstLineIndent > 0 && style.FirstLineIndent == 0 && AlignmentOf(paragraph) == Normal.Alignment;
                tex.Append(free ? "\\noindent " : string.Empty).Append(Declared(paragraph, text, inTable)).Append("\n\n");
                tex.Append(inTable ? string.Empty : CloseFrame(blocks, at));
                tex.Append(!inTable && style.KeepWithNext ? "\\nopagebreak\n" : string.Empty);
            }

            return;
        }

        var title = !inTable && style.Id is "Title" or "Subtitle";
        var sized = string.Empty;
        if (_isBeamer && !inTable && !title && Source is null && paragraph.Inlines.All(i => i is TextRun)
            && paragraph.Inlines.OfType<TextRun>().Select(r => r.Format.Size).Distinct().ToList() is [{ } size] && size > style.FontSize)
        {
            // El tamaño va en el párrafo entero, y no en su texto, para que el interlineado sea el suyo.
            _tall = _openColumn is null ? 0 : Math.Round(1.2 * (size - style.FontSize), 1);
            style = style with { FontSize = size };
            sized = "{\\fontsize{" + Number(size) + "}{" + Number(size * 1.2) + "}\\selectfont ";
        }

        if (Inlines(paragraph.Inlines, style, title, available).Trim() is not { Length: > 0 } content)
        {
            return;
        }

        if (title)
        {
            tex.Append("\\begin{center}\n{").Append(style.Id == "Title" ? "\\LARGE " : "\\Large ").Append(content).Append("\\par}\n\\end{center}\n\n");
            return;
        }

        var environment = (paragraph.Alignment ?? style.Alignment) switch
        {
            ParagraphAlignment.Center => "center",
            ParagraphAlignment.Right => "flushright",
            ParagraphAlignment.Left when !inTable && paragraph.Alignment is not null && Normal.Alignment == ParagraphAlignment.Justify => "flushleft",
            _ => null,
        };
        if (inTable && environment is not null)
        {
            // Los entornos separan el párrafo con espacio, que en una celda o un encabezado se nota.
            tex.Append(environment == "center" ? "{\\centering{} " : "{\\raggedleft{} ").Append(content).Append("\\endgraf}\n\n");
            return;
        }

        var (space, declarations) = inTable || _isBeamer ? (string.Empty, string.Empty) : OwnSpacing(paragraph.Format, paragraph.Alignment ?? style.Alignment);
        tex.Append(space).Append(environment is null ? string.Empty : "\\begin{" + environment + "}\n")
            .Append(sized.Length > 0 ? sized + content + "\\par}" + (_tall > 0 ? "\\vspace{" + Number(_tall) + "pt}" : string.Empty) : declarations.Length > 0 ? "{" + declarations + " " + content + "\\par}" : content)
            .Append(environment is null ? "\n\n" : "\n\\end{" + environment + "}\n\n");
    }

    /// <summary>Lo que un renglón de letra grande pasa del normal: <c>columns</c> con T sube la columna un renglón normal, y lo de debajo se le encimaría.</summary>
    private double _tall;

    /// <summary>Una tabulación: si la única parada alinea a la derecha del todo, empuja el resto hasta el margen.</summary>
    private static string TabOf(ParagraphStyle style, double available) =>
        style.Tabs is [{ Alignment: TabAlignment.Right, Position: var stop, Leader: var leader }] && Math.Abs(stop - available) < 6 ? leader == TabLeader.Dot ? "\\dotfill{}" : "\\hfill{}" : "\\quad{}";

    private static bool EndsWithBreak(StringBuilder tex) => tex.ToString(Math.Max(0, tex.Length - 16), Math.Min(16, tex.Length)).TrimEnd().EndsWith("\\newpage", StringComparison.Ordinal);

    /// <summary>El texto de un párrafo dentro de lo que lo distingue del texto corriente, si algo lo distingue.</summary>
    private string Declared(Paragraph paragraph, string content, bool inTable) =>
        ImitatesWord && content.Length > 0 && Declarations(paragraph, Uniform(paragraph), inTable) is { Length: > 0 } declarations
            ? "{" + declarations + " " + content + (inTable ? "\\endgraf}" : "\\par}") : content;

    // ---------------------------------------------------------------- Texto en línea

    /// <summary>
    /// Elementos en línea de un párrafo. En títulos (<paramref name="heading"/>) no se aplica el formato del estilo,
    /// porque la sección de LaTeX ya tiene el suyo, y los saltos de línea pasan a espacios.
    /// </summary>
    private string Inlines(IReadOnlyList<Inline> inlines, ParagraphStyle style, bool heading, double available, string tab = "\\quad{}") =>
        SourceInlines is { } source && tab != TabMark ? source(inlines, style, heading, available) : WriteInlines(inlines, style, heading, available, tab);

    private string WriteInlines(IReadOnlyList<Inline> inlines, ParagraphStyle style, bool heading, double available, string tab)
    {
        var tex = new StringBuilder();
        var basis = heading ? default : new RunFormat(style.Bold, style.Italic, Color: style.Color);
        var group = new StringBuilder();
        RunFormat? groupFormat = null;
        void Flush()
        {
            if (groupFormat is { } format && group.Length > 0)
            {
                tex.Append(Styled(group.ToString(), format, style.FontSize));
            }

            group.Clear();
            groupFormat = null;
        }

        for (var at = 0; at < inlines.Count; at++)
        {
            var inline = inlines[at];
            if (inline.Wrapper?.Is(Wrapper.Deletion) == true)
            {
                continue; // Se exporta el texto final, con los cambios controlados aceptados.
            }

            if (LinkTarget(inline) is { } target)
            {
                // Lo que comparte vínculo va en una sola orden.
                var end = at + 1;
                while (end < inlines.Count && LinkTarget(inlines[end]) == target)
                {
                    end++;
                }

                var linked = inlines.Skip(at).Take(end - at).Select(i => i with { Wrapper = null, Field = FieldCode.Parse(i.Field)?.Name == "HYPERLINK" ? null : i.Field }).ToList();
                var content = WriteInlines(linked, style, heading, available, tab);
                Flush();
                tex.Append(heading || content.Trim().Length == 0 ? content : Link(target, content, string.Concat(linked.Select(i => i.PlainText))));
                at = end - 1;
                continue;
            }

            switch (inline)
            {
                case TextRun { Field: not null } run when Field(run, string.Concat(inlines.Skip(at).TakeWhile(i => i.Field == run.Field && i is TextRun).Select(i => i.PlainText)), tab, heading) is { } field:
                    Flush();
                    tex.Append(Styled(field, ImitatesWord && !heading ? run.Format with { Font = null, Color = run.Format.Color ?? basis.Color, Bold = run.Format.Bold || basis.Bold, Italic = run.Format.Italic || basis.Italic }
                        : run.Format with { Font = null, Size = null, Color = null }, style.FontSize));

                    // Los demás fragmentos del mismo resultado ya están.
                    while (at + 1 < inlines.Count && inlines[at + 1] is TextRun next && next.Field == run.Field)
                    {
                        at++;
                    }

                    break;
                case Bookmark bookmark:
                    Flush();
                    tex.Append(heading ? string.Empty : Anchor(bookmark));
                    break;
                case IndexEntry entry:
                    Flush();
                    tex.Append(IndexCommand(entry));
                    break;
                case Note note:
                    Flush();
                    tex.Append(Footnote(note, heading));
                    break;
                case Equation { Display: true, Numbers.IsEmpty: false } numbered when !heading:
                    Flush();
                    tex.Append(Numbered(numbered));
                    break;
                case TextRun run:
                    var format = new RunFormat(
                        run.Format.Bold || basis.Bold,
                        run.Format.Italic || basis.Italic,
                        run.Format.Underline,
                        Font: run.Format.Font is { } own && !heading && !SameFont(own, _objectFont ?? style.FontFamily ?? MainFont) && (Source?.FontCommands.ContainsKey(own) ?? true) ? own : null,
                        Size: run.Format.Size,
                        Color: heading ? run.Format.Color : run.Format.Color ?? basis.Color,
                        Strike: run.Format.Strike,
                        Highlight: heading ? null : run.Format.Highlight,
                        Script: run.Format.Script,
                        SmallCaps: run.Format.SmallCaps,
                        UnderlineKind: run.Format.UnderlineKind,
                        DoubleStrike: run.Format.DoubleStrike,
                        AllCaps: run.Format.AllCaps);
                    // Un salto de columna sin columnas pasa a la página siguiente, como en Word.
                    var text = InColumns && !heading ? run.Text : run.Text.Replace('\v', '\f');
                    var pieces = text.Split('\f', '\v');
                    var position = -1;
                    for (var i = 0; i < pieces.Length; i++)
                    {
                        if (i > 0)
                        {
                            Flush();
                            tex.Append(heading ? " " : text[position] == '\v' ? "\n\\columnbreak\n" : "\n\\newpage\n");
                        }

                        position += pieces[i].Length + 1;

                        if (pieces[i].Length == 0)
                        {
                            continue;
                        }

                        if (groupFormat != format)
                        {
                            Flush();
                            groupFormat = format;
                        }

                        group.Append(Text(pieces[i], tab, heading));
                    }

                    break;
                case Equation equation when equation.Latex.Trim().Length > 0:
                    Flush();
                    tex.Append(Formula(equation, heading));
                    break;
                case Image image:
                    Flush();
                    var picture = Framed(Picture(image.ResourceId, image.Width, image.Height, image.Crop, available), image);
                    tex.Append(picture.Length > 0 && !heading ? Placed(picture, PictureNode(picture, 0, 0), image.Width, image.Height, image.Floating, available) : picture);
                    break;
                case PreservedInline { Shape: { } shape }:
                    Flush();
                    if (!heading)
                    {
                        tex.Append(ShapeContent(shape, available));
                    }

                    break;
                case PreservedInline preserved:
                    Flush();
                    if (preserved.Text.Length > 0)
                    {
                        Warn($"elemento sin equivalente en LaTeX ({preserved.Kind}): se escribe su texto");
                        tex.Append(Text(preserved.Text, tab, heading));
                    }

                    break;
            }
        }

        Flush();
        return EmptyLines(tex.ToString());
    }

    public string Styled(string text, RunFormat format, double baseSize)
    {
        if (format.Size is { } size && Math.Abs(size - baseSize) > 0.25)
        {
            var unit = ImitatesWord ? "bp" : string.Empty;
            text = Invariant($"{{\\fontsize{{{Number(size)}{unit}}}{{{Number(size * 1.2)}{unit}}}\\selectfont{(text is [' ', ..] ? "{}" : " ")}{text}}}");
        }

        if (format.Font is { } font)
        {
            text = FontCommand(font) switch { "\\ttfamily" => "\\texttt{", "\\sffamily" => "\\textsf{", "" => "\\textrm{", var command => "{" + command + "{}" } + text + "}";
        }

        if (format.Color is { } color && IsColor(color) && !color.Equals("000000", StringComparison.Ordinal))
        {
            Use("xcolor");
            text = "\\textcolor[HTML]{" + color.ToUpperInvariant() + "}{" + text + "}";
        }

        if (format.AllCaps)
        {
            text = "\\MakeUppercase{" + text + "}";
        }

        if (format.Underline)
        {
            // Los tipos de subrayado son los de ulem; el grueso y el de solo palabras quedan en uno sencillo.
            var command = format.UnderlineKind switch
            {
                UnderlineKind.DoubleLine => "uuline",
                UnderlineKind.Dotted => "dotuline",
                UnderlineKind.Dashed => "dashuline",
                UnderlineKind.Wave => "uwave",
                _ => null,
            };
            if (command is not null)
            {
                Use("ulem", "normalem");
            }

            text = "\\" + (command ?? "underline") + "{" + text + "}";
        }

        if (format.SmallCaps)
        {
            text = "\\textsc{" + text + "}";
        }

        if (format.Strike)
        {
            // normalem: sin él, ulem convierte \emph en subrayado en todo el documento.
            Use("ulem", "normalem");
            text = "\\sout{" + text + "}";
        }

        if (format.DoubleStrike)
        {
            // ulem no tiene tachado doble: \xout lo raya con barras, que también se ve como tachado.
            Use("ulem", "normalem");
            text = "\\xout{" + text + "}";
        }

        text = format.Script switch
        {
            ScriptPosition.Superscript => "\\textsuperscript{" + text + "}",
            ScriptPosition.Subscript => "\\textsubscript{" + text + "}",
            _ => text,
        };

        if (format.Highlight is { } highlight && IsColor(highlight))
        {
            Use("xcolor");
            text = "\\colorbox[HTML]{" + highlight.ToUpperInvariant() + "}{" + text + "}";
        }

        if (format.Italic)
        {
            text = "\\textit{" + text + "}";
        }

        if (format.Bold)
        {
            text = "\\textbf{" + text + "}";
        }

        return text;
    }

    private string Formula(Equation equation, bool heading)
    {
        var latex = LatexText.TrimFormula(equation.Latex);
        UseMath(latex);
        return equation.Display && !heading ? "\n\\[\n" + latex + "\n\\]\n" : "$" + latex + "$";
    }

    /// <summary>La imagen está en una figura del archivo: es la figura la que pasa a un lado, con su leyenda.</summary>
    public bool InFigure { get; set; }

    /// <summary>Marca delante de una imagen que cambia el lado de su figura; la sigue <c>{lado}{ancho}</c>, o <c>{}{}</c> si ya no va a un lado.</summary>
    public const char FigureSide = '\uE002';

    private string Picture(string resourceId, Length width, Length height, ImageCrop? crop, double available)
    {
        if (crop is null && DrawingOf(resourceId) is { } drawing)
        {
            return DrawingCode(drawing, width.Points, height.Points);
        }

        var path = FigurePath(resourceId);
        if (path is null)
        {
            return string.Empty;
        }

        if (Source?.Images.ContainsKey(resourceId) is not true && !path.EndsWith(".png", StringComparison.Ordinal) && !path.EndsWith(".jpg", StringComparison.Ordinal) && !path.EndsWith(".pdf", StringComparison.Ordinal))
        {
            Warn("imagen en un formato que LaTeX no admite (GIF, BMP, TIFF, EMF, WMF, SVG): se guarda pero no se incluye");
            return "\\fbox{" + Escape(path) + "}";
        }

        Use("graphicx");
        var size = width.Points > available
            ? "width=\\linewidth"
            : "width=" + Number(width.Points) + "bp,height=" + Number(height.Points) + "bp";
        if (crop is { } cut)
        {
            // Se mide lo que se escribe: el PDF, no su copia en píxeles.
            if (_document.Resources.Find(resourceId) is { } image && (image.Drawing is null ? PagePdf.Of(image) : null) is var pdf && LatexFigures.PixelSize((pdf ?? image).Bytes.Span, (pdf ?? image).Page) is { } pixels)
            {
                string Side(double part, double length) => Number(part * length * 72 / pixels.Dpi);
                size = $"trim={Side(cut.Left, pixels.Width)} {Side(cut.Bottom, pixels.Height)} {Side(cut.Right, pixels.Width)} {Side(cut.Top, pixels.Height)},clip," + size;
            }
            else
            {
                Warn("recorte de imagen: se exporta la imagen completa");
            }
        }

        // Una página de un PDF de varias, la suya: la del dibujo si la imagen es su copia en píxeles.
        if (_document.Resources.Find(resourceId) is { } shown && (shown.Vector ?? shown) is { ContentType: "application/pdf", Page: > 1 } paged)
        {
            size = "page=" + paged.Page.ToString(CultureInfo.InvariantCulture) + "," + size;
        }

        return "\\includegraphics[" + size + "]{" + path + "}";
    }

    /// <summary>Orden que pone una línea alrededor de una imagen: su color (como en HTML), su grosor y la imagen.</summary>
    internal const string FrameCommand = "ConMarco";

    /// <summary>La imagen con la línea de su marco. La sombra no pasa a LaTeX.</summary>
    private string Framed(string picture, Image image)
    {
        if (picture.Length == 0 || image.Frame is not { Line: { } line } frame || !IsColor(line))
        {
            return picture;
        }

        Use("xcolor");
        Define("\\newcommand{\\" + FrameCommand + "}[3]{{\\definecolor{marco}{HTML}{#1}\\setlength{\\fboxsep}{0pt}\\setlength{\\fboxrule}{#2}\\fcolorbox{marco}{white}{#3}}}");
        return "\\" + FrameCommand + "{" + line.ToUpperInvariant() + "}{" + Number(Math.Max(frame.LineWidth, 0.25)) + "bp}{" + picture + "}";
    }

    /// <summary>Añade una figura a la exportación con el siguiente número libre.</summary>
    private string NextFigure(string extension, ReadOnlyMemory<byte> bytes)
    {
        string path;
        var number = _figures.Count;
        do
        {
            path = Invariant($"{_figureFolder}/imagen{++number}.{extension}");
        }
        while ((Source ?? Placing)?.Text.Contains($"{_figureFolder}/imagen{number}.", StringComparison.Ordinal) ?? false); // Una imagen guardada antes no se pisa.

        _figures.Add(new LatexFigure(path, bytes));
        return path;
    }

    /// <summary>Ruta de la imagen dentro de la carpeta de figuras; la primera vez la añade a la exportación.</summary>
    private string? FigurePath(string resourceId)
    {
        if (_figurePaths.TryGetValue(resourceId, out var known))
        {
            return known;
        }

        if ((Source ?? Placing)?.Images.GetValueOrDefault(resourceId) is { } original)
        {
            return original;
        }

        string? path = null;
        if (_document.Resources.Find(resourceId) is { } found)
        {
            var resource = found.Vector is { ContentType: "application/postscript" } vector ? vector : PagePdf.Of(found) ?? found; // El dibujo, mejor que su copia.
            var extension = resource.ContentType.ToLowerInvariant() switch
            {
                "image/png" => "png",
                "image/jpeg" or "image/jpg" => "jpg",
                "application/pdf" => "pdf",
                "application/postscript" => "eps",
                "image/gif" => "gif",
                "image/bmp" => "bmp",
                "image/tiff" => "tif",
                "image/x-emf" or "image/emf" => "emf",
                "image/x-wmf" or "image/wmf" => "wmf",
                "image/svg+xml" => "svg",
                _ => "bin",
            };
            var bytes = resource.Bytes;
            if (extension is not ("png" or "jpg" or "pdf") && _painter?.ToPng(resource) is { } png)
            {
                (extension, bytes) = ("png", png);
            }

            path = NextFigure(extension, bytes);
        }
        else
        {
            Warn("imagen sin datos en el documento: se omite");
        }

        _figurePaths[resourceId] = path;
        return path;
    }

    /// <summary>Cuadro de texto, forma con imagen o grupo: su texto en un recuadro del mismo ancho.</summary>
    // ---------------------------------------------------------------- Utilidades

    /// <summary>Texto con los caracteres especiales de LaTeX escapados, tabulaciones y saltos de línea.</summary>
    private string Text(string text, string tab, bool heading)
    {
        var tex = new StringBuilder();
        var lines = text.Split('\n', '\v');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                tex.Append(heading ? " " : "\\newline{}");
            }

            tex.Append(Escape(lines[i]).Replace("\t", tab, StringComparison.Ordinal));
        }

        // El preámbulo de un .tex ajeno puede no tener la codificación T1 que exige \textquotedbl.
        return _hasStraightQuote ? tex.ToString() : tex.Replace("\\textquotedbl{}", "''").ToString();
    }

    /// <summary>
    /// Un <c>\newline</c> al principio de una línea vacía detiene LaTeX («There's no line here to end»): delante se
    /// pone una caja vacía, que es lo que hace Word con un salto en una línea vacía.
    /// </summary>
    private static string EmptyLines(string tex) =>
        LineStartBreak().Replace(tex, m => m.Groups[1].Value + "\\mbox{}\\newline{}");

    [GeneratedRegex(@"(^\s*|\\newline\{\}\s*|\\newpage\s*|\\\]\s*)\\newline\{\}")]
    private static partial Regex LineStartBreak();

    /// <summary>Escapa los caracteres que LaTeX interpreta.</summary>
    internal static string Escape(string text)
    {
        var tex = new StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '\\': tex.Append("\\textbackslash{}"); break;
                case '{' or '}' or '$' or '&' or '#' or '%' or '_': tex.Append('\\').Append(c); break;
                case '^': tex.Append("\\textasciicircum{}"); break;
                case '~': tex.Append("\\textasciitilde{}"); break;
                case '<': tex.Append("\\textless{}"); break;
                case '>': tex.Append("\\textgreater{}"); break;
                case '|': tex.Append("\\textbar{}"); break;
                case '"': tex.Append("\\textquotedbl{}"); break;
                case '[' or ']': tex.Append('{').Append(c).Append('}'); break; // No se confunde con un argumento opcional.
                case '\u00A0': tex.Append('~'); break;
                case '\u00AD': tex.Append("\\-"); break;
                case '\u2003': tex.Append("\\quad{}"); break;
                case '\u2002' or '\u2000': tex.Append("\\enspace{}"); break;
                case '\u2009' or '\u202F' or '\u2006': tex.Append("\\,"); break;
                case '\u2004' or '\u2005' or '\u205F': tex.Append("\\hspace{0.28em}"); break;
                case '\u200A': tex.Append("\\hspace{0.08em}"); break;
                case '\u200B' or '\u2060' or '\uFEFF': break;
                case '\u2011': tex.Append("\\mbox{-}"); break;
                case '-' when i + 1 < text.Length && text[i + 1] == '-': tex.Append("-{}"); break; // Sin ligadura «–».
                case '\r': break;
                case < ' ' when c != '\t': break; // La tabulación la sustituye quien llama.
                default: tex.Append(c); break;
            }
        }

        return tex.ToString();
    }

    private void Use(string package, string? option = null)
    {
        var index = _packages.FindIndex(p => p.Name == package);
        if (index < 0)
        {
            _packages.Add((package, new SortedSet<string>(StringComparer.Ordinal)));
            index = _packages.Count - 1;
        }

        if (option is not null)
        {
            _packages[index].Options.Add(option);
        }
    }

    public void Warn(string message) => _warnings[message] = _warnings.GetValueOrDefault(message) + 1;

    private static bool IsColor(string value) => value.Length == 6 && value.All(char.IsAsciiHexDigit);

    private static string Millimeters(Length length) => Number(length.Points * 25.4 / 72) + "mm";

    internal static string Number(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
