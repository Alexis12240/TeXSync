using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Resuelve los estilos de <c>styles.xml</c> con las clases tipadas del SDK de OpenXML, solo para esa parte
/// (es pequeña). Aplana la herencia (<c>basedOn</c>) sobre los valores por defecto del documento.
/// </summary>
internal static partial class StyleReader
{
    private const int MaxInheritance = 32;

    /// <summary>Con qué se ve cada fuente que falta: la que dice la tabla de fuentes del documento o, si no lo dice, Calibri, sea de la familia que sea, como Word.</summary>
    public static ImmutableDictionary<string, string> FontSubstitutes(ZipArchive zip, PackageIndex index)
    {
        if (index.PartOfType("/fontTable") is not { } part || PackageIndex.Entry(zip, part) is not { } entry)
        {
            return ImmutableDictionary<string, string>.Empty;
        }

        try
        {
            var fonts = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var font in new W.Fonts(WithoutDeclaration(PackageIndex.ReadText(zip, entry))).Elements<W.Font>())
            {
                var other = font.AltName?.Val?.Value?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()
                    ?? "Calibri";
                if (font.Name?.Value is { Length: > 0 } name && !other.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    fonts[name] = other;
                }
            }

            return fonts.ToImmutable();
        }
        catch (Exception exception) when (exception is System.Xml.XmlException or InvalidOperationException or FormatException or ArgumentException)
        {
            return ImmutableDictionary<string, string>.Empty;
        }
    }

    public static StyleSheet Read(ZipArchive zip, PackageIndex index)
    {
        // Sin parte de estilos, Word pone los de un documento nuevo, como cuando faltan sus valores por defecto.
        var entry = index.PartOfType("/styles") is { } part ? PackageIndex.Entry(zip, part) : null;
        W.Styles styles;
        try
        {
            styles = entry is null ? new W.Styles() : new W.Styles(WithoutDeclaration(PackageIndex.ReadText(zip, entry)));
            _ = styles.ChildElements.Count; // El SDK interpreta al primer acceso: así los errores salen aquí.
        }
        catch (Exception exception) when (exception is System.Xml.XmlException or InvalidOperationException or ArgumentException)
        {
            return StyleSheet.Empty;
        }

        var byId = new Dictionary<string, W.Style>(StringComparer.Ordinal);
        foreach (var style in styles.Elements<W.Style>())
        {
            // Word busca por su nombre los que no dicen su identificador.
            if ((style.StyleId?.Value ?? style.StyleName?.Val?.Value) is { } id)
            {
                byId.TryAdd(id, style);
            }
        }

        var theme = index.ThemeFonts;
        var defaults = Apply(Props.Empty,
            styles.DocDefaults?.ParagraphPropertiesDefault?.ParagraphPropertiesBaseStyle,
            styles.DocDefaults?.RunPropertiesDefault?.RunPropertiesBaseStyle,
            theme);
        if (styles.DocDefaults is null)
        {
            // Sin valores por defecto, Word pone los de un documento nuevo: el mismo que deja este hueco se ve igual que allí.
            defaults = defaults with { Font = "Aptos", Size = 12, After = 8, Line = 278, Kern = 2 };
        }

        var paragraphs = ImmutableDictionary.CreateBuilder<string, ParagraphStyle>(StringComparer.Ordinal);
        var tables = ImmutableDictionary.CreateBuilder<string, BorderSet>(StringComparer.Ordinal);
        var looks = ImmutableDictionary.CreateBuilder<string, TableStyle>(StringComparer.Ordinal);
        var characters = ImmutableDictionary.CreateBuilder<string, CharacterLook>(StringComparer.Ordinal);
        ParagraphStyle? defaultParagraph = null;
        foreach (var (id, style) in byId)
        {
            var type = style.Type?.InnerText;
            if (type is null or "paragraph")
            {
                var props = defaults;
                foreach (var ancestor in Chain(style, byId))
                {
                    props = Apply(props, ancestor.StyleParagraphProperties, ancestor.StyleRunProperties, theme);
                }

                var resolved = props.ToStyle(id, style.StyleName?.Val?.Value) with
                {
                    Quick = style.PrimaryStyle is not null && style.SemiHidden is null,
                    Priority = style.UIPriority?.Val?.Value ?? 99,
                    BasedOn = style.BasedOn?.Val?.Value,
                    Own = Own(style),
                    Text = Look(Chain(style, byId), theme) is { } look && (look.Underline is not null || look.Strike == true || look.SmallCaps == true || look.AllCaps == true || look.Hidden == true || (look.LetterSpacing ?? look.LetterScale ?? look.Raise) is not null) ? look : null,
                };
                paragraphs[id] = resolved;
                if (style.Default?.Value == true && type is "paragraph")
                {
                    defaultParagraph = resolved;
                }
            }
            else if (type == "character")
            {
                characters[id] = Look(Chain(style, byId), theme);
            }
            else if (type == "table")
            {
                var borders = default(BorderSet);
                foreach (var ancestor in Chain(style, byId))
                {
                    var own = Measures.Borders(ancestor.StyleTableProperties?.TableBorders);
                    borders = own.Or(borders);
                }

                if (!borders.IsEmpty)
                {
                    tables[id] = borders;
                }

                looks[id] = ReadTable(Chain(style, byId), theme);
                if (style.Default?.Value == true)
                {
                    looks[string.Empty] = looks[id];
                }
            }
        }

        looks.TryAdd(string.Empty, ReadTable([], theme));
        return new StyleSheet(paragraphs.ToImmutable(), tables.ToImmutable(), defaultParagraph ?? defaults.ToStyle(null, null)) { Tables = looks.ToImmutable(), Characters = characters.ToImmutable(), JustifiesLow = JustificationOf(byId.Values, styles) == LowJustified && defaultParagraph?.RightIndent is not (null or 0) };
    }

    /// <summary>
    /// Añade las listas del documento a los estilos. Un estilo con lista pero sin nivel (los títulos numerados)
    /// toma el nivel de la lista enlazado a él, o el primero.
    /// </summary>
    public static StyleSheet WithLists(StyleSheet styles, ImmutableDictionary<int, ListDefinition> lists)
    {
        ParagraphStyle Link(ParagraphStyle style)
        {
            if (style.List is not { Level: < 0 } item)
            {
                return style;
            }

            var levels = lists.GetValueOrDefault(item.List)?.Levels ?? [];
            var level = style.Id is null ? -1 : levels.IndexOf(levels.FirstOrDefault(l => l.StyleId == style.Id)!);
            return style with { List = item with { Level = Math.Max(level, 0) } };
        }

        return styles with
        {
            Paragraphs = styles.Paragraphs.ToImmutableDictionary(p => p.Key, p => Link(p.Value), styles.Paragraphs.KeyComparer),
            DefaultParagraph = Link(styles.DefaultParagraph),
            Lists = lists,
        };
    }

    /// <summary>Las propiedades editables a las que el <c>w:style</c> da valor propio, en vez de heredarlo.</summary>
    private static StyleProperties Own(W.Style style)
    {
        var run = style.StyleRunProperties;
        var paragraph = style.StyleParagraphProperties;
        var spacing = paragraph?.GetFirstChild<W.SpacingBetweenLines>();
        var ind = paragraph?.GetFirstChild<W.Indentation>();
        static StyleProperties If(bool condition, StyleProperties property) => condition ? property : StyleProperties.None;
        return If(run?.GetFirstChild<W.RunFonts>() is not null, StyleProperties.Font)
            | If(run?.GetFirstChild<W.FontSize>() is not null, StyleProperties.Size)
            | If(run?.GetFirstChild<W.Bold>() is not null, StyleProperties.Bold)
            | If(run?.GetFirstChild<W.Italic>() is not null, StyleProperties.Italic)
            | If(run?.GetFirstChild<W.Color>() is not null, StyleProperties.Color)
            | If(paragraph?.GetFirstChild<W.Justification>() is not null, StyleProperties.Alignment)
            | If(spacing?.Before is not null || spacing?.BeforeLines is not null, StyleProperties.SpaceBefore)
            | If(spacing?.After is not null || spacing?.AfterLines is not null, StyleProperties.SpaceAfter)
            | If(spacing?.Line is not null, StyleProperties.LineSpacing)
            | If(ind?.Left is not null || ind?.Start is not null, StyleProperties.LeftIndent)
            | If(ind?.Right is not null || ind?.End is not null, StyleProperties.RightIndent)
            | If(ind?.FirstLine is not null || ind?.Hanging is not null, StyleProperties.FirstLineIndent);
    }

    /// <summary>El estilo y sus antepasados, del más general al más concreto.</summary>
    private static List<W.Style> Chain(W.Style style, Dictionary<string, W.Style> byId)
    {
        var chain = new List<W.Style> { style };
        var current = style;
        while (chain.Count < MaxInheritance && current.BasedOn?.Val?.Value is { } parent && byId.TryGetValue(parent, out var next) && !chain.Contains(next))
        {
            chain.Add(next);
            current = next;
        }

        chain.Reverse();
        return chain;
    }

    private static Props Apply(Props props, OpenXmlCompositeElement? paragraph, OpenXmlCompositeElement? run, (string? Major, string? Minor) theme)
    {
        if (paragraph is not null)
        {
            if (paragraph.GetFirstChild<W.SpacingBetweenLines>() is { } spacing)
            {
                props = props with
                {
                    Before = Spacing(spacing.Before?.InnerText, null, null, null, spacing.BeforeAutoSpacing?.InnerText).Before ?? props.Before,
                    After = Spacing(null, spacing.After?.InnerText, null, null, null, spacing.AfterAutoSpacing?.InnerText).After ?? props.After,
                    Line = Measures.Integer(spacing.Line?.InnerText) ?? props.Line,
                    LineRule = spacing.LineRule?.InnerText ?? (spacing.Line is null ? props.LineRule : "auto"),
                };
            }

            if (paragraph.GetFirstChild<W.Indentation>() is { } ind)
            {
                var indent = Indent(ind.Left?.Value ?? ind.Start?.Value, ind.Right?.Value ?? ind.End?.Value, ind.FirstLine?.Value, ind.Hanging?.Value);
                props = props with
                {
                    Left = indent.Left ?? props.Left,
                    Right = indent.Right ?? props.Right,
                    First = indent.FirstLine ?? props.First,
                };
            }

            if (paragraph.GetFirstChild<W.Tabs>() is { } tabs)
            {
                ImmutableArray<TabStop> own = [.. tabs.Elements<W.TabStop>().Select(t => Tab(t.Val?.InnerText, t.Position?.InnerText, t.Leader?.InnerText)).OfType<TabStop>()];
                props = props with { Tabs = ParagraphFormat.MergeTabs(props.Tabs.IsDefault ? [] : props.Tabs, own) };
            }

            if (paragraph.GetFirstChild<W.NumberingProperties>() is { } numPr)
            {
                var id = numPr.NumberingId?.Val?.Value;
                var ilvl = numPr.NumberingLevelReference?.Val?.Value;
                props = props with { List = id is { } n ? new ListItem(n, ilvl ?? -1) : props.List is { } inherited && ilvl is { } l ? inherited with { Level = l } : props.List };
            }

            props = props with
            {
                Contextual = Toggle(paragraph.GetFirstChild<W.ContextualSpacing>()) ?? props.Contextual,
                KeepNext = Toggle(paragraph.GetFirstChild<W.KeepNext>()) ?? props.KeepNext,
                KeepLines = Toggle(paragraph.GetFirstChild<W.KeepLines>()) ?? props.KeepLines,
                Widow = Toggle(paragraph.GetFirstChild<W.WidowControl>()) ?? props.Widow,
                BreakBefore = Toggle(paragraph.GetFirstChild<W.PageBreakBefore>()) ?? props.BreakBefore,
                NoNumbers = Toggle(paragraph.GetFirstChild<W.SuppressLineNumbers>()) ?? props.NoNumbers,
                NoHyphens = Toggle(paragraph.GetFirstChild<W.SuppressAutoHyphens>()) ?? props.NoHyphens,
                RightToLeft = Toggle(paragraph.GetFirstChild<W.BiDi>()) ?? props.RightToLeft,
            };

            if (paragraph.GetFirstChild<W.ParagraphBorders>() is { } pBdr)
            {
                props = props with { Borders = Measures.Borders(pBdr).Or(props.Borders) };
            }

            if (Measures.Shading(paragraph.GetFirstChild<W.Shading>()?.Fill?.InnerText) is { } shading)
            {
                props = props with { Shading = shading };
            }

            if (paragraph.GetFirstChild<W.Justification>()?.Val?.InnerText is { } jc)
            {
                props = props with { Alignment = Alignment(jc) ?? props.Alignment };
            }

            if (Measures.Integer(paragraph.GetFirstChild<W.OutlineLevel>()?.Val?.InnerText) is { } level)
            {
                props = props with { Outline = level is >= 0 and < 9 ? (int)level + 1 : null, Unlisted = level is >= 0 and < 9 ? null : props.Outline ?? props.Unlisted };
            }
        }

        if (run is not null)
        {
            if (run.GetFirstChild<W.Languages>()?.Val?.Value is { Length: > 0 } language)
            {
                props = props with { Language = language };
            }

            if (Measures.Integer(run.GetFirstChild<W.FontSize>()?.Val?.InnerText) is { } halfPoints)
            {
                props = props with { Size = halfPoints / 2.0 };
            }

            props = props with { Kern = Measures.Integer(run.GetFirstChild<W.Kern>()?.Val?.InnerText) ?? props.Kern };

            // Una fuente del tema (asciiTheme) manda sobre la explícita: es la mayor (títulos) o la menor (cuerpo).
            if (run.GetFirstChild<W.RunFonts>() is { } fonts
                && ((fonts.AsciiTheme?.InnerText ?? fonts.HighAnsiTheme?.InnerText) is { } themed
                    ? themed.StartsWith("major", StringComparison.Ordinal) ? theme.Major : theme.Minor
                    : fonts.Ascii?.Value ?? fonts.HighAnsi?.Value) is { } family)
            {
                props = props with { Font = family };
            }

            props = props with
            {
                Bold = Toggle(run.GetFirstChild<W.Bold>()) ?? props.Bold,
                Italic = Toggle(run.GetFirstChild<W.Italic>()) ?? props.Italic,
            };

            if (run.GetFirstChild<W.Color>()?.Val?.InnerText is { } color)
            {
                props = props with { Color = color.Equals("auto", StringComparison.OrdinalIgnoreCase) ? null : color };
            }
        }

        return props;
    }

    /// <summary>Letra que definen un estilo y aquellos de los que hereda, del más general al propio.</summary>
    private static CharacterLook Look(List<W.Style> chain, (string? Major, string? Minor) theme)
    {
        var look = new CharacterLook();
        foreach (var style in chain)
        {
            if (style.StyleRunProperties is not { } run)
            {
                continue;
            }

            var own = Apply(Props.Empty, null, run, theme);
            var underline = run.GetFirstChild<W.Underline>()?.Val?.InnerText;
            look = look with
            {
                Font = own.Font ?? look.Font,
                Size = own.Size ?? look.Size,
                Color = own.Color ?? look.Color,
                Bold = Toggle(run.GetFirstChild<W.Bold>()) ?? look.Bold,
                Italic = Toggle(run.GetFirstChild<W.Italic>()) ?? look.Italic,
                Underline = underline is null ? look.Underline : underline == "none" ? null : Measures.UnderlineKind(underline),
                NoUnderline = underline is null ? look.NoUnderline : underline == "none",
                Strike = Toggle(run.GetFirstChild<W.Strike>()) ?? look.Strike,
                SmallCaps = Toggle(run.GetFirstChild<W.SmallCaps>()) ?? look.SmallCaps,
                AllCaps = Toggle(run.GetFirstChild<W.Caps>()) ?? look.AllCaps,
                Hidden = Toggle(run.GetFirstChild<W.Vanish>()) ?? look.Hidden,
                Script = run.GetFirstChild<W.VerticalTextAlignment>()?.Val?.InnerText switch
                {
                    "superscript" => ScriptPosition.Superscript,
                    "subscript" => ScriptPosition.Subscript,
                    "baseline" => ScriptPosition.Normal,
                    _ => look.Script,
                },
                LetterSpacing = Measures.Twips(run.GetFirstChild<W.Spacing>()?.Val?.InnerText)?.Points ?? look.LetterSpacing,
                LetterScale = Measures.LetterScale(run.GetFirstChild<W.CharacterScale>()?.Val?.InnerText) ?? look.LetterScale,
                Raise = Measures.HalfPoints(run.GetFirstChild<W.Position>()?.Val?.InnerText) ?? look.Raise,
                KernFrom = Measures.HalfPoints(run.GetFirstChild<W.Kern>()?.Val?.InnerText) ?? look.KernFrom,
            };
        }

        return look;
    }

    /// <summary>Fuentes latinas mayor y menor del tema del documento (<c>a:majorFont</c>, <c>a:minorFont</c>).</summary>
    public static (string? Major, string? Minor) ThemeFonts(ZipArchive zip, PackageIndex index)
    {
        if (index.PartOfType("/theme") is not { } part || PackageIndex.Entry(zip, part) is not { } entry)
        {
            return (null, null);
        }

        string? major = null, minor = null, current = null;
        try
        {
            using var reader = System.Xml.XmlReader.Create(entry.Open(), new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
            while (reader.Read())
            {
                if (reader.NodeType != System.Xml.XmlNodeType.Element)
                {
                    continue;
                }

                if (reader.LocalName is "majorFont" or "minorFont")
                {
                    current = reader.LocalName;
                }
                else if (reader.LocalName == "latin" && current is not null && reader.GetAttribute("typeface") is { Length: > 0 } typeface)
                {
                    (major, minor) = current == "majorFont" ? (major ?? typeface, minor) : (major, minor ?? typeface);
                    current = null;
                }
            }
        }
        catch (System.Xml.XmlException)
        {
        }

        return (major, minor);
    }

    /// <summary>
    /// Sangrías de <c>w:ind</c> en puntos. La francesa (<c>hanging</c>) manda sobre la de primera línea y se
    /// devuelve como primera línea negativa.
    /// </summary>
    public static (double? Left, double? Right, double? FirstLine) Indent(string? left, string? right, string? firstLine, string? hanging)
    {
        var hang = Measures.Twips(hanging)?.Points;
        return (Measures.Twips(left)?.Points, Measures.Twips(right)?.Points, hang is { } h ? -h : Measures.Twips(firstLine)?.Points);
    }

    /// <summary>
    /// Espaciado directo de <c>w:spacing</c> en puntos. El interlineado <c>auto</c> es proporcional (240 =
    /// sencillo) y el <c>exact</c> o <c>atLeast</c> es una altura fija.
    /// </summary>
    public static (double? Before, double? After, double? LineSpacing, double? Exact, double? Minimum) Spacing(string? before, string? after, string? line, string? lineRule, string? beforeAuto = null, string? afterAuto = null)
    {
        double? multiple = null, exact = null, minimum = null;
        if (Measures.Integer(line) is { } value)
        {
            switch (lineRule)
            {
                case "exact":
                    exact = value / 20.0;
                    break;
                case "atLeast":
                    minimum = value / 20.0;
                    break;
                default:
                    multiple = value / 240.0;
                    break;
            }
        }

        // El espaciado automático de las páginas web manda sobre el escrito: 14 pt, como el de un párrafo en un navegador.
        static double? Space(string? value, string? auto) => auto is "1" or "true" or "on" ? ParagraphFormat.WebSpace : Measures.Twips(value)?.Points;
        return (Space(before, beforeAuto), Space(after, afterAuto), multiple, exact, minimum);
    }

    /// <summary>
    /// Tabulación de <c>w:tab</c> (en <c>w:tabs</c>); <c>null</c> si no se entiende o es una barra, que no
    /// detiene el texto.
    /// </summary>
    public static TabStop? Tab(string? alignment, string? position, string? leader)
    {
        if (Measures.Twips(position)?.Points is not { } at)
        {
            return null;
        }

        TabAlignment? align = alignment switch
        {
            "left" or "start" or "num" => TabAlignment.Left,
            "center" => TabAlignment.Center,
            "right" or "end" => TabAlignment.Right,
            "decimal" => TabAlignment.DecimalPoint,
            "clear" => TabAlignment.Clear,
            _ => null,
        };
        var fill = leader switch
        {
            "dot" => TabLeader.Dot,
            "hyphen" => TabLeader.Hyphen,
            "underscore" or "heavy" => TabLeader.Underscore,
            "middleDot" => TabLeader.MiddleDot,
            _ => TabLeader.None,
        };
        return align is { } a ? new TabStop(at, a, fill) : null;
    }

    private static bool? Toggle(W.OnOffType? element) =>
        element is null ? null : element.Val?.InnerText is null or "1" or "true" or "on";

    /// <summary>El valor de <c>w:jc</c> de la justificación baja: en árabe alarga poco las letras; en lo demás, justifica sin encoger los espacios si hay sangría derecha.</summary>
    public const string LowJustified = "lowKashida";

    /// <summary>El valor de <c>w:jc</c> del texto justificado de un documento con estos estilos.</summary>
    public static string Justified(StyleSheet? styles) => styles?.JustifiesLow == true ? LowJustified : "both";

    /// <summary>Lo que dice <c>w:jc</c> del párrafo normal.</summary>
    private static string? JustificationOf(IEnumerable<W.Style> all, W.Styles styles) =>
        all.FirstOrDefault(s => s.Default?.Value == true && s.Type?.InnerText is null or "paragraph")?.StyleParagraphProperties?.Justification?.Val?.InnerText
        ?? styles.DocDefaults?.ParagraphPropertiesDefault?.ParagraphPropertiesBaseStyle?.Justification?.Val?.InnerText;

    public static ParagraphAlignment? Alignment(string value) => value switch
    {
        "left" or "start" => ParagraphAlignment.Left,
        "center" => ParagraphAlignment.Center,
        "right" or "end" => ParagraphAlignment.Right,
        "both" or "distribute" or "thaiDistribute" or "lowKashida" or "mediumKashida" or "highKashida" => ParagraphAlignment.Justify,
        _ => null,
    };

    public static string WithoutDeclaration(string xml)
    {
        var text = xml.TrimStart('﻿', ' ', '\r', '\n', '\t');
        return text.StartsWith("<?xml", StringComparison.Ordinal) ? text[(text.IndexOf("?>", StringComparison.Ordinal) + 2)..] : text;
    }

    [GeneratedRegex(@"^heading\s*(\d)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingName();

    /// <summary>Propiedades acumuladas mientras se recorre la herencia.</summary>
    private sealed record Props(
        string? Font,
        double? Size,
        bool Bold,
        bool Italic,
        string? Color,
        int? Outline,
        ParagraphAlignment Alignment,
        double Before,
        double After,
        long? Line,
        string? LineRule,
        double Left = 0,
        double Right = 0,
        double First = 0,
        ImmutableArray<TabStop> Tabs = default,
        ListItem? List = null,
        bool Contextual = false,
        bool KeepNext = false,
        bool KeepLines = false,
        bool Widow = true,
        bool BreakBefore = false,
        bool NoNumbers = false,
        bool NoHyphens = false,
        string? Language = null,
        bool RightToLeft = false,
        int? Unlisted = null,
        BorderSet Borders = default,
        string? Shading = null,
        long? Kern = null)
    {
        public static Props Empty { get; } = new(null, null, false, false, null, null, ParagraphAlignment.Left, 0, 0, null, null);

        public ParagraphStyle ToStyle(string? id, string? name)
        {
            var heading = Outline;
            if (heading is null && Unlisted is null && name is not null && HeadingName().Match(name) is { Success: true } match)
            {
                heading = match.Groups[1].Value[0] - '0';
            }

            var exact = Line is { } line && LineRule is "exact" ? line / 20.0 : (double?)null;
            var minimum = Line is { } least && LineRule is "atLeast" ? least / 20.0 : (double?)null;
            var multiple = Line is { } l && exact is null && minimum is null ? l / 240.0 : 1;
            return new ParagraphStyle(id, name, Font, Size ?? 10, Bold, Italic, Color, heading, Alignment, Before, After, multiple, exact)
            {
                UnlistedLevel = Unlisted,
                LeftIndent = Left,
                RightIndent = Right,
                FirstLineIndent = First,
                Tabs = Tabs.IsDefault ? [] : Tabs,
                List = List,
                MinimumLineHeight = minimum,
                ContextualSpacing = Contextual,
                KeepWithNext = KeepNext,
                KeepLinesTogether = KeepLines,
                WidowControl = Widow,
                PageBreakBefore = BreakBefore,
                SuppressLineNumbers = NoNumbers,
                SuppressHyphenation = NoHyphens,
                RightToLeft = RightToLeft,
                Language = Language,
                Borders = Borders,
                Shading = Shading is ParagraphFormat.NoShading ? null : Shading,
                KernFrom = Kern is > 0 and var kern ? kern / 2.0 : null,
            };
        }
    }
}
