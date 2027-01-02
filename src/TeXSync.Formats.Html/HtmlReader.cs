using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using TeXSync.Model;

namespace TeXSync.Formats.Html;

/// <summary>
/// Lector de HTML en una sola pasada, sin árbol: cada etiqueta abre o cierra un párrafo, una lista, una tabla o un
/// cambio de formato del texto. Entiende el HTML de los navegadores y el de Word (párrafos <c>MsoNormal</c>, listas
/// <c>mso-list</c> con su viñeta en <c>&lt;![if !supportLists]&gt;</c>). Lo que no entiende se queda en su texto.
/// </summary>
/// <param name="comments">Los comentarios de Word, por su número.</param>
/// <param name="files">De dónde salen las imágenes que no van dentro; sin él, solo de archivos locales, como las del portapapeles.</param>
/// <param name="equation">Convierte el OMML de una ecuación; sin él, o si no puede, queda lo que ven los demás programas.</param>
internal sealed partial class HtmlReader(string html, IReadOnlyDictionary<string, Comment>? comments = null, Func<string, Equation?>? equation = null, Func<string, (byte[] Bytes, string ContentType)?>? files = null)
{
    /// <summary>Elementos cuyo contenido no es texto del documento.</summary>
    private static readonly HashSet<string> Hidden = ["head", "script", "style", "title", "xml", "template", "noscript", "textarea", "caption", "select"];

    /// <summary>Elementos sin contenido ni cierre.</summary>
    private static readonly HashSet<string> Void = ["meta", "link", "input", "wbr", "col", "area", "base", "source", "param", "embed", "track"];

    /// <summary>Elementos de bloque que son un párrafo propio.</summary>
    private static readonly HashSet<string> ParagraphTags = ["p", "h1", "h2", "h3", "h4", "h5", "h6", "li", "pre", "dt", "dd", "blockquote"];

    /// <summary>Elementos de bloque que solo separan párrafos.</summary>
    private static readonly HashSet<string> Sections = ["div", "center", "address", "section", "article", "header", "footer", "main", "nav", "aside", "figure", "figcaption", "form", "fieldset", "dl", "body", "html"];

    /// <summary>Tamaños de <c>&lt;font size&gt;</c> 1 a 7, en puntos.</summary>
    private static readonly double[] FontSizes = [7.5, 10, 12, 13.5, 18, 24, 36];

    private readonly List<Block> _body = [];
    private readonly Stack<TableBuilder> _tables = new();
    private readonly List<(string Tag, RunFormat Format)> _frames = [];
    private readonly List<(bool Numbered, int Id)> _lists = [];
    private readonly Dictionary<string, int> _wordLists = [];
    private ImmutableDictionary<int, ListDefinition> _definitions = ImmutableDictionary<int, ListDefinition>.Empty;
    private ResourceSet _resources = ResourceSet.Empty;
    private Paragraph? _paragraph;
    private ImmutableArray<Inline>.Builder _inlines = ImmutableArray.CreateBuilder<Inline>();
    private bool _space = true;
    private int _pre;
    private bool _inMarker;
    private readonly StringBuilder _marker = new();
    private (int Level, string Key)? _wordList;

    /// <summary>El párrafo en curso lo abrió una etiqueta (&lt;p&gt;, &lt;li&gt;...): se conserva aunque quede vacío.</summary>
    private bool _explicit;

    /// <summary>El vínculo abierto.</summary>
    private Wrapper? _link;

    public Clipping Read()
    {
        var i = 0;
        while (i < html.Length)
        {
            var next = html.IndexOf('<', i);
            if (next < 0)
            {
                Text(html[i..]);
                break;
            }

            if (next > i)
            {
                Text(html[i..next]);
            }

            i = Tag(next);
        }

        Flush();
        while (_tables.Count > 0)
        {
            EndTable();
        }

        var styles = StyleSheet.Empty with { Paragraphs = StyleSheet.Headings, Lists = _definitions };
        return new Clipping([.. _body]) { Styles = styles, Resources = _resources };
    }

    /// <summary>Lee la etiqueta, comentario o directiva que empieza en <paramref name="at"/>; devuelve dónde sigue.</summary>
    private int Tag(int at)
    {
        if (html.AsSpan(at).StartsWith(OfficeMathHtml.Start, StringComparison.OrdinalIgnoreCase))
        {
            return Equation(at);
        }

        if (html.AsSpan(at).StartsWith("<!--"))
        {
            var end = html.IndexOf("-->", at + 4, StringComparison.Ordinal);
            return end < 0 ? html.Length : end + 3;
        }

        if (html.AsSpan(at).StartsWith("<!["))
        {
            // Directivas de Word: <![if !supportLists]> rodea la viñeta o el número escrito de una lista.
            var end = html.IndexOf("]>", at, StringComparison.Ordinal);
            if (end < 0)
            {
                return html.Length;
            }

            var directive = html[(at + 3)..end].Trim();
            if (directive.StartsWith("if", StringComparison.OrdinalIgnoreCase))
            {
                _inMarker = directive.Contains("supportLists", StringComparison.OrdinalIgnoreCase);
            }
            else if (directive.Equals("endif", StringComparison.OrdinalIgnoreCase))
            {
                _inMarker = false;
            }

            return end + 2;
        }

        var close = at + 1 < html.Length && html[at + 1] == '/';
        var nameStart = close ? at + 2 : at + 1;
        if (nameStart >= html.Length || !(char.IsLetter(html[nameStart]) || (close && html[nameStart] == '>')))
        {
            if (html.AsSpan(at).StartsWith("<!") || html.AsSpan(at).StartsWith("<?"))
            {
                var end = html.IndexOf('>', at);
                return end < 0 ? html.Length : end + 1;
            }

            Text("<");
            return at + 1;
        }

        var tagEnd = TagEnd(html, at);
        var nameEnd = nameStart;
        while (nameEnd < tagEnd && !char.IsWhiteSpace(html[nameEnd]) && html[nameEnd] is not ('/' or '>'))
        {
            nameEnd++;
        }

        var name = html[nameStart..nameEnd].ToLowerInvariant();
        if (close)
        {
            Close(name);
            return tagEnd + 1;
        }

        var body = html[nameEnd..Math.Max(nameEnd, tagEnd)];
        var attributes = Attributes(body);
        if (Hidden.Contains(name))
        {
            var end = html.IndexOf("</" + name, tagEnd, StringComparison.OrdinalIgnoreCase);
            return end < 0 ? html.Length : TagEnd(html, end) + 1;
        }

        if (name is "a" or "span" && IsCommentMark(name, attributes) && html.IndexOf("</" + name, tagEnd, StringComparison.OrdinalIgnoreCase) is >= 0 and var after)
        {
            return TagEnd(html, after) + 1;
        }

        Open(name, attributes, body.TrimEnd().EndsWith('/'));
        return tagEnd + 1;
    }

    /// <summary>
    /// Una ecuación de Word; devuelve dónde sigue. Detrás va lo mismo para los demás programas (una imagen), que solo se lee si la
    /// ecuación no se entendió.
    /// </summary>
    private int Equation(int at)
    {
        var close = html.IndexOf(OfficeMathHtml.End, at, StringComparison.OrdinalIgnoreCase);
        if (close < 0)
        {
            return html.Length;
        }

        var next = close + OfficeMathHtml.End.Length;
        if (equation is null || OfficeMathHtml.Read(html[(at + OfficeMathHtml.Start.Length)..close]) is not { } omml || equation(omml) is not { } read)
        {
            return next;
        }

        Ensure();
        _inlines.Add(read);
        _space = false;
        return html.AsSpan(next).TrimStart().StartsWith(OfficeMathHtml.OthersStart, StringComparison.OrdinalIgnoreCase) ? DirectiveEnd(next) : next;
    }

    /// <summary>Dónde acaba el <c>&lt;![if ...]&gt;</c> que hay en <paramref name="at"/>, con los que lleva dentro.</summary>
    private int DirectiveEnd(int at)
    {
        var depth = 0;
        while ((at = html.IndexOf("<!", at, StringComparison.Ordinal)) >= 0)
        {
            var rest = html.AsSpan(at);
            if (rest.StartsWith("<!--"))
            {
                at = html.IndexOf("-->", at, StringComparison.Ordinal);
                if (at < 0)
                {
                    break;
                }

                continue;
            }

            depth += rest.StartsWith("<![if", StringComparison.OrdinalIgnoreCase) ? 1 : rest.StartsWith(OfficeMathHtml.OthersEnd, StringComparison.OrdinalIgnoreCase) ? -1 : 0;
            at = html.IndexOf('>', at);
            if (at < 0)
            {
                break;
            }

            at++;
            if (depth == 0)
            {
                return at;
            }
        }

        return html.Length;
    }

    /// <summary>
    /// ¿Es la marca <c>[AL1]</c> de un comentario de Word o su espacio, que no son texto? En su sitio queda el comentario. También
    /// anota dónde empieza el tramo comentado, que sí es texto.
    /// </summary>
    private bool IsCommentMark(string name, Dictionary<string, string> attributes)
    {
        var css = attributes.GetValueOrDefault("style") ?? string.Empty;
        if (name == "span")
        {
            return css.Contains("mso-special-character:comment", StringComparison.OrdinalIgnoreCase);
        }

        Comment? Find(string? reference) => comments?.GetValueOrDefault(WordComments.NumberOf(reference) ?? string.Empty);
        if (attributes.GetValueOrDefault("class") == "msocomanchor")
        {
            if (Find(attributes.GetValueOrDefault("href")) is { } comment)
            {
                Ensure();
                if (comment.ParentId is null)
                {
                    _inlines.Add(new CommentMark(comment.Id, IsEnd: true));
                }

                _inlines.Add(comment);
            }

            return true;
        }

        // Una respuesta va con el comentario al que contesta, sin tramo propio.
        if (css.Contains("mso-comment-reference", StringComparison.OrdinalIgnoreCase) && Find(Css(css).GetValueOrDefault("mso-comment-reference")) is { ParentId: null } opened)
        {
            Ensure();
            _inlines.Add(new CommentMark(opened.Id));
        }

        return false;
    }

    /// <summary>Posición del <c>&gt;</c> que cierra la etiqueta, saltando el de dentro de los valores entre comillas.</summary>
    internal static int TagEnd(string html, int at)
    {
        char? quote = null;
        for (var i = at + 1; i < html.Length; i++)
        {
            var c = html[i];
            if (quote is { } q)
            {
                if (c == q)
                {
                    quote = null;
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i;
            }
        }

        return html.Length - 1;
    }

    private void Open(string name, Dictionary<string, string> attributes, bool selfClosing)
    {
        var css = Css(attributes.GetValueOrDefault("style"));
        switch (name)
        {
            case "br":
                Ensure();
                Append("\n");
                _space = true;
                return;
            case "a" when attributes.GetValueOrDefault("href") is { } href && Uri.TryCreate(href, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" or "mailto":
                _link = new Wrapper(Wrapper.Link) { Target = href };
                break;
            case "img":
                Image(attributes, css);
                return;
            case "hr":
                Flush();
                return;
            case "table":
                Flush();
                _tables.Push(new TableBuilder(attributes.GetValueOrDefault("border") is "0" && !(css.GetValueOrDefault("border")?.Contains("solid", StringComparison.OrdinalIgnoreCase) ?? false)));
                break;
            case "tr":
                Flush();
                if (_tables.TryPeek(out var rows))
                {
                    rows.StartRow();
                }

                break;
            case "td" or "th":
                Flush();
                if (_tables.TryPeek(out var table))
                {
                    table.StartCell(Number(attributes.GetValueOrDefault("colspan")), Number(attributes.GetValueOrDefault("rowspan")));
                }

                break;
            case "ul" or "ol":
                Flush();
                var numbered = name == "ol";
                _lists.Add((numbered, _lists.Count > 0 && _lists[^1].Numbered == numbered ? _lists[^1].Id : NewList(numbered)));
                break;
            default:
                if (ParagraphTags.Contains(name))
                {
                    Flush();
                    Start(name, attributes, css);
                }
                else if (Sections.Contains(name))
                {
                    Flush();
                }

                break;
        }

        if (selfClosing || Void.Contains(name))
        {
            return;
        }

        var format = Current;
        format = name switch
        {
            "b" or "strong" or "th" => format with { Bold = true },
            "i" or "em" or "cite" or "dfn" or "var" => format with { Italic = true },
            "u" or "ins" => format with { Underline = true },
            "s" or "strike" or "del" => format with { Strike = true },
            "sup" => format with { Script = ScriptPosition.Superscript },
            "sub" => format with { Script = ScriptPosition.Subscript },
            "mark" => format with { Highlight = "FFFF00" },
            "code" or "kbd" or "samp" or "tt" or "pre" => format with { Font = "Consolas" },
            "font" => Font(format, attributes),
            _ when name.Length == 2 && name[0] == 'h' && char.IsAsciiDigit(name[1]) => format with { Bold = false, Size = null },
            _ => format,
        };
        _frames.Add((name, Highlighted(Styled(format, css), css, name)));
        if (name == "pre")
        {
            _pre++;
        }
    }

    private void Close(string name)
    {
        if (ParagraphTags.Contains(name) || Sections.Contains(name) || name is "td" or "th" or "tr")
        {
            Flush();
        }

        switch (name)
        {
            case "a":
                _link = null;
                break;
            case "td" or "th" when _tables.TryPeek(out var table):
                table.EndCell();
                break;
            case "tr" when _tables.TryPeek(out var table):
                table.EndRow();
                break;
            case "table" when _tables.Count > 0:
                Flush();
                EndTable();
                break;
            case "ul" or "ol" when _lists.Count > 0:
                Flush();
                _lists.RemoveAt(_lists.Count - 1);
                break;
            case "pre" when _pre > 0:
                _pre--;
                break;
        }

        var index = _frames.FindLastIndex(f => f.Tag == name);
        if (index >= 0)
        {
            _frames.RemoveRange(index, _frames.Count - index);
        }
    }

    /// <summary>Formato del texto en el punto actual: el del elemento abierto más interior.</summary>
    private RunFormat Current => _frames.Count > 0 ? _frames[^1].Format : default;

    /// <summary>Empieza un párrafo con el estilo, la alineación y la lista que indica su etiqueta.</summary>
    private void Start(string name, Dictionary<string, string> attributes, Dictionary<string, string> css)
    {
        var classes = attributes.GetValueOrDefault("class") ?? string.Empty;
        string? style = name.Length == 2 && name[0] == 'h' && char.IsAsciiDigit(name[1]) && name[1] is >= '1' and <= '6' ? "Heading" + name[1]
            : classes.Contains("MsoTitle", StringComparison.OrdinalIgnoreCase) ? "Title"
            : classes.Contains("MsoSubtitle", StringComparison.OrdinalIgnoreCase) ? "Subtitle"
            : null;
        _paragraph = new Paragraph(style, []) { Alignment = Alignment(css.GetValueOrDefault("text-align") ?? attributes.GetValueOrDefault("align")) };
        if (name == "li" && _lists.Count > 0)
        {
            _paragraph = _paragraph with { List = new ListItem(_lists[^1].Id, Math.Min(_lists.Count - 1, 8)) };
        }

        // Lista de Word: "mso-list:l0 level2 lfo1"; si es de números o de viñetas lo dice el marcador escrito.
        _explicit = true;
        _wordList = null;
        _marker.Clear();
        if (css.GetValueOrDefault("mso-list") is { } list && WordList().Match(list) is { Success: true } match)
        {
            var level = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) - 1;
            _wordList = (Math.Clamp(level, 0, 8), match.Groups[1].Value + match.Groups[3].Value);
        }

        _space = true;
    }

    /// <summary>Párrafo en curso; si el texto llega fuera de uno, se abre uno implícito.</summary>
    private void Ensure()
    {
        if (_paragraph is null)
        {
            _paragraph = new Paragraph(null, []);
            _explicit = false;
            _wordList = null;
            _marker.Clear();
            _space = true;
        }
    }

    /// <summary>Cierra el párrafo en curso y lo añade a su contenedor (el cuerpo o la celda abierta).</summary>
    private void Flush()
    {
        if (_paragraph is not { } paragraph)
        {
            return;
        }

        // Los espacios de los bordes no cuentan, como al mostrar HTML.
        var inlines = _inlines.ToList();
        if (inlines.Count > 0 && inlines[0] is TextRun first)
        {
            inlines[0] = first with { Text = first.Text.TrimStart(' ') };
        }

        if (inlines.Count > 0 && inlines[^1] is TextRun last)
        {
            inlines[^1] = last with { Text = last.Text.TrimEnd(' ') };
        }

        inlines.RemoveAll(i => i is TextRun { Text.Length: 0 });
        if (_wordList is var (level, key))
        {
            var numbered = NumberMarker().IsMatch(_marker.ToString().Replace(' ', ' ').Trim());
            key += numbered ? "#" : "*";
            if (!_wordLists.TryGetValue(key, out var id))
            {
                _wordLists[key] = id = NewList(numbered);
            }

            paragraph = paragraph with { List = new ListItem(id, level) };
        }

        _paragraph = null;
        _inlines = ImmutableArray.CreateBuilder<Inline>();
        _wordList = null;
        _marker.Clear();
        if (inlines.Count > 0 || paragraph.StyleId is not null || paragraph.List is not null || _explicit)
        {
            Container().Add(paragraph with { Inlines = [.. inlines] });
        }
    }

    /// <summary>Bloques donde va el párrafo que se cierra: la celda abierta de la tabla más interior, o el cuerpo.</summary>
    private List<Block> Container() => _tables.TryPeek(out var table) ? table.Cell() : _body;

    private void Text(string raw)
    {
        if (raw.Length == 0)
        {
            return;
        }

        var text = WebUtility.HtmlDecode(raw);
        if (_inMarker)
        {
            _marker.Append(text);
            return;
        }

        var collapsed = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (_pre > 0)
            {
                collapsed.Append(c == '\r' ? string.Empty : c.ToString());
                _space = false;
            }
            else if (c == ' ')
            {
                collapsed.Append(' ');
                _space = false;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (!_space)
                {
                    collapsed.Append(' ');
                    _space = true;
                }
            }
            else
            {
                collapsed.Append(c);
                _space = false;
            }
        }

        if (collapsed.Length == 0 || (_paragraph is null && string.IsNullOrWhiteSpace(collapsed.ToString())))
        {
            return;
        }

        Ensure();
        Append(collapsed.ToString());
    }

    /// <summary>Añade texto con el formato actual, unido al fragmento anterior si tiene el mismo.</summary>
    private void Append(string text)
    {
        var format = Current;
        if (_inlines.Count > 0 && _inlines[^1] is TextRun last && last.Format == format && last.Wrapper == _link)
        {
            _inlines[^1] = last with { Text = last.Text + text };
        }
        else
        {
            _inlines.Add(new TextRun(text, format) { Wrapper = _link });
        }
    }

    /// <summary>Imagen incrustada (<c>data:</c>) o de un archivo local, como las que deja Word; nunca de la red.</summary>
    private void Image(Dictionary<string, string> attributes, Dictionary<string, string> css)
    {
        if (attributes.GetValueOrDefault("src") is not { } source || Bytes(source) is not ({ } bytes, var contentType))
        {
            if (attributes.GetValueOrDefault("alt") is { Length: > 0 } alt)
            {
                Text(alt);
            }

            return;
        }

        var natural = (contentType == "image/svg+xml" ? SvgSize(bytes) : PixelSize(bytes)) ?? (200, 150);
        var width = Pixels(css.GetValueOrDefault("width") ?? attributes.GetValueOrDefault("width"));
        var height = Pixels(css.GetValueOrDefault("height") ?? attributes.GetValueOrDefault("height"));
        (width, height) = (width, height) switch
        {
            ({ } w, { } h) => (w, h),
            ({ } w, null) => (w, w * natural.Height / Math.Max(natural.Width, 1)),
            (null, { } h) => (h * natural.Width / Math.Max(natural.Height, 1), h),
            _ => (natural.Width, natural.Height),
        };

        (_resources, var id) = _resources.Add(new Resource(contentType, bytes), contentType switch
        {
            "image/jpeg" => "jpg",
            "image/gif" => "gif",
            "image/bmp" => "bmp",
            "image/tiff" => "tiff",
            "image/svg+xml" => "svg",
            _ => "png",
        });
        Ensure();
        _inlines.Add(new Model.Image(id, Length.FromInches(width!.Value / 96), Length.FromInches(height!.Value / 96)));
        _space = false;
    }

    private (byte[] Bytes, string ContentType)? Bytes(string source)
    {
        try
        {
            if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && source.IndexOf(',', StringComparison.Ordinal) is var comma and > 0)
            {
                var header = source[5..comma];
                var type = header.Split(';')[0];
                if (!type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                // Un SVG suele ir como texto, sin base64.
                var data = source[(comma + 1)..];
                return (header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(data) : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(data)), type.ToLowerInvariant());
            }

            if (files is not null)
            {
                return files(source);
            }

            if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile && File.Exists(uri.LocalPath))
            {
                var bytes = File.ReadAllBytes(uri.LocalPath);
                return Path.GetExtension(uri.LocalPath).ToLowerInvariant() switch
                {
                    ".png" => (bytes, "image/png"),
                    ".jpg" or ".jpeg" => (bytes, "image/jpeg"),
                    ".gif" => (bytes, "image/gif"),
                    ".bmp" => (bytes, "image/bmp"),
                    ".tif" or ".tiff" => (bytes, "image/tiff"),
                    ".svg" => (bytes, "image/svg+xml"),
                    _ => null,
                };
            }
        }
        catch (FormatException)
        {
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>Tamaño en píxeles de un PNG, GIF o JPEG, leído de su cabecera.</summary>
    /// <summary>Tamaño natural de un SVG: el que declara o el de su ventana.</summary>
    private static (double Width, double Height)? SvgSize(byte[] bytes)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes, writable: false), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            reader.MoveToContent();
            var box = (reader.GetAttribute("viewBox") ?? string.Empty).Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(Pixels).ToList();
            var (w, h) = box is [_, _, > 0, > 0] ? (box[2]!.Value, box[3]!.Value) : (300.0, 150.0);
            return (Pixels(reader.GetAttribute("width")), Pixels(reader.GetAttribute("height"))) switch
            {
                ({ } width, { } height) => (width, height),
                ({ } width, null) => (width, width * h / w),
                (null, { } height) => (height * w / h, height),
                _ => (w, h),
            };
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static (double Width, double Height)? PixelSize(byte[] b)
    {
        if (b.Length > 24 && b[0] == 0x89 && b[1] == 'P')
        {
            return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
        }

        if (b.Length > 10 && b[0] == 'G' && b[1] == 'I')
        {
            return (b[6] | (b[7] << 8), b[8] | (b[9] << 8));
        }

        for (var i = 2; b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8 && i + 9 < b.Length;)
        {
            if (b[i] != 0xFF)
            {
                return null;
            }

            var marker = b[i + 1];
            var length = (b[i + 2] << 8) | b[i + 3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
            }

            i += 2 + length;
        }

        return null;
    }

    /// <summary>Medida CSS o de atributo en píxeles (96 por pulgada); <c>null</c> si no es absoluta.</summary>
    private static double? Pixels(string? value)
    {
        if (value is null || Measure(value) is not ({ } number, var unit))
        {
            return null;
        }

        return unit switch
        {
            "" or "px" => number,
            "pt" => number * 96 / 72,
            "in" => number * 96,
            "cm" => number * 96 / 2.54,
            "mm" => number * 96 / 25.4,
            _ => null,
        };
    }

    private static (double? Number, string Unit) Measure(string value)
    {
        var match = MeasureRegex().Match(value.Trim());
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? (number, match.Groups[2].Value.ToLowerInvariant())
            : (null, string.Empty);
    }

    private static int Number(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, 63) : 1;

    private int NewList(bool numbered)
    {
        var id = _definitions.Count + 1;
        _definitions = _definitions.Add(id, ListDefinition.Default(numbered, -id));
        return id;
    }

    private void EndTable()
    {
        var table = _tables.Pop().Build();
        if (table is not null)
        {
            Container().Add(table);
        }
    }

    /// <summary>Formato de <c>&lt;font face size color&gt;</c>.</summary>
    private static RunFormat Font(RunFormat format, Dictionary<string, string> attributes)
    {
        if (attributes.GetValueOrDefault("face") is { Length: > 0 } face)
        {
            format = format with { Font = face.Split(',')[0].Trim().Trim('"', '\'') };
        }

        if (int.TryParse(attributes.GetValueOrDefault("size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
        {
            format = format with { Size = FontSizes[Math.Clamp(size, 1, 7) - 1] };
        }

        return attributes.GetValueOrDefault("color") is { } color && Color(color) is { } rgb ? format with { Color = rgb } : format;
    }

    /// <summary>Aplica al formato las propiedades CSS de letra: familia, tamaño, grosor, estilo, subrayado y color.</summary>
    private static RunFormat Styled(RunFormat format, Dictionary<string, string> css)
    {
        if (css.GetValueOrDefault("font-family") is { Length: > 0 } family)
        {
            var first = family.Split(',')[0].Trim().Trim('"', '\'');
            if (first.Length > 0 && first is not ("serif" or "sans-serif" or "monospace" or "inherit" or "initial"))
            {
                format = format with { Font = first };
            }
        }

        if (css.GetValueOrDefault("font-size") is { } size && Measure(size) is ({ } number, var unit))
        {
            double? points = unit switch
            {
                "pt" => number,
                "px" => number * 0.75,
                "em" or "rem" => number * (format.Size ?? 11),
                "%" => number / 100 * (format.Size ?? 11),
                _ => null,
            };
            if (points is > 0)
            {
                format = format with { Size = Math.Round(points.Value * 2) / 2 };
            }
        }

        if (css.GetValueOrDefault("font-weight") is { } weight)
        {
            format = format with { Bold = weight is "bold" or "bolder" || (int.TryParse(weight, out var w) && w >= 600) };
        }

        if (css.GetValueOrDefault("font-style") is { } style)
        {
            format = format with { Italic = style is "italic" or "oblique" };
        }

        if ((css.GetValueOrDefault("text-decoration") ?? css.GetValueOrDefault("text-decoration-line")) is { } decoration)
        {
            format = format with
            {
                Underline = decoration.Contains("underline", StringComparison.Ordinal),
                Strike = decoration.Contains("line-through", StringComparison.Ordinal),
            };
        }

        // Tipo de subrayado: el de CSS o el que escribe Word (text-underline).
        if ((css.GetValueOrDefault("text-decoration-style") ?? css.GetValueOrDefault("text-underline")) is { } line && format.Underline)
        {
            format = format with
            {
                UnderlineKind = line switch
                {
                    "double" => UnderlineKind.DoubleLine,
                    "dotted" => UnderlineKind.Dotted,
                    "dashed" or "dash" => UnderlineKind.Dashed,
                    "wavy" or "wave" => UnderlineKind.Wave,
                    "thick" => UnderlineKind.Thick,
                    "words" => UnderlineKind.Words,
                    _ => UnderlineKind.Line,
                },
            };
        }

        if (css.GetValueOrDefault("text-transform") is { } transform)
        {
            format = format with { AllCaps = transform == "uppercase" };
        }

        if (css.GetValueOrDefault("font-variant") is { } variant)
        {
            format = format with { SmallCaps = variant.Contains("small-caps", StringComparison.Ordinal) };
        }

        if (css.GetValueOrDefault("vertical-align") is { } align)
        {
            format = format with
            {
                Script = align switch
                {
                    "super" => ScriptPosition.Superscript,
                    "sub" => ScriptPosition.Subscript,
                    _ => format.Script,
                },
            };
        }

        return css.GetValueOrDefault("color") is { } color && Color(color) is { } rgb ? format with { Color = rgb } : format;
    }

    /// <summary>
    /// Resaltado: el de Word (<c>mso-highlight</c>) o el fondo de un elemento en línea. El fondo de bloques y celdas
    /// no es resaltado del texto, y el blanco es el de la página.
    /// </summary>
    private static RunFormat Highlighted(RunFormat format, Dictionary<string, string> css, string name)
    {
        var value = css.GetValueOrDefault("mso-highlight")
            ?? (name is "span" or "font" or "mark" or "b" or "strong" or "i" or "em" or "u"
                ? css.GetValueOrDefault("background-color") ?? css.GetValueOrDefault("background")
                : null);
        if (value is null)
        {
            return format;
        }

        var rgb = Color(value.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty);
        return format with { Highlight = rgb is "FFFFFF" ? null : rgb ?? format.Highlight };
    }

    /// <summary>Color CSS como RGB hexadecimal; <c>null</c> si es el automático (negro, windowtext) o no se entiende.</summary>
    private static string? Color(string value)
    {
        value = value.Trim().ToLowerInvariant();
        var rgb = value switch
        {
            "red" => "FF0000",
            "green" => "008000",
            "blue" => "0000FF",
            "white" => "FFFFFF",
            "gray" or "grey" => "808080",
            "yellow" => "FFFF00",
            "orange" => "FFA500",
            "purple" => "800080",
            "navy" => "000080",
            "maroon" => "800000",
            "teal" => "008080",
            "olive" => "808000",
            _ when value.StartsWith('#') && value.Length == 7 => value[1..],
            _ when value.StartsWith('#') && value.Length == 4 => string.Concat(value[1..].Select(c => $"{c}{c}")),
            _ when RgbRegex().Match(value) is { Success: true } m => string.Concat(Enumerable.Range(1, 3).Select(k =>
                Math.Clamp(int.Parse(m.Groups[k].Value, CultureInfo.InvariantCulture), 0, 255).ToString("X2", CultureInfo.InvariantCulture))),
            _ => null,
        };
        return rgb is null || rgb.Any(c => !char.IsAsciiHexDigit(c)) || rgb == "000000" ? null : rgb.ToUpperInvariant();
    }

    private static ParagraphAlignment? Alignment(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "center" or "middle" => ParagraphAlignment.Center,
        "right" or "end" => ParagraphAlignment.Right,
        "justify" => ParagraphAlignment.Justify,
        "left" or "start" => ParagraphAlignment.Left,
        _ => null,
    };

    /// <summary>Atributos de una etiqueta, en minúsculas y ya decodificados.</summary>
    internal static Dictionary<string, string> Attributes(string body)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in AttributeRegex().Matches(body))
        {
            var value = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value;
            attributes.TryAdd(match.Groups[1].Value.ToLowerInvariant(), WebUtility.HtmlDecode(value));
        }

        return attributes;
    }

    /// <summary>Propiedades de un atributo <c>style</c>, con el nombre en minúsculas.</summary>
    internal static Dictionary<string, string> Css(string? style)
    {
        var css = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in (style ?? string.Empty).Split(';'))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                css[declaration[..colon].Trim().ToLowerInvariant()] = declaration[(colon + 1)..].Replace("!important", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
            }
        }

        return css;
    }

    [GeneratedRegex("""([^\s=/>"']+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+)))?""")]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"^(-?\d*\.?\d+)\s*(px|pt|in|cm|mm|em|rem|%)?", RegexOptions.IgnoreCase)]
    private static partial Regex MeasureRegex();

    [GeneratedRegex(@"rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)")]
    private static partial Regex RgbRegex();

    [GeneratedRegex(@"(l\d+)\s+level(\d+)(?:\s+(lfo\d+))?", RegexOptions.IgnoreCase)]
    private static partial Regex WordList();

    /// <summary>Marcador escrito de un elemento numerado: <c>1.</c>, <c>a)</c>, <c>(iv)</c>, <c>2.1.</c>...</summary>
    [GeneratedRegex(@"^\(?[0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*[.)]$")]
    private static partial Regex NumberMarker();

    /// <summary>Tabla en construcción: filas de celdas, con las combinaciones verticales (<c>rowspan</c>) pendientes.</summary>
    private sealed class TableBuilder(bool borderless)
    {
        private readonly List<List<TableCell>> _rows = [];
        private readonly Dictionary<int, (int Remaining, int Span)> _pending = [];
        private List<TableCell>? _row;
        private (int Column, int Span, int RowSpan, List<Block> Blocks)? _cell;
        private int _column;

        public void StartRow()
        {
            EndRow();
            _row = [];
            _column = 0;
        }

        public void StartCell(int span, int rowSpan)
        {
            EndCell();
            if (_row is null)
            {
                StartRow();
            }

            Continue();
            _cell = (_column, span, rowSpan, []);
        }

        /// <summary>Bloques de la celda abierta; texto fuera de una celda abre una.</summary>
        public List<Block> Cell()
        {
            if (_cell is null)
            {
                StartCell(1, 1);
            }

            return _cell!.Value.Blocks;
        }

        public void EndCell()
        {
            if (_cell is not var (column, span, rowSpan, blocks))
            {
                return;
            }

            _cell = null;
            if (blocks.Count == 0 || blocks[^1] is not Paragraph)
            {
                blocks.Add(new Paragraph(null, []));
            }

            _row!.Add(new TableCell([.. blocks], span, rowSpan > 1 ? VerticalMerge.Restart : VerticalMerge.None));
            if (rowSpan > 1)
            {
                _pending[column] = (rowSpan - 1, span);
            }

            _column += span;
        }

        public void EndRow()
        {
            EndCell();
            if (_row is null)
            {
                return;
            }

            Continue(all: true);
            if (_row.Count > 0)
            {
                _rows.Add(_row);
            }

            _row = null;
        }

        /// <summary>Añade las celdas de continuación de las combinaciones verticales que caen en la columna actual.</summary>
        private void Continue(bool all = false)
        {
            while (_pending.Count > 0)
            {
                var column = all ? _pending.Keys.Where(c => c >= _column).DefaultIfEmpty(-1).Min() : _column;
                if (column < 0 || !_pending.TryGetValue(column, out var pending))
                {
                    return;
                }

                // Las columnas saltadas hasta la combinación se rellenan con celdas vacías.
                for (; _column < column; _column++)
                {
                    _row!.Add(new TableCell([new Paragraph(null, [])]));
                }

                _row!.Add(new TableCell([new Paragraph(null, [])], pending.Span, VerticalMerge.Continue));
                _column += pending.Span;
                if (pending.Remaining > 1)
                {
                    _pending[column] = (pending.Remaining - 1, pending.Span);
                }
                else
                {
                    _pending.Remove(column);
                }
            }
        }

        public Table? Build()
        {
            EndRow();
            if (_rows.Count == 0)
            {
                return null;
            }

            var columns = _rows.Max(r => r.Sum(c => c.GridSpan));
            var rows = _rows.Select(r =>
            {
                var missing = columns - r.Sum(c => c.GridSpan);
                return new TableRow([.. r, .. Enumerable.Range(0, missing).Select(_ => new TableCell([new Paragraph(null, [])]))]);
            });
            var line = new Border(BorderStyle.Solid);
            var borders = borderless ? default : new BorderSet(line, line, line, line, line, line);
            var width = Length.FromInches(6.5 / columns);
            return new Table(null, [.. Enumerable.Repeat(width, columns)], borders, [.. rows]);
        }
    }
}
