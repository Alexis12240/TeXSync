using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Lee una presentación escrita con el entorno <c>objeto</c> (ADR-0047) como la de PowerPoint de la que salió: cada diapositiva con
/// sus objetos en su sitio. El texto de todos los objetos lo lee de una vez <see cref="LatexReader"/>, separado por marcas.
/// </summary>
internal sealed partial class SlideObjectsReader
{
    private const string Marker = "\\newenvironment{objeto}";

    /// <summary>La letra de la presentación dentro de un objeto que lleva otra, solo para leerlo.</summary>
    private const string MainFontCommand = "\\fuentePrincipal";

    /// <summary>Separa el texto de un objeto del siguiente.</summary>
    private const char Separator = '\uE0F2';

    /// <summary>Empieza una celda pegada arriba o abajo de su fila.</summary>
    private const char TopCell = '\uE0F3';
    private const char BottomCell = '\uE0F4';

    /// <summary>Una celda que sigue a la de arriba.</summary>
    private const char ContinuedCell = '\uE0F5';

    /// <summary>Los objetos de una diapositiva a la que se escribe sin decir dónde van.</summary>
    private const string DefaultTitle = "papel=titulo,letra=32,renglon=38.4,vertical=centro";
    private const string DefaultBody = "papel=cuerpo,letra=24,renglon=28.8,separacion=10,sangria=22.5,colgante=22.5";

    private readonly string _s;
    private readonly int _start;
    private readonly int _end;
    private readonly Dictionary<string, string> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _fonts = new(StringComparer.Ordinal);
    private readonly List<string> _texts = [];
    private readonly List<(string Name, List<Item> Items)> _backdrops = [];
    private readonly Dictionary<string, ParagraphStyle> _looks = new(StringComparer.Ordinal);
    private readonly ImmutableDictionary<int, ListDefinition>.Builder _lists = ImmutableDictionary.CreateBuilder<int, ListDefinition>();
    private List<ImmutableArray<Block>> _read = [];
    private Document _inner = null!;
    private string? _mainFont;

    /// <summary>Un objeto escrito; <paramref name="Text"/> es el número de su texto.</summary>
    private sealed record Item(Dictionary<string, string> Options, double[] Box, int Text, TableLook Table);

    /// <summary>Lo que una tabla dice con sus órdenes: el alto de cada fila y sus líneas.</summary>
    private sealed class TableLook
    {
        public List<double> Rows { get; } = [];

        public double Rule { get; set; } = 0.4;

        public string? Color { get; set; }
    }

    private SlideObjectsReader(string text, int start, int end) => (_s, _start, _end) = (text, start, end);

    /// <param name="inner">Lee un <c>.tex</c> con el mismo preámbulo y otro cuerpo.</param>
    /// <returns><c>null</c> si no es una de esas presentaciones.</returns>
    public static Document? Read(LatexSource source, Func<string, Document> inner)
    {
        var text = source.Text;
        const string begin = "\\begin{document}";
        var start = text.IndexOf(begin, StringComparison.Ordinal);
        var end = text.LastIndexOf("\\end{document}", StringComparison.Ordinal);
        return start < 0 || end < start || source.Includes.Count > 0 || text.IndexOf(Marker, 0, start, StringComparison.Ordinal) < 0 || !text.AsSpan(0, start).Contains("{beamer}", StringComparison.Ordinal)
            ? null
            : new SlideObjectsReader(text, start + begin.Length, end).Read(source, inner, start);
    }

    private Document? Read(LatexSource source, Func<string, Document> inner, int preambleEnd)
    {
        var preamble = ReadPreamble(_s[..preambleEnd]);
        var frames = Frames().Matches(_s, _start).Where(m => m.Index < _end && !IsComment(m.Index)).Select(m => (m.Index, End: Math.Min(_end, m.Index + m.Length), m.Groups["options"].Value, Content: m.Groups["content"])).ToList();
        if (frames.Count == 0)
        {
            return null;
        }

        var slides = frames.ConvertAll(f => ReadFrame(_s, f.Content.Index, f.Content.Index + f.Content.Length));
        var body = new StringBuilder();
        foreach (var text in _texts)
        {
            body.Append(Separator).Append("\n\n").Append(text).Append("\n\n");
        }

        _inner = inner(preamble + (_mainFont is null ? $"\\newcommand{{{MainFontCommand}}}{{}}" : $"\\newfontfamily{{{MainFontCommand}}}{{{_mainFont}}}") + "\n\\begin{document}\n" + body.Append(Separator).Append("\n\\end{document}\n"));
        Split();
        var size = _inner.Page ?? PageSetup.Default;
        var (width, height) = (Whole(size.Width), Whole(size.Height));
        var sheets = new Dictionary<string, SlideSheet>(StringComparer.Ordinal);
        foreach (var (name, items) in _backdrops)
        {
            var shapes = items.ConvertAll(ShapeOf);
            var full = shapes.Count > 0 && shapes[0] is { Blocks.IsEmpty: true, X.Points: < 0.5, Y.Points: < 0.5 } first && first.Width.Points > width.Points - 1 && first.Height.Points > height.Points - 1 ? first : null;
            sheets[name] = new SlideSheet(name, full, [.. shapes.Skip(full is null ? 0 : 1)]);
        }

        var plain = new SlideSheet(null, null, []);
        var placed = new List<(Paragraph Anchor, PageSetup Page)>();
        for (var i = 0; i < slides.Count; i++)
        {
            var (backdrop, items, notes) = slides[i];
            var sheet = backdrop is not null ? sheets.GetValueOrDefault(backdrop, plain) : plain;
            sheet = frames[i].Value.Contains("beamer:0", StringComparison.Ordinal) ? sheet with { Hidden = true } : sheet;
            var objects = items.Select((item, at) => Placed(ShapeOf(item), at + 1, i + 1));
            placed.Add((Slides.Anchor(objects, null) with { Notes = notes }, Slides.Page(width, height, sheet)));
        }

        var normal = ParagraphStyle.Default with { FontFamily = _mainFont, FontSize = PlacedSlides.NormalSize, SpaceAfter = 0, SpaceBefore = 0, LineSpacing = 1, Language = _inner.Styles.DefaultParagraph.Language };
        var document = new Document([], source)
        {
            Kind = DocumentKind.Presentation,
            Resources = _inner.Resources,
            Info = _inner.Info,
            Hyphenation = _inner.Hyphenation,
            Styles = new StyleSheet(_looks.Values.ToImmutableDictionary(s => s.Id!, s => s with { Language = normal.Language }), ImmutableDictionary<string, BorderSet>.Empty, normal) { Lists = _lists.ToImmutable(), DefaultTabStop = 72, AddsParagraphSpacing = true },
        }.WithSlides(placed);
        document = document with { SlideLayouts = Layouts(document, sheets.Values.Append(plain)) };

        source.Body = new Story { Start = _start, End = _end };
        source.IsPlaced = true;
        for (var i = 0; i < document.Blocks.Length; i++)
        {
            var block = new SourceBlock { Node = document.Blocks[i], Scope = null, Start = frames[i].Index, End = frames[i].End, Story = source.Body, Index = i };
            block.Node = source.Register(document.Blocks[i], block);
            source.Body.Blocks.Add(block);
        }

        document = document with { Blocks = [.. source.Body.Blocks.Select(b => (Block)b.Node)] };
        if (_inner.Source is LatexSource read)
        {
            source.PendingDrawings.AddRange(read.PendingDrawings);
            foreach (var (id, path) in read.Images)
            {
                source.Images[id] = path;
            }
        }

        foreach (var (command, font) in _fonts)
        {
            source.FontCommands[font] = command;
        }

        foreach (var (name, style) in _styles)
        {
            source.ObjectStyles.TryAdd(style.Trim(), name);
        }

        source.Original = document;
        return document;
    }

    /// <summary>Las medidas en milímetros de <c>geometry</c> pierden milésimas: 960.01 puntos son 960.</summary>
    private static Length Whole(Length length) => Math.Abs(length.Points - Math.Round(length.Points)) < 0.05 ? Length.FromPoints(Math.Round(length.Points)) : length;

    private bool IsComment(int at)
    {
        var line = _s.LastIndexOf('\n', at) + 1;
        return _s[line..at].Contains('%', StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- El código

    /// <summary>Apunta aspectos, fondos y letras, y devuelve el preámbulo sin lo que solo entiende este lector.</summary>
    private string ReadPreamble(string preamble)
    {
        foreach (Match match in FontOrder().Matches(preamble))
        {
            var command = match.Groups["order"].Value switch { "setmainfont" => "\\rmfamily", "setsansfont" => "\\sffamily", "setmonofont" => "\\ttfamily", _ => match.Groups["command"].Value };
            _fonts.TryAdd(command, match.Groups["font"].Value.Trim());
        }

        _mainFont = _fonts.GetValueOrDefault("\\rmfamily");
        _fonts.Remove("\\rmfamily");
        var rest = new StringBuilder();
        var from = 0;
        foreach (Match match in Definition().Matches(preamble))
        {
            if (match.Index < from || LatexLexer.CloseBrace(preamble, match.Index + match.Length - 1, preamble.Length) is not (> 0 and var close))
            {
                continue;
            }

            var (name, content) = (match.Groups["name"].Value, match.Index + match.Length);
            if (match.Groups["kind"].Value == "estiloobjeto")
            {
                _styles[name] = preamble[content..close];
            }
            else
            {
                _backdrops.Add((name, ReadFrame(preamble, content, close).Items));
            }

            rest.Append(preamble, from, match.Index - from);
            from = close + 1;
        }

        rest.Append(preamble, from, preamble.Length - from);
        var kept = rest.ToString();
        var macros = kept.IndexOf(SlideObjects.FirstLine, StringComparison.Ordinal);
        var last = macros < 0 ? -1 : kept.IndexOf("\\makeatother", macros, StringComparison.Ordinal);
        return last < 0 ? kept : kept.Remove(macros, last + "\\makeatother".Length - macros);
    }

    /// <summary>El fondo, los objetos y las notas de un trozo; lo que va suelto es el título y el cuerpo.</summary>
    private (string? Backdrop, List<Item> Items, string? Notes) ReadFrame(string s, int at, int end)
    {
        string? backdrop = null;
        string? title = null;
        var items = new List<Item>();
        var notes = new List<string>();
        var loose = new StringBuilder();

        var open = LatexLexer.Blank(s, at, end);
        if (open < end && s[open] == '{' && LatexLexer.CloseBrace(s, open, end) is > 0 and var shut)
        {
            (title, at) = (s[(open + 1)..shut], shut + 1); // \begin{frame}{Título}
        }

        while (at < end)
        {
            if (s[at] == '%')
            {
                at = LatexLexer.Comment(s, at, end);
                continue;
            }

            if (s[at] != '\\')
            {
                loose.Append(s[at++]);
                continue;
            }

            var from = at;
            var name = LatexLexer.Command(s, at, end, out at);
            if (name is "fondo" or "frametitle" or "note" && Argument(s, ref at, end) is { } argument)
            {
                switch (name)
                {
                    case "fondo":
                        backdrop = argument.Trim();
                        break;
                    case "frametitle":
                        title = argument;
                        break;
                    default:
                        notes.Add(string.Join('\n', NoteBreak().Split(argument).Select(p => LatexLexer.PlainText(p, 0, p.Length))).Trim('\n'));
                        break;
                }
            }
            else if (name == "begin" && LatexLexer.Is(s, at, end, "{objeto}") && s.IndexOf("\\end{objeto}", at, end - at, StringComparison.Ordinal) is > 0 and var close)
            {
                at += "{objeto}".Length;
                items.AddRange(ReadObject(s, at, close) is { } item ? [item] : []);
                at = close + "\\end{objeto}".Length;
            }
            else
            {
                loose.Append(s, from, at - from);
            }
        }

        // Lo que se escribe a mano sin objeto va donde los títulos y el texto de las demás.
        if (title is { Length: > 0 })
        {
            items.Insert(0, Item("titulo", DefaultTitle, [54, 36, 852, 68], title));
        }

        if (loose.ToString().Trim() is { Length: > 0 } text)
        {
            items.Add(Item("cuerpo", DefaultBody, [54, 126, 852, 342], text));
        }

        return (backdrop, items, notes.Count > 0 ? string.Join('\n', notes) : null);

        Item Item(string style, string otherwise, double[] box, string content) => new(Options(_styles.GetValueOrDefault(style, otherwise)), box, Add(content, new TableLook()), new TableLook());
    }

    private static string? Argument(string s, ref int at, int end)
    {
        var open = LatexLexer.Blank(s, at, end);
        if (open >= end || s[open] != '{' || LatexLexer.CloseBrace(s, open, end) is not (> 0 and var close))
        {
            return null;
        }

        at = close + 1;
        return s[(open + 1)..close];
    }

    private Item? ReadObject(string s, int at, int end)
    {
        var options = string.Empty;
        var open = LatexLexer.Blank(s, at, end);
        if (open < end && s[open] == '[' && LatexLexer.CloseBracket(s, open, end) is > 0 and var close)
        {
            (options, at) = (s[(open + 1)..close], close + 1);
        }

        var box = new double[4];
        for (var i = 0; i < 4; i++)
        {
            if (Argument(s, ref at, end) is not { } value || !Number(value, out box[i]))
            {
                return null;
            }
        }

        var table = new TableLook();
        return new Item(Options(options), box, Add(s[at..end], table), table);
    }

    private static bool Number(string text, out double value) => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>Guarda un texto para leerlo con los demás; -1 si está vacío. Las órdenes de las tablas pasan a las corrientes.</summary>
    private int Add(string text, TableLook table)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return -1;
        }

        // El alto de una fila no cuenta la línea que lleva debajo.
        table.Rule = RuleWidth().Match(text) is { Success: true } own && Number(own.Groups[1].Value, out var wide) ? wide : table.Rule;
        table.Color = RuleColor().Match(text) is { Success: true } color ? color.Groups[1].Value.ToUpperInvariant() : null;
        text = RowHeight().Replace(text, m =>
        {
            table.Rows.Add((Number(m.Groups[1].Value, out var height) ? height : 0) + (m.Groups["ruled"].Success ? table.Rule : 0));
            return string.Empty;
        }).Replace(SlideObjects.LastColumn, string.Empty, StringComparison.Ordinal).Replace("\\sigue{}", ContinuedCell.ToString(), StringComparison.Ordinal);
        while (Cell().Match(text) is { Success: true } cell && LatexLexer.CloseBrace(text, cell.Index + cell.Length - 1, text.Length) is > 0 and var close)
        {
            text = text[..cell.Index] + (cell.Groups[1].Value == "b" ? BottomCell : TopCell) + text[(cell.Index + cell.Length)..close] + text[(close + 1)..];
        }

        _texts.Add(FrameNumber().Replace(text, SlideObjects.NumberMark).Replace("\\textrm{", "{" + MainFontCommand + "{}", StringComparison.Ordinal));
        return _texts.Count - 1;
    }

    /// <summary>Las opciones de un objeto, con las de los aspectos que nombra.</summary>
    private Dictionary<string, string> Options(string text, int depth = 0)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var from = 0;
        for (var at = 0; at <= text.Length; at++)
        {
            if (at < text.Length && text[at] == '{')
            {
                at = LatexLexer.CloseBrace(text, at, text.Length) is > 0 and var close ? close : at;
                continue;
            }

            if (at < text.Length && text[at] != ',')
            {
                continue;
            }

            var part = text[from..at].Trim();
            from = at + 1;
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? part : part[..equals].Trim();
            if (equals < 0 && depth < 5 && _styles.TryGetValue(name, out var style))
            {
                foreach (var (key, value) in Options(style, depth + 1))
                {
                    options[key] = value;
                }
            }
            else if (name.Length > 0)
            {
                var value = equals < 0 ? string.Empty : part[(equals + 1)..].Trim();
                options[name] = value is ['{', .., '}'] ? value[1..^1] : value;
            }
        }

        return options;
    }

    // ---------------------------------------------------------------- Los objetos

    /// <summary>Reparte los bloques leídos entre los objetos.</summary>
    private void Split()
    {
        var parts = new List<ImmutableArray<Block>.Builder>();
        foreach (var block in _inner.Blocks)
        {
            if (block is Paragraph && block.PlainText.Trim() is [Separator])
            {
                parts.Add(ImmutableArray.CreateBuilder<Block>());
            }
            else if (parts.Count > 0)
            {
                parts[^1].Add(block);
            }
        }

        _read = parts.ConvertAll(p => p.ToImmutable());
    }

    private static double Value(Item item, string key, double otherwise) => item.Options.TryGetValue(key, out var text) && Number(text, out var value) ? value : otherwise;

    private static Inline Placed(Shape shape, int order, int number)
    {
        var floating = Slides.At(shape.X, shape.Y, order);
        if (shape.IsPlainPicture)
        {
            return new Image(shape.Picture!, shape.Width, shape.Height, Crop: shape.Crop) { Floating = floating };
        }

        return Slides.Place(shape with
        {
            X = default,
            Y = default,
            Floating = floating,
            Blocks = [.. shape.Blocks.Select(b => b is Paragraph p ? p with { Inlines = [.. p.Inlines.Select(i => i is PreservedInline { Kind: Slides.NumberField } field ? field with { Text = number.ToString(CultureInfo.InvariantCulture) } : i)] } : b)],
        });
    }

    private Shape ShapeOf(Item item)
    {
        var options = item.Options;
        var (width, height) = (item.Box[2], item.Box[3]);
        var blocks = item.Text >= 0 && item.Text < _read.Count ? _read[item.Text] : [];
        var shape = new Shape(Length.FromPoints(width), Length.FromPoints(height), [])
        {
            X = Length.FromPoints(item.Box[0]),
            Y = Length.FromPoints(item.Box[1]),
            Geometry = ShapeGeometry.Rectangle,
            Rotation = Value(item, "giro", 0),
            Role = SlideObjects.RoleOf(options.GetValueOrDefault("papel")),
            Fill = options.ContainsKey("hasta") ? null : Color("relleno"),
            FillOpacity = Value(item, "opacidad", 1),
            Line = Color("borde"),
            LineWidth = Value(item, "grosor", 0.75),
            Dash = options.GetValueOrDefault("linea") switch { "rayas" => LineDash.Dash, "puntos" => LineDash.Dot, _ => LineDash.Solid },
            HeadArrow = options.GetValueOrDefault("flecha") is "inicio" or "ambas",
            TailArrow = options.GetValueOrDefault("flecha") is "fin" or "ambas",
            TextAnchor = options.GetValueOrDefault("vertical") switch { "centro" => ShapeTextAnchor.Center, "abajo" => ShapeTextAnchor.Bottom, _ => ShapeTextAnchor.Top },
            NoWrap = options.ContainsKey("sincorte"),
        };
        if (Color("relleno") is { } first && Color("hasta") is { } last)
        {
            shape = shape with { Gradient = new ShapeGradient([new GradientStop(0, first), new GradientStop(1, last)], Value(item, "angulo", 0), options.ContainsKey("radial")) };
        }

        var margins = (options.GetValueOrDefault("margenes") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(m => Number(m, out var value) ? value : 0).ToList();
        shape = shape with
        {
            PaddingLeft = Length.FromPoints(margins.ElementAtOrDefault(0)),
            PaddingTop = Length.FromPoints(margins.ElementAtOrDefault(1)),
            PaddingRight = Length.FromPoints(margins.ElementAtOrDefault(2)),
            PaddingBottom = Length.FromPoints(margins.ElementAtOrDefault(3)),
        };
        shape = Outlined(shape, item);

        if (blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>().FirstOrDefault() is { } image && blocks.All(b => b is Paragraph && b.PlainText.Trim().Length == 0))
        {
            return shape with { Picture = image.ResourceId, Crop = image.Crop, Role = SlideRole.None };
        }

        return shape with { Blocks = Texts(blocks, item) };

        string? Color(string key) => options.GetValueOrDefault(key) is { Length: 6 } color && color.All(char.IsAsciiHexDigit) ? color.ToUpperInvariant() : null;
    }

    private static Shape Outlined(Shape shape, Item item)
    {
        if (item.Options.ContainsKey("elipse"))
        {
            // El texto de una elipse va en el rectángulo que cabe dentro; en el .tex, eso es parte de los márgenes.
            Length Inside(Length margin, double side) => Length.FromPoints(Math.Max(0, margin.Points - (0.1464 * side)));
            return shape with
            {
                Geometry = ShapeGeometry.Ellipse,
                PaddingLeft = Inside(shape.PaddingLeft, item.Box[2]),
                PaddingRight = Inside(shape.PaddingRight, item.Box[2]),
                PaddingTop = Inside(shape.PaddingTop, item.Box[3]),
                PaddingBottom = Inside(shape.PaddingBottom, item.Box[3]),
            };
        }

        var (width, height) = (item.Box[2], item.Box[3]);
        if (item.Options.ContainsKey("redondeo"))
        {
            return shape with { Geometry = ShapeGeometry.RoundedRectangle, Corner = Value(item, "redondeo", 0) / Math.Max(1, Math.Min(width, height)) };
        }

        if (!item.Options.TryGetValue("trazo", out var path) || width < 0 || height < 0)
        {
            return shape;
        }

        var steps = ImmutableArray.CreateBuilder<PathStep>();
        var points = new List<(double X, double Y)>();
        var curves = false;
        double Part(string text, double whole) => Number(text, out var value) && whole > 0 ? value / whole : 0;
        foreach (Match token in PathToken().Matches(path))
        {
            if (!token.Groups["x"].Success)
            {
                curves |= token.Value == "controls";
                if (token.Value == "cycle")
                {
                    steps.Add(new PathStep(PathCommand.Close));
                }

                continue;
            }

            points.Add((Part(token.Groups["x"].Value, width), Part(token.Groups["y"].Value, height)));
            if (curves && points.Count < 3)
            {
                continue;
            }

            var (x, y) = points[^1];
            var jumps = !curves && steps.Count > 0 && !path[..token.Index].TrimEnd().EndsWith("--", StringComparison.Ordinal);
            steps.Add(curves ? new PathStep(PathCommand.Curve, x, y, points[0].X, points[0].Y, points[1].X, points[1].Y) : new PathStep(steps.Count == 0 || jumps ? PathCommand.Move : PathCommand.Line, x, y));
            (curves, points) = (false, []);
        }

        if (steps is [{ Command: PathCommand.Move } a, { Command: PathCommand.Line } b] && Math.Abs(Math.Abs(a.X - b.X) - (width > 0 ? 1 : 0)) < 0.01 && Math.Abs(Math.Abs(a.Y - b.Y) - (height > 0 ? 1 : 0)) < 0.01)
        {
            return shape with { Geometry = ShapeGeometry.Line, FlipHorizontal = a.X > b.X, FlipVertical = a.Y > b.Y };
        }

        return steps.Count == 0 ? shape : shape with { Paths = [new ShapePath(steps.ToImmutable(), shape.Fill is not null || shape.Gradient is not null, shape.Line is not null)] };
    }

    /// <summary>El texto de un objeto con el estilo que dicen sus opciones.</summary>
    private ImmutableArray<Block> Texts(ImmutableArray<Block> blocks, Item item)
    {
        if (blocks.IsEmpty)
        {
            return [];
        }

        var options = item.Options;
        var font = options.GetValueOrDefault("fuente") is { } command ? _fonts.GetValueOrDefault(command.Trim(), _mainFont ?? string.Empty) : _mainFont;
        font = string.IsNullOrEmpty(font) ? null : font;
        var size = Value(item, "letra", PlacedSlides.NormalSize);
        var isTable = blocks.Any(b => b is Table);
        var look = ParagraphStyle.Default with
        {
            FontSize = size,
            FontFamily = font,
            Color = options.GetValueOrDefault("color") is { Length: 6 } color ? color.ToUpperInvariant() : "000000",
            Bold = options.ContainsKey("negrita"),
            Italic = options.ContainsKey("cursiva"),
            Alignment = options.GetValueOrDefault("alinea") switch { "centro" => ParagraphAlignment.Center, "derecha" => ParagraphAlignment.Right, "justificada" => ParagraphAlignment.Justify, _ => ParagraphAlignment.Left },
            LineSpacing = Math.Round(Value(item, "renglon", size * 1.2) / (size * Fonts.LineHeight(font)), 2),
            SpaceBefore = isTable ? 0 : Value(item, "separacion", 0),
            SpaceAfter = 0,
            FirstLineIndent = 0,
        };
        var key = look.ToString();
        if (!_looks.TryGetValue(key, out var style))
        {
            var number = (_looks.Count + 1).ToString(CultureInfo.InvariantCulture);
            _looks[key] = style = look with { Id = "Objeto" + number, Name = "Objeto " + number };
        }

        var (indent, hanging) = (Value(item, "sangria", 18), Value(item, "colgante", 18));
        var lists = new Dictionary<int, int>();
        return [.. blocks.Select<Block, Block>(b => b switch
        {
            Table table => MappedTable(table),
            Paragraph paragraph => Mapped(paragraph, inTable: false),
            _ => new Paragraph(style.Id, [new TextRun(b.PlainText)]),
        })];

        Table MappedTable(Table table) => table with
        {
            Origin = null,
            Wrapper = null,
            Alignment = ParagraphAlignment.Left,
            Borders = default,
            Rows = [.. Joined(table.Rows).Select((r, i) => r with
            {
                Origin = null,
                Wrapper = null,
                MinHeight = i < item.Table.Rows.Count ? Length.FromPoints(item.Table.Rows[i]) : r.MinHeight,
                Cells = [.. r.Cells.Select((c, at) => Cell(c, table, i, at))],
            })],
        };

        TableCell Cell(TableCell cell, Table table, int row, int at)
        {
            var first = cell.PlainText.TrimStart();
            var (all, none) = (table.Borders, new Border(BorderStyle.None, 0));
            Border? Painted(Border? line) => line is { IsVisible: true, Color: null } plain ? plain with { Color = item.Table.Color, WidthPoints = item.Table.Rule } : line;
            return cell with
            {
                Origin = null,
                Borders = new BorderSet( // PowerPoint no tiene bordes de tabla: cada celda lleva los suyos.
                    Top: row == 0 ? cell.Borders.Top ?? all.Top ?? none : null,
                    Bottom: cell.Merge != VerticalMerge.None && row < table.Rows.Length - 1 ? cell.Borders.Bottom : cell.Borders.Bottom ?? (row == table.Rows.Length - 1 ? all.Bottom : all.InsideHorizontal) ?? none,
                    Left: at == 0 ? Painted(cell.Borders.Left ?? all.Left ?? none) : null,
                    Right: Painted(cell.Borders.Right ?? (at == table.Rows[row].Cells.Length - 1 ? all.Right : all.InsideVertical) ?? none)),
                Wrapper = null,
                VerticalAlignment = first.StartsWith(TopCell) ? CellAlignment.Top : first.StartsWith(BottomCell) ? CellAlignment.Bottom : CellAlignment.Center,
                Blocks = [.. cell.Blocks.Select(b => b is Paragraph paragraph ? Mapped(paragraph, inTable: true) : new Paragraph(style.Id, [new TextRun(b.PlainText)]))],
            };
        }

        Paragraph Mapped(Paragraph paragraph, bool inTable)
        {
            ListItem? list = null;
            var format = ParagraphFormat.None;
            if (_inner.Styles.ListOf(paragraph) is { } own && _inner.Styles.Lists.GetValueOrDefault(own.List) is { } definition)
            {
                if (!lists.TryGetValue(own.List, out var id))
                {
                    lists[own.List] = id = 1001 + _lists.Count;
                    _lists[id] = new ListDefinition(id, [.. definition.Levels.Select((l, i) => (l.Format == NumberFormat.Bullet ? ListDefinition.Default(numbered: false, id).Level(0)! with { Text = i == 1 ? "–" : "•" } : l) with { LeftIndent = indent * (i + 1), FirstLineIndent = -hanging })]);
                }

                list = new ListItem(id, own.Level);
                format = format with { LeftIndent = indent * (own.Level + 1), FirstLineIndent = -hanging };
            }

            var resolved = _inner.Styles.Resolve(paragraph);
            var alignment = inTable ? paragraph.Alignment ?? resolved.Alignment : paragraph.Alignment;
            return new Paragraph(style.Id, [.. paragraph.Inlines.SelectMany(MappedInline)])
            {
                List = list,
                Format = format,
                Alignment = alignment is null or ParagraphAlignment.Justify || alignment == style.Alignment ? null : alignment,
            };
        }

        IEnumerable<Inline> MappedInline(Inline inline)
        {
            if (inline is not TextRun run)
            {
                return [(Inline)((Node)inline with { Origin = null })];
            }

            var format = run.Format with
            {
                Font = run.Format.Font is { } other && !other.Equals(font, StringComparison.OrdinalIgnoreCase) ? other : null,
                Size = run.Format.Size is { } points && Math.Abs(points - size) > 0.2 ? Math.Round(points * 2) / 2 : null,
            };
            var parts = run.Text.Trim(TopCell, BottomCell, ContinuedCell).Split(SlideObjects.NumberMark);
            return parts.SelectMany((part, i) => (IEnumerable<Inline>)
            [
                .. i > 0 ? [new PreservedInline(Slides.NumberField, "1") { Format = format }] : Array.Empty<Inline>(),
                .. part.Length > 0 ? [new TextRun(part, format) { Wrapper = run.Wrapper }] : Array.Empty<Inline>(),
            ]);
        }
    }

    /// <summary>Las filas con sus celdas combinadas hacia abajo: LaTeX escribe la de arriba y marca las que la siguen.</summary>
    private static List<TableRow> Joined(ImmutableArray<TableRow> rows)
    {
        var joined = rows.ToList();
        for (var r = 1; r < joined.Count; r++)
        {
            var column = 0;
            for (var c = 0; c < joined[r].Cells.Length; column += joined[r].Cells[c].GridSpan, c++)
            {
                if (joined[r].Cells[c].PlainText.Trim() is not [ContinuedCell])
                {
                    continue;
                }

                joined[r] = joined[r] with { Cells = joined[r].Cells.SetItem(c, joined[r].Cells[c] with { Merge = VerticalMerge.Continue }) };
                var at = 0;
                for (var up = 0; up < joined[r - 1].Cells.Length; at += joined[r - 1].Cells[up].GridSpan, up++)
                {
                    if (at == column && joined[r - 1].Cells[up].Merge == VerticalMerge.None)
                    {
                        joined[r - 1] = joined[r - 1] with { Cells = joined[r - 1].Cells.SetItem(up, joined[r - 1].Cells[up] with { Merge = VerticalMerge.Restart }) };
                    }
                }
            }
        }

        return joined;
    }

    /// <summary>Una maqueta por fondo, con el título y el texto vacíos donde los tiene la primera diapositiva que lo usa.</summary>
    private static ImmutableArray<SlideLayout> Layouts(Document document, IEnumerable<SlideSheet> sheets)
    {
        var layouts = ImmutableArray.CreateBuilder<SlideLayout>();
        foreach (var sheet in sheets)
        {
            var slide = Enumerable.Range(0, document.Blocks.Length).FirstOrDefault(i => document.PageOf(i).Slide?.Layout == sheet.Layout, -1);
            if (slide < 0)
            {
                continue;
            }

            var shapes = document.ObjectsOf(slide).Select(o => o.Shape).Where(s => s.Role is SlideRole.Title or SlideRole.Subtitle or SlideRole.Body)
                .Select(s => s with { X = s.Floating!.OffsetX ?? default, Y = s.Floating.OffsetY ?? default, Floating = null, Blocks = [new Paragraph((s.Blocks.FirstOrDefault() as Paragraph)?.StyleId, [])] });
            layouts.Add(new SlideLayout(sheet.Layout ?? string.Empty, sheet.Layout is { } name ? char.ToUpperInvariant(name[0]) + name[1..] : "En blanco", sheet, [.. shapes]));
        }

        return layouts.ToImmutable();
    }

    [GeneratedRegex(@"\\begin\{frame\}(?<options>(?:<[^>\n]*>)?(?:\[[^\]\n]*\])*)(?<content>.*?)\\end\{frame\}", RegexOptions.Singleline)]
    private static partial Regex Frames();

    [GeneratedRegex(@"\\(?<order>setmainfont|setsansfont|setmonofont|renewfontfamily)(?:\{(?<command>\\\w+)\})?\{(?<font>[^{}]+)\}")]
    private static partial Regex FontOrder();

    [GeneratedRegex(@"(?<=^|\n)\\(?<kind>estiloobjeto|nuevofondo)\{(?<name>[^{}]+)\}\s*\{")]
    private static partial Regex Definition();

    [GeneratedRegex(@"\\setlength\{\\arrayrulewidth\}\{([\d.]+)bp\}")]
    private static partial Regex RuleWidth();

    [GeneratedRegex(@"\\arrayrulecolor\[HTML\]\{([0-9A-Fa-f]{6})\}")]
    private static partial Regex RuleColor();

    [GeneratedRegex(@"\s*&\s*\\alto\{([\d.]+)\}(?=(?:\s*\\\\\*?\s*(?<ruled>\\[hc]line))?)")]
    private static partial Regex RowHeight();

    [GeneratedRegex(@"\\celda\{(\w)\}\{[\d.]+\}\{")]
    private static partial Regex Cell();

    [GeneratedRegex(@"\\insertframenumber(?:\{\}|(?![a-zA-Z]))")]
    private static partial Regex FrameNumber();

    [GeneratedRegex(@"\\par(?![a-zA-Z])\s*|\\\\")]
    private static partial Regex NoteBreak();

    [GeneratedRegex(@"\((?<x>-?[\d.]+)(?:bp)?\s*,\s*(?<y>-?[\d.]+)(?:bp)?\)|controls|cycle")]
    private static partial Regex PathToken();
}
