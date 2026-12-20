using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;

namespace TeXSync.Rendering;

/// <summary>Las propiedades de SVG que se heredan, ya resueltas para un elemento.</summary>
internal sealed record SvgStyle
{
    public string Fill { get; init; } = "black";
    public double FillOpacity { get; init; } = 1;
    public bool EvenOdd { get; init; }
    public bool ClipEvenOdd { get; init; }
    public string Stroke { get; init; } = "none";
    public double StrokeOpacity { get; init; } = 1;
    public double StrokeWidth { get; init; } = 1;
    public PenLineCap Cap { get; init; } = PenLineCap.Flat;
    public PenLineJoin Join { get; init; } = PenLineJoin.Miter;
    public double Miter { get; init; } = 4;
    public string Dashes { get; init; } = "none";
    public double DashOffset { get; init; }
    public bool StrokeFirst { get; init; }
    public Color Color { get; init; } = Colors.Black;
    public bool Visible { get; init; } = true;
    public string Family { get; init; } = "serif";
    public double FontSize { get; init; } = 16;
    public FontWeight Weight { get; init; } = FontWeight.Normal;
    public FontStyle Slant { get; init; } = FontStyle.Normal;
    public double LetterSpacing { get; init; }
    public string Anchor { get; init; } = "start";
    public string Baseline { get; init; } = "auto";
    public bool Underline { get; init; }
    public bool StrikeThrough { get; init; }
    public bool KeepSpaces { get; init; }
    public string MarkerStart { get; init; } = "none";
    public string MarkerMid { get; init; } = "none";
    public string MarkerEnd { get; init; } = "none";
}

/// <summary>
/// Lo que cada elemento de un SVG dice de su aspecto: atributos, hojas <c>&lt;style&gt;</c> (etiquetas, clases,
/// identificadores, atributos, descendientes e hijos) y el atributo <c>style</c>, en ese orden de prioridad.
/// </summary>
internal sealed partial class SvgCascade
{
    private sealed record Selector(string? Tag, string? Id, string[] Classes, (string Name, string Value)[] Attributes, bool Child);

    private sealed record Rule(Selector[] Path, int Weight, List<(string Name, string Value)> Declarations);

    private readonly List<Rule> _rules = [];
    private readonly Dictionary<XElement, Dictionary<string, string>> _known = [];

    public SvgCascade(XElement root)
    {
        foreach (var sheet in root.Descendants().Where(e => e.Name.LocalName == "style"))
        {
            Read(Comments().Replace(sheet.Value, " "));
        }

        _rules.Sort((a, b) => a.Weight.CompareTo(b.Weight)); // El peso incluye el orden: a igualdad gana la última.
    }

    /// <summary>Valor que el elemento da a una propiedad, sin contar lo heredado; <c>null</c> si no la nombra.</summary>
    public string? Own(XElement element, string property)
    {
        if (!_known.TryGetValue(element, out var values))
        {
            _known[element] = values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var attribute in element.Attributes().Where(a => a.Name.Namespace == XNamespace.None))
            {
                values[attribute.Name.LocalName] = attribute.Value.Trim();
            }

            foreach (var rule in _rules.Where(r => Matches(element, r.Path, r.Path.Length - 1)))
            {
                rule.Declarations.ForEach(d => Set(values, d.Name, d.Value));
            }

            foreach (var (name, value) in Declarations(values.GetValueOrDefault("style") ?? string.Empty))
            {
                Set(values, name, value);
            }
        }

        return values.GetValueOrDefault(property);
    }

    /// <summary>Guarda una propiedad; la abreviatura <c>font</c>, repartida en las suyas.</summary>
    private static void Set(Dictionary<string, string> values, string name, string value)
    {
        if (name != "font" || Font().Match(value) is not { Success: true } font)
        {
            values[name] = value;
            return;
        }

        var words = font.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        values["font-style"] = words.FirstOrDefault(w => w is "italic" or "oblique") ?? "normal";
        values["font-weight"] = words.FirstOrDefault(w => w is "bold" or "bolder" or "lighter" || char.IsAsciiDigit(w[0])) ?? "normal";
        values["font-size"] = font.Groups[2].Value;
        values["font-family"] = font.Groups[3].Value;
    }

    /// <summary>El aspecto de un elemento a partir del de su padre.</summary>
    public SvgStyle Compute(SvgStyle parent, XElement element, Size viewport)
    {
        string? Get(string name) => Own(element, name) is { Length: > 0 } value && value != "inherit" ? value : null;
        var size = Get("font-size") switch
        {
            null => parent.FontSize,
            "smaller" => parent.FontSize / 1.2,
            "larger" => parent.FontSize * 1.2,
            "medium" => 16,
            "small" => 13,
            "large" => 18,
            var value when value.EndsWith('%') => parent.FontSize * SvgText.Number(value, 100) / 100,
            var value => SvgText.Length(value, parent.FontSize, 0) ?? parent.FontSize,
        };
        var diagonal = Math.Sqrt(((viewport.Width * viewport.Width) + (viewport.Height * viewport.Height)) / 2);
        double Measure(string name, double inherited) => Get(name) is { } value ? SvgText.Length(value, size, diagonal) ?? inherited : inherited;
        static double Part(string? value, double inherited) => value is null ? inherited : Math.Clamp(SvgText.Number(value, inherited) / (value.EndsWith('%') ? 100 : 1), 0, 1);
        var color = Get("color") is { } named && named != "currentColor" ? SvgText.Color(named) ?? parent.Color : parent.Color;
        var decoration = Get("text-decoration") ?? Get("text-decoration-line");
        var marker = Get("marker");
        return parent with
        {
            Color = color,
            Fill = Get("fill") ?? parent.Fill,
            FillOpacity = Part(Get("fill-opacity"), parent.FillOpacity),
            EvenOdd = Get("fill-rule") is { } rule ? rule == "evenodd" : parent.EvenOdd,
            ClipEvenOdd = Get("clip-rule") is { } clipRule ? clipRule == "evenodd" : parent.ClipEvenOdd,
            Stroke = Get("stroke") ?? parent.Stroke,
            StrokeOpacity = Part(Get("stroke-opacity"), parent.StrokeOpacity),
            StrokeWidth = Measure("stroke-width", parent.StrokeWidth),
            Cap = Get("stroke-linecap") switch { null => parent.Cap, "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat },
            Join = Get("stroke-linejoin") switch { null => parent.Join, "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter },
            Miter = SvgText.Number(Get("stroke-miterlimit"), parent.Miter),
            Dashes = Get("stroke-dasharray") ?? parent.Dashes,
            DashOffset = Measure("stroke-dashoffset", parent.DashOffset),
            StrokeFirst = Get("paint-order") is { } order ? order.StartsWith("stroke", StringComparison.Ordinal) : parent.StrokeFirst,
            Visible = Get("visibility") is { } visibility ? visibility == "visible" : parent.Visible,
            Family = Get("font-family") ?? parent.Family,
            FontSize = size,
            Weight = Get("font-weight") switch
            {
                null => parent.Weight,
                "bold" or "bolder" => FontWeight.Bold,
                "normal" or "lighter" => FontWeight.Normal,
                var value => (FontWeight)(int)Math.Clamp(SvgText.Number(value, 400), 1, 950),
            },
            Slant = Get("font-style") switch { null => parent.Slant, "italic" => FontStyle.Italic, "oblique" => FontStyle.Oblique, _ => FontStyle.Normal },
            LetterSpacing = Get("letter-spacing") == "normal" ? 0 : Measure("letter-spacing", parent.LetterSpacing),
            Anchor = Get("text-anchor") ?? parent.Anchor,
            Baseline = Get("dominant-baseline") ?? Get("alignment-baseline") ?? parent.Baseline,
            Underline = decoration is null ? parent.Underline : decoration.Contains("underline", StringComparison.Ordinal),
            StrikeThrough = decoration is null ? parent.StrikeThrough : decoration.Contains("line-through", StringComparison.Ordinal),
            KeepSpaces = ((string?)element.Attribute(XNamespace.Xml + "space") ?? Get("white-space")) is { } space ? space.StartsWith("pre", StringComparison.Ordinal) : parent.KeepSpaces,
            MarkerStart = Get("marker-start") ?? marker ?? parent.MarkerStart,
            MarkerMid = Get("marker-mid") ?? marker ?? parent.MarkerMid,
            MarkerEnd = Get("marker-end") ?? marker ?? parent.MarkerEnd,
        };
    }

    private void Read(string sheet)
    {
        for (var i = 0; i < sheet.Length;)
        {
            var open = sheet.IndexOf('{', i);
            if (open < 0)
            {
                return;
            }

            var selectors = sheet[i..open].Trim();
            if (selectors.StartsWith('@'))
            {
                // @import y @charset acaban en punto y coma; lo condicional y las fuentes se saltan enteros.
                var end = sheet.IndexOf(';', i);
                i = end >= 0 && end < open ? end + 1 : Closing(sheet, open);
                continue;
            }

            var close = sheet.IndexOf('}', open);
            close = close < 0 ? sheet.Length : close;
            var declarations = Declarations(sheet[(open + 1)..close]).ToList();
            foreach (var text in selectors.Split(','))
            {
                if (Parse(text) is { } path)
                {
                    var weight = path.Sum(s => (s.Id is null ? 0 : 100) + ((s.Classes.Length + s.Attributes.Length) * 10) + (s.Tag is null ? 0 : 1));
                    _rules.Add(new Rule(path, (weight * 100_000) + _rules.Count, declarations));
                }
            }

            i = close + 1;
        }
    }

    private static int Closing(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            depth += text[i] == '{' ? 1 : text[i] == '}' ? -1 : 0;
            if (depth == 0)
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    private static IEnumerable<(string Name, string Value)> Declarations(string text)
    {
        foreach (var part in text.Split(';'))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                yield return (part[..colon].Trim().ToLowerInvariant(), part[(colon + 1)..].Replace("!important", string.Empty, StringComparison.OrdinalIgnoreCase).Trim());
            }
        }
    }

    /// <summary>Un selector, o <c>null</c> si pide algo que aquí no existe (estados como <c>:hover</c>).</summary>
    private static Selector[]? Parse(string text)
    {
        var path = new List<Selector>();
        var child = false;
        foreach (var part in text.Replace(">", " > ", StringComparison.Ordinal).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ">")
            {
                child = true;
                continue;
            }

            string? tag = null, id = null;
            List<string> classes = [];
            List<(string, string)> attributes = [];
            var read = 0;
            foreach (Match match in SelectorParts().Matches(part))
            {
                read += match.Length;
                var name = match.Groups[2].Value;
                switch (match.Groups[1].Value)
                {
                    case ".":
                        classes.Add(name);
                        break;
                    case "#":
                        id = name;
                        break;
                    case "" when match.Value.StartsWith('['):
                        attributes.Add((match.Groups[3].Value, match.Groups[4].Value));
                        break;
                    default:
                        tag = match.Value == "*" ? null : match.Value;
                        break;
                }
            }

            if (read != part.Length)
            {
                return null;
            }

            path.Add(new Selector(tag, id, [.. classes], [.. attributes], child));
            child = false;
        }

        return path.Count == 0 ? null : [.. path];
    }

    private static bool Matches(XElement element, Selector[] path, int at)
    {
        if (!Fits(element, path[at]))
        {
            return false;
        }

        if (at == 0)
        {
            return true;
        }

        if (path[at].Child)
        {
            return element.Parent is { } parent && Matches(parent, path, at - 1);
        }

        // Entre antepasados basta con el más cercano que encaje, salvo que deba ser hijo directo de otro.
        foreach (var ancestor in element.Ancestors().Where(a => Fits(a, path[at - 1])))
        {
            if (Matches(ancestor, path, at - 1))
            {
                return true;
            }

            if (!path[at - 1].Child)
            {
                return false;
            }
        }

        return false;
    }

    private static bool Fits(XElement element, Selector selector)
    {
        if ((selector.Tag is { } tag && element.Name.LocalName != tag) || (selector.Id is { } id && (string?)element.Attribute("id") != id)
            || selector.Attributes.Any(a => (string?)element.Attribute(a.Name) != a.Value))
        {
            return false;
        }

        if (selector.Classes.Length == 0)
        {
            return true;
        }

        var classes = ((string?)element.Attribute("class") ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return selector.Classes.All(classes.Contains);
    }

    [GeneratedRegex(@"/\*.*?\*/|<!--|-->", RegexOptions.Singleline)]
    private static partial Regex Comments();

    /// <summary>Estilo y grosor, tamaño (con interlineado o sin él) y familias.</summary>
    [GeneratedRegex(@"^((?:[\w-]+\s+)*?)([\d.]+(?:[a-z]+|%))(?:\s*/\s*[\w.%]+)?\s+(.+)$")]
    private static partial Regex Font();

    [GeneratedRegex("""([.#]?)([\w-]+)|\*|\[([\w-]+)=["']?([^"'\]]*)["']?\]""")]
    private static partial Regex SelectorParts();
}

/// <summary>Los valores de SVG y CSS: números, medidas, colores y transformaciones.</summary>
internal ref struct SvgText(string text)
{
    private readonly string _text = text;

    public int Position { get; private set; }

    /// <summary>Salta espacios y comas; devuelve si queda algo.</summary>
    public bool Skip()
    {
        while (Position < _text.Length && (char.IsWhiteSpace(_text[Position]) || _text[Position] == ','))
        {
            Position++;
        }

        return Position < _text.Length;
    }

    public readonly char Current => Position < _text.Length ? _text[Position] : '\0';

    public char Take() => _text[Position++];

    /// <summary>El número siguiente, aunque vaya pegado al anterior (<c>1-2.5.5</c>); <c>null</c> si no hay.</summary>
    public double? Next()
    {
        Skip();
        var start = Position;
        var i = Position;
        i += i < _text.Length && _text[i] is '+' or '-' ? 1 : 0;
        var digits = i;
        while (i < _text.Length && char.IsAsciiDigit(_text[i]))
        {
            i++;
        }

        var found = i > digits;
        if (i < _text.Length && _text[i] == '.')
        {
            var fraction = ++i;
            while (i < _text.Length && char.IsAsciiDigit(_text[i]))
            {
                i++;
            }

            found |= i > fraction;
        }

        if (!found)
        {
            return null;
        }

        if (i < _text.Length && _text[i] is 'e' or 'E')
        {
            var exponent = i + 1 + (i + 1 < _text.Length && _text[i + 1] is '+' or '-' ? 1 : 0);
            if (exponent < _text.Length && char.IsAsciiDigit(_text[exponent]))
            {
                i = exponent;
                while (i < _text.Length && char.IsAsciiDigit(_text[i]))
                {
                    i++;
                }
            }
        }

        Position = i;
        return double.TryParse(_text.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 0;
    }

    /// <summary>Un indicador de arco: un solo dígito, que puede ir pegado a lo siguiente.</summary>
    public bool? Flag()
    {
        Skip();
        if (Current is not ('0' or '1'))
        {
            return null;
        }

        return Take() == '1';
    }

    public static List<double> Numbers(string? text)
    {
        var result = new List<double>();
        var reader = new SvgText(text ?? string.Empty);
        while (reader.Next() is { } value)
        {
            result.Add(value);
        }

        return result;
    }

    public static double Number(string? text, double missing) => text is not null && new SvgText(text).Next() is { } value ? value : missing;

    /// <summary>Una medida en unidades del dibujo (un píxel a 96 por pulgada).</summary>
    /// <param name="whole">A qué corresponde el 100 %.</param>
    public static double? Length(string? text, double fontSize, double whole)
    {
        if (text is null)
        {
            return null;
        }

        var reader = new SvgText(text);
        if (reader.Next() is not { } value)
        {
            return null;
        }

        return text[reader.Position..].Trim().ToLowerInvariant() switch
        {
            "%" => value * whole / 100,
            "pt" => value * 96 / 72,
            "pc" => value * 16,
            "in" => value * 96,
            "cm" => value * 96 / 2.54,
            "mm" => value * 96 / 25.4,
            "q" => value * 96 / 101.6,
            "em" => value * fontSize,
            "ex" or "ch" => value * fontSize / 2,
            "rem" => value * 16,
            _ => value,
        };
    }

    public static Color? Color(string text)
    {
        text = text.Trim().ToLowerInvariant();
        if (text.StartsWith('#'))
        {
            // En CSS la transparencia va al final.
            var hex = text.Length is 4 or 5 ? string.Concat(text.Skip(1).Select(c => $"{c}{c}")) : text[1..];
            return hex.Length is 6 or 8 && uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
                ? Avalonia.Media.Color.FromUInt32(hex.Length == 6 ? value | 0xFF000000 : (value >> 8) | (value << 24)) : null;
        }

        var open = text.IndexOf('(', StringComparison.Ordinal);
        if (open < 0)
        {
            return Avalonia.Media.Color.TryParse(text.Replace("grey", "gray", StringComparison.Ordinal), out var named) ? named : null;
        }

        var parts = text[(open + 1)..].TrimEnd(')').Split([' ', ',', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return null;
        }

        static double Part(string part, double whole) => Number(part, 0) * (part.EndsWith('%') ? whole / 100 : 1);
        var alpha = parts.Length > 3 ? Math.Clamp(Part(parts[3], 1), 0, 1) : 1;
        if (text.StartsWith("hsl", StringComparison.Ordinal))
        {
            return new HslColor(alpha, ((Number(parts[0], 0) % 360) + 360) % 360, Math.Clamp(Number(parts[1], 0) / 100, 0, 1), Math.Clamp(Number(parts[2], 0) / 100, 0, 1)).ToRgb();
        }

        static byte Byte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
        return text.StartsWith("rgb", StringComparison.Ordinal)
            ? Avalonia.Media.Color.FromArgb(Byte(alpha * 255), Byte(Part(parts[0], 255)), Byte(Part(parts[1], 255)), Byte(Part(parts[2], 255))) : null;
    }

    /// <summary>Una lista de transformaciones; la última se aplica primero.</summary>
    public static Matrix Transform(string? text)
    {
        var result = Matrix.Identity;
        foreach (var part in (text ?? string.Empty).Split(')', StringSplitOptions.RemoveEmptyEntries))
        {
            var open = part.IndexOf('(', StringComparison.Ordinal);
            if (open < 0)
            {
                continue;
            }

            var values = part[(open + 1)..].Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).SelectMany(v => Numbers(v.Replace("deg", string.Empty, StringComparison.Ordinal).Replace("px", string.Empty, StringComparison.Ordinal))).ToList();
            double At(int index, double missing = 0) => index < values.Count ? values[index] : missing;
            static double Radians(double degrees) => degrees * Math.PI / 180;
            var step = part[..open].Trim(' ', ',', '\t', '\r', '\n') switch
            {
                "matrix" when values.Count == 6 => new Matrix(values[0], values[1], values[2], values[3], values[4], values[5]),
                "translate" => Matrix.CreateTranslation(At(0), At(1)),
                "translateX" => Matrix.CreateTranslation(At(0), 0),
                "translateY" => Matrix.CreateTranslation(0, At(0)),
                "scale" => Matrix.CreateScale(At(0, 1), At(1, At(0, 1))),
                "rotate" => Matrix.CreateTranslation(-At(1), -At(2)) * Matrix.CreateRotation(Radians(At(0))) * Matrix.CreateTranslation(At(1), At(2)),
                "skewX" => new Matrix(1, 0, Math.Tan(Radians(At(0))), 1, 0, 0),
                "skewY" => new Matrix(1, Math.Tan(Radians(At(0))), 0, 1, 0, 0),
                _ => Matrix.Identity,
            };
            result = step * result;
        }

        return result;
    }
}
