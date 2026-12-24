using System.Collections.Immutable;
using System.Globalization;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <summary>Viñeta de un nivel: ninguna, un carácter o un número automático.</summary>
internal sealed record Bullet(NumberFormat Format, string Text, int Start = 1)
{
    public static Bullet None { get; } = new(NumberFormat.None, string.Empty);
}

/// <summary>
/// Formato de texto de uno de los nueve niveles de PowerPoint (<c>a:lvl1pPr</c>...). Cada valor <c>null</c> lo hereda: del
/// patrón a la maqueta y de ella a la diapositiva. Medidas y tamaños en puntos.
/// </summary>
internal sealed record TextLevel
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    public ParagraphAlignment? Alignment { get; init; }

    public double? Left { get; init; }

    public double? Indent { get; init; }

    public double? Right { get; init; }

    /// <summary>Interlineado proporcional (1 = sencillo); excluye <see cref="LineHeight"/>.</summary>
    public double? LineSpacing { get; init; }

    public double? LineHeight { get; init; }

    /// <summary>Espacio antes, en puntos o como parte del tamaño de la letra (<see cref="BeforeShare"/>).</summary>
    public double? Before { get; init; }

    public double? BeforeShare { get; init; }

    public double? After { get; init; }

    public double? AfterShare { get; init; }

    public Bullet? Bullet { get; init; }

    public string? BulletFont { get; init; }

    /// <summary>Tamaño de la viñeta respecto al del texto.</summary>
    public double? BulletScale { get; init; }

    /// <summary>Tamaño de la viñeta en puntos; excluye <see cref="BulletScale"/>.</summary>
    public double? BulletSize { get; init; }

    /// <summary>Color propio de la viñeta; <c>null</c> si lleva el del texto.</summary>
    public string? BulletColor { get; init; }

    /// <summary>
    /// Tabulaciones propias, como <c>1270000 l|2540000 r</c> (en EMU): una lista del archivo sustituye entera a la heredada. Va en
    /// texto para que dos niveles iguales lo sean.
    /// </summary>
    public string? Tabs { get; init; }

    /// <summary>Distancia entre las tabulaciones predeterminadas.</summary>
    public double? DefaultTab { get; init; }

    /// <summary>Tamaño desde el que se ajusta el espacio entre pares de letras; 0 si nunca.</summary>
    public double? Kern { get; init; }

    public double? Size { get; init; }

    public bool? Bold { get; init; }

    public bool? Italic { get; init; }

    public UnderlineKind? Underline { get; init; }

    /// <summary>Subrayado apagado de forma explícita sobre uno heredado.</summary>
    public bool? Underlined { get; init; }

    /// <summary>Líneas de tachado: 0, 1 o 2.</summary>
    public int? Strike { get; init; }

    public ScriptPosition? Script { get; init; }

    /// <summary>Mayúsculas: 0 ninguna, 1 versalitas, 2 todas.</summary>
    public int? Caps { get; init; }

    /// <summary>Espacio que se añade detrás de cada letra (<c>spc</c>), en puntos.</summary>
    public double? LetterSpacing { get; init; }

    public string? Color { get; init; }

    public string? Highlight { get; init; }

    public string? Font { get; init; }

    /// <summary>Relleno, línea y efectos de las letras, juntando los de todos los niveles.</summary>
    private XElement? Letters { get; init; }

    /// <summary>El aspecto de <see cref="Letters"/>; <c>null</c> si son de un color liso.</summary>
    public TextPaint? Paint { get; init; }

    /// <summary>El espacio antes en puntos para una letra de este tamaño.</summary>
    public double SpaceBefore => Before ?? ((BeforeShare ?? 0) * (Size ?? 18) * 1.2);

    public double SpaceAfter => After ?? ((AfterShare ?? 0) * (Size ?? 18) * 1.2);

    /// <summary>La viñeta se ve igual que la de otro nivel.</summary>
    public bool HasSameBullet(TextLevel other) => Bullet == other.Bullet && (Bullet is not { Format: not NumberFormat.None }
        || (BulletFont, BulletColor, BulletScale, BulletSize) == (other.BulletFont, other.BulletColor, other.BulletScale, other.BulletSize));

    /// <summary>Estos valores con los de unas propiedades de párrafo (<c>a:pPr</c>, <c>a:lvlNpPr</c>) encima.</summary>
    public TextLevel With(XElement? properties, TextLook look)
    {
        if (properties is null)
        {
            return this;
        }

        var level = this with
        {
            Alignment = AlignmentOf((string?)properties.Attribute("algn")) ?? Alignment,
            Left = Points(properties, "marL") ?? Left,
            Indent = Points(properties, "indent") ?? Indent,
            Right = Points(properties, "marR") ?? Right,
            DefaultTab = Points(properties, "defTabSz") ?? DefaultTab,
            Tabs = properties.Element(A + "tabLst") is { } tabs
                ? string.Join('|', tabs.Elements(A + "tab").Select(t => $"{(string?)t.Attribute("pos") ?? "0"} {(string?)t.Attribute("algn") ?? "l"}"))
                : Tabs,
        };
        if (Spacing(properties.Element(A + "lnSpc")) is var (lineShare, linePoints))
        {
            level = level with { LineSpacing = lineShare, LineHeight = linePoints };
        }

        if (Spacing(properties.Element(A + "spcBef")) is var (beforeShare, before))
        {
            level = level with { BeforeShare = beforeShare, Before = before };
        }

        if (Spacing(properties.Element(A + "spcAft")) is var (afterShare, after))
        {
            level = level with { AfterShare = afterShare, After = after };
        }

        if (properties.Element(A + "buFont") is { } font)
        {
            level = level with { BulletFont = (string?)font.Attribute("typeface") };
        }

        if (Measures.Integer((string?)properties.Element(A + "buSzPct")?.Attribute("val")) is { } percent)
        {
            level = level with { BulletScale = percent / 100_000.0, BulletSize = null };
        }
        else if (Measures.Integer((string?)properties.Element(A + "buSzPts")?.Attribute("val")) is { } points)
        {
            level = level with { BulletScale = null, BulletSize = points / 100.0 };
        }
        else if (properties.Element(A + "buSzTx") is not null)
        {
            level = level with { BulletScale = null, BulletSize = null };
        }

        if (properties.Element(A + "buClr") is { } color)
        {
            level = level with { BulletColor = look.Color(color.Elements().FirstOrDefault()) };
        }
        else if (properties.Element(A + "buClrTx") is not null)
        {
            level = level with { BulletColor = null };
        }

        if (properties.Element(A + "buFontTx") is not null)
        {
            level = level with { BulletFont = null };
        }

        level = level with { Bullet = BulletOf(properties) ?? level.Bullet };
        return level.WithRun(properties.Element(A + "defRPr"), look);
    }

    /// <summary>Estos valores con los de unas propiedades de texto (<c>a:rPr</c>, <c>a:defRPr</c>, <c>a:endParaRPr</c>) encima.</summary>
    public TextLevel WithRun(XElement? properties, TextLook look)
    {
        if (properties is null)
        {
            return this;
        }

        var underline = (string?)properties.Attribute("u");
        var level = this with
        {
            Size = Measures.Integer((string?)properties.Attribute("sz")) is { } size ? size / 100.0 : Size,
            Bold = Flag(properties, "b") ?? Bold,
            Italic = Flag(properties, "i") ?? Italic,
            Underlined = underline is null ? Underlined : underline != "none",
            Underline = underline is null ? Underline : UnderlineOf(underline),
            Strike = (string?)properties.Attribute("strike") switch { null => Strike, "sngStrike" => 1, "dblStrike" => 2, _ => 0 },
            Script = Measures.Integer((string?)properties.Attribute("baseline")) switch
            {
                null => Script,
                > 0 => ScriptPosition.Superscript,
                < 0 => ScriptPosition.Subscript,
                _ => ScriptPosition.Normal,
            },
            Caps = (string?)properties.Attribute("cap") switch { null => Caps, "small" => 1, "all" => 2, _ => 0 },
            LetterSpacing = Measures.Integer((string?)properties.Attribute("spc")) is { } spacing ? spacing / 100.0 : LetterSpacing,
            Color = look.Color(properties.Element(A + "solidFill")?.Elements().FirstOrDefault())
                ?? look.Color(properties.Element(A + "gradFill")?.Descendants(A + "gs").FirstOrDefault()?.Elements().FirstOrDefault()) ?? Color,
            Highlight = look.Color(properties.Element(A + "highlight")?.Elements().FirstOrDefault()) ?? Highlight,
            Font = look.Font((string?)properties.Element(A + "latin")?.Attribute("typeface")) ?? Font,
            Kern = Measures.Integer((string?)properties.Attribute("kern")) is { } kern ? kern / 100.0 : Kern,
        };
        var own = properties.Elements().Where(e => e.Name.LocalName is "ln" or "effectLst" || IsFill(e)).ToList();
        if (own.Count == 0)
        {
            return level;
        }

        var kept = Letters?.Elements().Where(e => !own.Exists(o => o.Name == e.Name || (IsFill(o) && IsFill(e)))) ?? [];
        var letters = new XElement(A + "rPr", kept, own);
        var special = letters.Elements().Any(e => e.Name.LocalName != "solidFill") || letters.Descendants(A + "alpha").Any();
        return level with { Letters = letters, Paint = special ? look.Paint(letters, level.Color) : null };
    }

    private static bool IsFill(XElement element) => element.Name.LocalName is "solidFill" or "gradFill" or "noFill" or "pattFill" or "blipFill" or "grpFill";

    /// <summary>Cómo se ven las letras si no son de un color liso, para saber si cambian.</summary>
    public TextPaint? Seen => Seeing(Paint?.On(new RunFormat(Color: Paint.Color)) ?? default, Color);

    /// <summary>Cómo se ven las letras con un formato, si no son de un color liso.</summary>
    public static TextPaint? Seeing(RunFormat format, string? color) => TextPaint.Of(format, color) is { } look ? new TextPaint(look, true, null) : null;

    /// <summary>Estos valores con el formato directo de un fragmento del modelo encima.</summary>
    public TextLevel With(RunFormat format) => this with
    {
        Size = format.Size ?? Size,
        Bold = format.Bold || Bold == true,
        Italic = format.Italic || Italic == true,
        Underlined = format.Underline,
        Underline = format.UnderlineKind,
        Strike = format.DoubleStrike ? 2 : format.Strike ? 1 : 0,
        Script = format.Script,
        Caps = format.AllCaps ? 2 : format.SmallCaps ? 1 : 0,
        LetterSpacing = format.LetterSpacing,
        Color = format.Color ?? Color,
        Highlight = format.Highlight,
        Font = format.Font ?? Font,
    };

    /// <summary>El formato directo que convierte el texto de un estilo con los valores <paramref name="style"/> en este.</summary>
    public RunFormat Over(TextLevel style)
    {
        var format = Simple(style);
        return Paint is { } paint ? new TextPaint(paint.Look, paint.Filled, format.Color).On(format) : format;
    }

    private RunFormat Simple(TextLevel style) => new(
        Bold: Bold == true && style.Bold != true,
        Italic: Italic == true && style.Italic != true,
        Underline: Underlined == true,
        Font: Font == style.Font ? null : Font,
        Size: Size == style.Size ? null : Size,
        Color: Color == style.Color ? null : Color,
        Strike: Strike == 1,
        Highlight: Highlight,
        Script: Script ?? ScriptPosition.Normal,
        SmallCaps: Caps == 1,
        UnderlineKind: Underlined == true ? Underline ?? UnderlineKind.Line : UnderlineKind.Line,
        DoubleStrike: Strike == 2,
        AllCaps: Caps == 2)
    {
        LetterSpacing = LetterSpacing is null or 0 ? null : LetterSpacing, // Como las mayúsculas, va siempre en el fragmento y no en el estilo.
    };

    /// <summary>El formato directo de párrafo que lleva de un estilo con los valores <paramref name="style"/> a este.</summary>
    public ParagraphFormat FormatOver(TextLevel style)
    {
        static double? Differs(double value, double inherited) => Math.Abs(value - inherited) < 0.001 ? null : value;
        var line = LineSpacing != style.LineSpacing || LineHeight != style.LineHeight;
        var format = new ParagraphFormat(
            SpaceBefore: Differs(SpaceBefore, style.SpaceBefore),
            SpaceAfter: Differs(SpaceAfter, style.SpaceAfter),
            LineSpacing: line ? LineSpacing : null,
            ExactLineHeight: line ? LineHeight : null,
            LeftIndent: Differs(Left ?? 0, style.Left ?? 0),
            RightIndent: Differs(Right ?? 0, style.Right ?? 0),
            FirstLineIndent: Differs(Indent ?? 0, style.Indent ?? 0));
        return format == ParagraphFormat.None ? ParagraphFormat.None : format;
    }

    /// <summary>El nivel como estilo de párrafo del modelo.</summary>
    public ParagraphStyle ToStyle(string? id, string name, int? heading, ListItem? list) => ParagraphStyle.Default with
    {
        Id = id,
        Name = name,
        FontFamily = Font,
        FontSize = Size ?? 18,
        Bold = Bold ?? false,
        Italic = Italic ?? false,
        Color = Color,
        HeadingLevel = heading,
        Alignment = Alignment ?? ParagraphAlignment.Left,
        SpaceBefore = SpaceBefore,
        SpaceAfter = SpaceAfter,
        SpaceBeforeShare = Before is null && BeforeShare > 0 ? BeforeShare : null,
        SpaceAfterShare = After is null && AfterShare > 0 ? AfterShare : null,
        Tabs = TabStops(),
        DefaultTabStop = DefaultTab,
        KernFrom = Kern switch { null => 12, 0 => double.PositiveInfinity, var kern => kern },
        LineSpacing = LineSpacing ?? 1,
        ExactLineHeight = LineHeight,
        LeftIndent = Left ?? 0,
        RightIndent = Right ?? 0,
        FirstLineIndent = Indent ?? 0,
        List = list,
        WidowControl = false,
    };

    private ImmutableArray<TabStop> TabStops() => Tabs is not { Length: > 0 } ? [] :
    [
        .. Tabs.Split('|').Select(t => t.Split(' ')).Select(t => new TabStop(new Length(Measures.Integer(t[0]) ?? 0).Points, t[1] switch
        {
            "r" => TabAlignment.Right,
            "ctr" => TabAlignment.Center,
            "dec" => TabAlignment.DecimalPoint,
            _ => TabAlignment.Left,
        })).OrderBy(t => t.Position),
    ];

    /// <summary>Los valores de un estilo de párrafo que no viene de PowerPoint.</summary>
    public static TextLevel Of(ParagraphStyle style) => new()
    {
        Font = style.FontFamily,
        Size = style.FontSize,
        Bold = style.Bold,
        Italic = style.Italic,
        Color = style.Color,
        Alignment = style.Alignment,
        Before = style.SpaceBefore,
        After = style.SpaceAfter,
        LineSpacing = style.ExactLineHeight is null ? style.LineSpacing : null,
        LineHeight = style.ExactLineHeight,
        Left = style.LeftIndent,
        Right = style.RightIndent,
        Indent = style.FirstLineIndent,
    };

    /// <summary>La primera letra: de una viñeta con varias, PowerPoint solo pone esa.</summary>
    private static string First(string text) => text.Length == 0 ? text : System.Globalization.StringInfo.GetNextTextElement(text);

    /// <summary>El nivel de una lista del modelo que corresponde a este nivel.</summary>
    public ListLevel ToListLevel(int level)
    {
        var bullet = Bullet ?? Bullet.None;
        var symbol = bullet.Format == NumberFormat.Bullet ? SymbolFonts.Bullet(First(bullet.Text), BulletFont) : null;
        return new ListLevel(bullet.Format, bullet.Format is NumberFormat.Bullet or NumberFormat.None ? symbol ?? First(bullet.Text) : bullet.Text.Replace("%", $"%{level + 1}", StringComparison.Ordinal), bullet.Start)
        {
            LeftIndent = Left ?? 0,
            FirstLineIndent = Indent ?? 0,
            Font = symbol is null && bullet.Format == NumberFormat.Bullet && BulletFont is { } font && !font.StartsWith('+') ? font : null,
            Scale = BulletScale ?? 1,
            Size = BulletSize,
            Color = BulletColor,
        };
    }

    public static string? AlignmentValue(ParagraphAlignment? alignment) => alignment switch
    {
        ParagraphAlignment.Left => "l",
        ParagraphAlignment.Center => "ctr",
        ParagraphAlignment.Right => "r",
        ParagraphAlignment.Justify => "just",
        _ => null,
    };

    public static string UnderlineValue(UnderlineKind? kind) => kind switch
    {
        UnderlineKind.DoubleLine => "dbl",
        UnderlineKind.Thick => "heavy",
        UnderlineKind.Dotted => "dotted",
        UnderlineKind.Dashed => "dash",
        UnderlineKind.Wave => "wavy",
        UnderlineKind.Words => "words",
        _ => "sng",
    };

    /// <summary>Los tipos de numeración automática y su patrón, con <c>%</c> en lugar del número.</summary>
    private static readonly (string Type, NumberFormat Format, string Text)[] AutoNumbers =
    [
        ("arabicPeriod", NumberFormat.Arabic, "%."), ("arabicParenR", NumberFormat.Arabic, "%)"), ("arabicParenBoth", NumberFormat.Arabic, "(%)"), ("arabicPlain", NumberFormat.Arabic, "%"),
        ("alphaLcPeriod", NumberFormat.LowerLetter, "%."), ("alphaLcParenR", NumberFormat.LowerLetter, "%)"), ("alphaLcParenBoth", NumberFormat.LowerLetter, "(%)"),
        ("alphaUcPeriod", NumberFormat.UpperLetter, "%."), ("alphaUcParenR", NumberFormat.UpperLetter, "%)"), ("alphaUcParenBoth", NumberFormat.UpperLetter, "(%)"),
        ("romanLcPeriod", NumberFormat.LowerRoman, "%."), ("romanLcParenR", NumberFormat.LowerRoman, "%)"), ("romanLcParenBoth", NumberFormat.LowerRoman, "(%)"),
        ("romanUcPeriod", NumberFormat.UpperRoman, "%."), ("romanUcParenR", NumberFormat.UpperRoman, "%)"), ("romanUcParenBoth", NumberFormat.UpperRoman, "(%)"),
    ];

    /// <summary>El tipo de numeración automática de PowerPoint más parecido a un nivel de lista del modelo.</summary>
    public static string AutoNumber(ListLevel level)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(level.Text, "%[1-9]", "%");
        return AutoNumbers.FirstOrDefault(n => n.Format == level.Format && n.Text == text).Type
            ?? AutoNumbers.FirstOrDefault(n => n.Format == level.Format).Type ?? "arabicPeriod";
    }

    private static Bullet? BulletOf(XElement properties)
    {
        if (properties.Element(A + "buNone") is not null)
        {
            return Bullet.None;
        }

        if (properties.Element(A + "buChar") is { } character)
        {
            return new Bullet(NumberFormat.Bullet, (string?)character.Attribute("char") ?? "•");
        }

        if (properties.Element(A + "buAutoNum") is { } number)
        {
            var known = AutoNumbers.FirstOrDefault(n => n.Type == (string?)number.Attribute("type"));
            return new Bullet(known.Type is null ? NumberFormat.Arabic : known.Format, known.Text ?? "%.", (int)(Measures.Integer((string?)number.Attribute("startAt")) ?? 1));
        }

        return properties.Element(A + "buBlip") is null ? null : new Bullet(NumberFormat.Bullet, "•");
    }

    private static UnderlineKind UnderlineOf(string value) => value switch
    {
        "dbl" or "wavyDbl" => UnderlineKind.DoubleLine,
        "heavy" => UnderlineKind.Thick,
        "dotted" or "dottedHeavy" => UnderlineKind.Dotted,
        "dash" or "dashHeavy" or "dashLong" or "dashLongHeavy" or "dotDash" or "dotDashHeavy" or "dotDotDash" or "dotDotDashHeavy" => UnderlineKind.Dashed,
        "wavy" or "wavyHeavy" => UnderlineKind.Wave,
        "words" => UnderlineKind.Words,
        _ => UnderlineKind.Line,
    };

    private static ParagraphAlignment? AlignmentOf(string? value) => value switch
    {
        "l" => ParagraphAlignment.Left,
        "ctr" => ParagraphAlignment.Center,
        "r" => ParagraphAlignment.Right,
        "just" or "justLow" or "dist" or "thaiDist" => ParagraphAlignment.Justify,
        _ => null,
    };

    private static double? Points(XElement element, string attribute) => Measures.Integer((string?)element.Attribute(attribute)) is { } emu ? new Length(emu).Points : null;

    private static bool? Flag(XElement element, string attribute) => (string?)element.Attribute(attribute) switch { null => null, "1" or "true" => true, _ => false };

    /// <summary>Un espaciado: como parte (<c>a:spcPct</c>) o en puntos (<c>a:spcPts</c>).</summary>
    private static (double? Share, double? Points)? Spacing(XElement? element)
    {
        if (element?.Element(A + "spcPts") is { } points)
        {
            return (null, (Measures.Integer((string?)points.Attribute("val")) ?? 0) / 100.0);
        }

        if ((string?)element?.Element(A + "spcPct")?.Attribute("val") is not { } share)
        {
            return null;
        }

        return share.EndsWith('%') && double.TryParse(share[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
            ? (percent / 100, null)
            : ((Measures.Integer(share) ?? 100_000) / 100_000.0, null);
    }
}

/// <summary>De dónde salen los colores y las fuentes de un texto: el tema de su patrón.</summary>
internal sealed record TextLook(Func<XElement?, string?> Color, string? Major, string? Minor, Func<XElement, string?, TextPaint?> Paint)
{
    /// <summary>Una familia tipográfica; <c>+mj-lt</c> y <c>+mn-lt</c> son las del tema.</summary>
    public string? Font(string? typeface) => typeface switch
    {
        null or "" => null,
        "+mj-lt" or "+mj-ea" or "+mj-cs" => Major,
        "+mn-lt" or "+mn-ea" or "+mn-cs" => Minor,
        _ => typeface,
    };
}
