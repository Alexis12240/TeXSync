using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Xml;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Lee <c>document.xml</c> en una sola pasada con <see cref="XmlReader"/> y registra, para cada nodo,
/// su rango de caracteres en el texto original. No construye un DOM del documento: la memoria es el texto
/// del XML más un registro pequeño por nodo. Los fragmentos con estructura rica (propiedades de tabla y de
/// celda, dibujos, <c>w:sectPr</c>) se interpretan sueltos con las clases tipadas del SDK de OpenXML.
/// </summary>
internal sealed class DocxReader
{
    /// <summary>Tablas anidadas a más profundidad se conservan sin editar (evita desbordar la pila).</summary>
    private const int MaxTableDepth = 24;

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreWhitespace = false,
        IgnoreComments = false,
        IgnoreProcessingInstructions = false,
    };

    private readonly string _xml;
    private readonly int[] _lineStarts;
    private readonly XmlReader _reader;
    private readonly IXmlLineInfo _info;
    private readonly PackageIndex _package;
    private DocxSource _source = null!;
    private int _tableDepth;

    /// <summary>Se activa al encontrar dentro de una tabla algo que su modelo no representa.</summary>
    private bool _tableUnsupported;

    private DocxReader(string xml, PackageIndex package)
    {
        _xml = xml;
        _package = package;
        _lineStarts = LineStarts(xml);
        _reader = XmlReader.Create(new StringReader(xml), Settings);
        _info = (IXmlLineInfo)_reader;
    }

    public static Document Import(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        var index = PackageIndex.Read(zip);
        var entry = zip.GetEntry(index.MainPart) ?? throw new InvalidDataException($"Falta la parte {index.MainPart}.");
        var bytes = PackageIndex.ReadBytes(zip, entry);

        var hadBom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        string xml;
        using (var text = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            xml = text.ReadToEnd();
        }

        var reader = new DocxReader(xml, index);
        Document document;
        using (reader._reader)
        {
            document = reader.ReadDocument(package, hadBom);
        }

        return document with { Styles = StyleReader.Read(zip, index), Resources = index.Images(package, zip) };
    }

    private Document ReadDocument(byte[] package, bool hadBom)
    {
        _reader.MoveToContent();
        var rootNamespaces = new StringBuilder();
        if (_reader.MoveToFirstAttribute())
        {
            do
            {
                if (_reader.Prefix == "xmlns" || _reader.Name == "xmlns")
                {
                    rootNamespaces.Append(' ').Append(_reader.Name).Append("=\"")
                        .Append(Escape.Attribute(_reader.Value)).Append('"');
                }
            }
            while (_reader.MoveToNextAttribute());

            _reader.MoveToElement();
        }

        while (!(_reader.NodeType == XmlNodeType.Element && IsWord("body")))
        {
            if (!_reader.Read())
            {
                throw new InvalidDataException("El documento no tiene w:body.");
            }
        }

        var prefix = _reader.Prefix;
        var bodyDepth = _reader.Depth;

        if (_reader.IsEmptyElement)
        {
            _source = NewSource(package, hadBom, prefix, rootNamespaces, ..^0);
            _source.Tail = ^0..;
            return new Document([], _source);
        }

        _reader.Read();
        var headEnd = Position();
        _source = NewSource(package, hadBom, prefix, rootNamespaces, ..headEnd);
        var previousEnd = headEnd;
        var blocks = ReadBlocks(bodyDepth, ref previousEnd, body: true);
        foreach (var block in blocks)
        {
            _source.BlockKeys.Add(block.Origin!.Key);
        }

        PageSetup? page = null;
        if (_reader.NodeType == XmlNodeType.Element && IsWord("sectPr"))
        {
            page = ReadPage();
        }

        _source.Tail = previousEnd..;
        return new Document(blocks, _source) { Page = page };
    }

    private DocxSource NewSource(byte[] package, bool hadBom, string prefix, StringBuilder namespaces, Range head) =>
        new()
        {
            Package = package,
            DocumentPartName = _package.MainPart,
            Xml = _xml,
            HadBom = hadBom,
            W = prefix,
            RootNamespaces = namespaces.ToString(),
            Head = head,
        };

    /// <summary>Asigna la clave del fragmento y la huella de importación a un nodo ya completo.</summary>
    private T Register<T>(T node, Fragment fragment)
        where T : Node =>
        (T)(node with { Origin = new Origin(_source.Add(fragment), node.Fingerprint) });

    /// <summary>
    /// Lee los bloques hijos del elemento de profundidad <paramref name="parentDepth"/> (el cuerpo o una celda).
    /// En el cuerpo se detiene en el <c>w:sectPr</c> final, que pertenece a la cola.
    /// </summary>
    private ImmutableArray<Block> ReadBlocks(int parentDepth, ref int previousEnd, bool body)
    {
        var blocks = ImmutableArray.CreateBuilder<Block>();
        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == parentDepth))
        {
            if (_reader.EOF)
            {
                throw new InvalidDataException("El documento termina antes de cerrar sus elementos.");
            }

            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            if (body && IsWord("sectPr"))
            {
                break;
            }

            var start = Position();
            blocks.Add(IsWord("p") ? ReadParagraph(previousEnd, start)
                : IsWord("tbl") ? ReadTable(previousEnd, start)
                : ReadPreservedBlock(previousEnd, start));
            previousEnd = Position();
        }

        return blocks.ToImmutable();
    }

    private PreservedBlock ReadPreservedBlock(int previousEnd, int start)
    {
        var kind = _reader.LocalName;
        var text = ConsumeElement();
        return Register(new PreservedBlock(kind, text), Fragment.Atomic(previousEnd, start, Position()));
    }

    private Paragraph ReadParagraph(int previousEnd, int start)
    {
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return Register(new Paragraph(null, []), Fragment.Atomic(previousEnd, start, Position()) with { Snapshot = new ParagraphSnapshot(null, null) });
        }

        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        var headerEnd = openEnd;
        var previous = openEnd;
        Range? properties = null;
        string? styleId = null;
        ParagraphAlignment? alignment = null;
        var inlines = ImmutableArray.CreateBuilder<Inline>();

        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            var childStart = Position();
            if (IsWord("pPr") && properties is null && inlines.Count == 0)
            {
                (styleId, alignment) = ReadParagraphProperties();
                properties = childStart..Position();
                headerEnd = Position();
            }
            else
            {
                ReadInline(previous, childStart, null, inlines);
            }

            previous = Position();
        }

        var closeStart = previous;
        _reader.Read();
        var end = Position();
        var paragraph = new Paragraph(styleId, inlines.ToImmutable()) { Alignment = alignment };
        return Register(paragraph, new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end)
        {
            Properties = properties,
            Snapshot = new ParagraphSnapshot(styleId, alignment),
        });
    }

    /// <summary>Lee un hijo en línea de un párrafo o de un envoltorio.</summary>
    private void ReadInline(int previousEnd, int start, Wrapper? wrapper, ImmutableArray<Inline>.Builder inlines)
    {
        if (IsWord("r"))
        {
            inlines.Add(ReadRun(previousEnd, start, wrapper));
        }
        else if (WrapperKind() is { } kind)
        {
            ReadWrapper(previousEnd, start, kind, wrapper, inlines);
        }
        else
        {
            var name = _reader.LocalName;
            var text = ConsumeElement();
            inlines.Add(Register(new PreservedInline(name, text) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position())));
        }
    }

    /// <summary>Clase de envoltorio del elemento actual, o <c>null</c> si no envuelve contenido en línea.</summary>
    private string? WrapperKind() => _reader.NamespaceURI != WordNames.Main ? null : _reader.LocalName switch
    {
        "hyperlink" => Wrapper.Link,
        "ins" or "moveTo" => Wrapper.Insertion,
        "del" or "moveFrom" => Wrapper.Deletion,
        "fldSimple" => Wrapper.Field,
        "sdt" => Wrapper.Control,
        "smartTag" or "customXml" => "tag",
        "dir" or "bdo" => "direction",
        _ => null,
    };

    /// <summary>
    /// Lee un envoltorio: su etiqueta y propiedades (<c>w:sdtPr</c>, <c>w:smartTagPr</c>...) forman la cabecera
    /// y su contenido se lee como elementos en línea que lo llevan en <see cref="Inline.Wrapper"/>.
    /// Uno sin contenido se conserva entero.
    /// </summary>
    private void ReadWrapper(int previousEnd, int start, string kind, Wrapper? outer, ImmutableArray<Inline>.Builder inlines)
    {
        var name = _reader.LocalName;
        var isControl = name == "sdt";
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            inlines.Add(Register(new PreservedInline(name, string.Empty) { Wrapper = outer }, Fragment.Atomic(previousEnd, start, Position())));
            return;
        }

        // La clave se reserva antes de leer el contenido: sus elementos ya apuntan al envoltorio.
        var key = _source.Add(Fragment.Atomic(previousEnd, start, start));
        var wrapper = new Wrapper(kind, outer);
        wrapper = wrapper with { Origin = new Origin(key, wrapper.Fingerprint) };
        var first = inlines.Count;
        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        var headerEnd = openEnd;
        var contentDepth = isControl ? -1 : depth;
        var hidden = new StringBuilder();

        // Cabecera: propiedades al principio y, en un control de contenido, hasta abrir w:sdtContent.
        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            if (isControl && IsWord("sdtContent") && !_reader.IsEmptyElement)
            {
                contentDepth = _reader.Depth;
                _reader.Read();
                headerEnd = Position();
                break;
            }

            if (!isControl && !(IsWord("fldData") || IsWord("smartTagPr") || IsWord("customXmlPr")))
            {
                break;
            }

            hidden.Append(ConsumeElement());
            headerEnd = Position();
        }

        var previous = headerEnd;
        if (contentDepth >= 0)
        {
            while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == contentDepth))
            {
                if (_reader.NodeType != XmlNodeType.Element)
                {
                    _reader.Read();
                    continue;
                }

                ReadInline(previous, Position(), wrapper, inlines);
                previous = Position();
            }
        }

        // Lo que quede hasta cerrar el envoltorio (el cierre de w:sdtContent, en un control) es su cola.
        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType == XmlNodeType.Element)
            {
                hidden.Append(ConsumeElement());
            }
            else
            {
                _reader.Read();
            }
        }

        _reader.Read();
        var end = Position();
        if (inlines.Count == first)
        {
            inlines.Add(Register(new PreservedInline(name, hidden.ToString()) { Wrapper = outer }, Fragment.Atomic(previousEnd, start, end)));
            return;
        }

        var children = ImmutableArray.CreateBuilder<int>(inlines.Count - first);
        for (var i = first; i < inlines.Count; i++)
        {
            children.Add(inlines[i].Origin!.Key);
        }

        _source.Fragments[key] = new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, previous..end) { Snapshot = children.MoveToImmutable() };
    }

    private Inline ReadRun(int previousEnd, int start, Wrapper? wrapper)
    {
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return Register(new TextRun(string.Empty) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position()));
        }

        var deleted = wrapper?.Is(Wrapper.Deletion) ?? false;

        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        var headerEnd = openEnd;
        Range? properties = null;
        var format = default(RunFormat);
        var text = new StringBuilder();
        List<string>? otherKinds = null;
        Range? drawing = null;
        Namespaces? drawingScope = null;

        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            var childStart = Position();
            if (IsWord("rPr") && properties is null)
            {
                format = ReadRunFormat();
                properties = childStart..Position();
                headerEnd = Position();
            }
            else if (IsWord(deleted ? "delText" : "t"))
            {
                text.Append(ConsumeElement());
            }
            else if (TextMark() is { } mark)
            {
                // Tabulador, saltos y guiones especiales son caracteres del texto: el fragmento sigue siendo editable.
                ConsumeElement();
                text.Append(mark);
            }
            else
            {
                var isDrawing = IsWord("drawing");
                drawingScope = isDrawing ? Namespaces.Capture(_reader) : drawingScope;
                (otherKinds ??= []).Add(_reader.LocalName);
                text.Append(ConsumeElement());
                drawing = isDrawing ? childStart..Position() : drawing;
            }
        }

        var closeStart = Position();
        _reader.Read();
        var end = Position();
        var fragment = new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end) { Properties = properties, Snapshot = format };

        if (otherKinds is null)
        {
            return Register(new TextRun(text.ToString(), format) { Wrapper = wrapper }, fragment);
        }

        // Una imagen es un fragmento con un único w:drawing de imagen y sin texto visible.
        if (text.Length == 0 && otherKinds.Count(k => k == "drawing") == 1 && drawing is { } range
            && Drawings.Read(_source.Slice(range), drawingScope!, _package) is { } image)
        {
            return Register(image with { Wrapper = wrapper }, fragment with { Inner = range, Snapshot = image, Scope = drawingScope });
        }

        return Register(new PreservedInline("r:" + string.Join('+', otherKinds.Distinct()), text.ToString()) { Wrapper = wrapper }, fragment);
    }

    private Block ReadTable(int previousEnd, int start)
    {
        if (_reader.IsEmptyElement || _tableDepth >= MaxTableDepth)
        {
            return ReadPreservedBlock(previousEnd, start);
        }

        var outerUnsupported = _tableUnsupported;
        _tableUnsupported = false;
        _tableDepth++;

        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        var headerEnd = openEnd;
        var previous = openEnd;
        Range? properties = null;
        Range? grid = null;
        Namespaces? scope = null;
        string? styleId = null;
        var borders = default(BorderSet);
        var columns = ImmutableArray<Length>.Empty;
        var rows = ImmutableArray.CreateBuilder<TableRow>();
        var text = new StringBuilder();

        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            var childStart = Position();
            if (IsWord("tblPr") && properties is null && rows.Count == 0)
            {
                scope = Namespaces.Capture(_reader);
                ConsumeElement();
                properties = childStart..Position();
                headerEnd = previous = Position();
                var tblPr = new W.TableProperties(scope.Inject(_source.Slice(properties.Value)));
                styleId = tblPr.TableStyle?.Val?.Value;
                borders = Measures.Borders(tblPr.TableBorders);
            }
            else if (IsWord("tblGrid") && grid is null && rows.Count == 0)
            {
                scope ??= Namespaces.Capture(_reader);
                ConsumeElement();
                grid = childStart..Position();
                headerEnd = previous = Position();
                var tblGrid = new W.TableGrid(scope.Inject(_source.Slice(grid.Value)));
                columns = [.. tblGrid.Elements<W.GridColumn>().Select(c => Measures.Twips(c.Width?.InnerText) ?? Length.Zero)];
            }
            else if (IsWord("tr"))
            {
                rows.Add(ReadRow(previous, childStart, text));
                text.Append('\n');
                previous = Position();
            }
            else
            {
                SkipMarker(text);
            }
        }

        var closeStart = previous;
        _reader.Read();
        var end = Position();
        var unsupported = _tableUnsupported || properties is null || grid is null;
        _tableDepth--;
        _tableUnsupported = outerUnsupported;

        if (unsupported)
        {
            return Register(new PreservedBlock("tbl", text.ToString().TrimEnd('\n')), Fragment.Atomic(previousEnd, start, end));
        }

        var table = new Table(styleId, columns, borders, rows.ToImmutable());
        return Register(table, new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end)
        {
            Properties = properties,
            Inner = grid,
            Scope = scope,
            Snapshot = new TableSnapshot(styleId, columns, borders),
        });
    }

    private TableRow ReadRow(int previousEnd, int start, StringBuilder text)
    {
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return Register(new TableRow([]), Fragment.Atomic(previousEnd, start, Position()));
        }

        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        var headerEnd = openEnd;
        var previous = openEnd;
        var cells = ImmutableArray.CreateBuilder<TableCell>();

        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            var childStart = Position();
            if ((IsWord("tblPrEx") || IsWord("trPr")) && cells.Count == 0)
            {
                ConsumeElement();
                headerEnd = previous = Position();
            }
            else if (IsWord("tc"))
            {
                var cell = ReadCell(previous, childStart);
                cells.Add(cell);
                text.Append(cell.PlainText).Append('\t');
                previous = Position();
            }
            else
            {
                SkipMarker(text);
            }
        }

        var closeStart = previous;
        _reader.Read();
        var end = Position();
        return Register(new TableRow(cells.ToImmutable()), new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end));
    }

    private TableCell ReadCell(int previousEnd, int start)
    {
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return Register(new TableCell([]), Fragment.Atomic(previousEnd, start, Position()) with { Snapshot = new CellSnapshot(1, VerticalMerge.None, default) });
        }

        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        var headerEnd = openEnd;
        var previous = openEnd;
        Range? properties = null;
        Namespaces? scope = null;
        var span = 1;
        var merge = VerticalMerge.None;
        var borders = default(BorderSet);

        while (_reader.NodeType != XmlNodeType.Element && !(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            _reader.Read();
        }

        if (_reader.NodeType == XmlNodeType.Element && IsWord("tcPr"))
        {
            var propertiesStart = Position();
            scope = Namespaces.Capture(_reader);
            ConsumeElement();
            properties = propertiesStart..Position();
            headerEnd = previous = Position();
            var tcPr = new W.TableCellProperties(scope.Inject(_source.Slice(properties.Value)));
            span = (int)Math.Clamp(Measures.Integer(tcPr.GridSpan?.Val?.InnerText) ?? 1, 1, 1000);
            merge = tcPr.VerticalMerge is null ? VerticalMerge.None
                : tcPr.VerticalMerge.Val?.InnerText == "restart" ? VerticalMerge.Restart : VerticalMerge.Continue;
            borders = Measures.Borders(tcPr.TableCellBorders);
        }

        var blocks = ReadBlocks(depth, ref previous, body: false);
        var closeStart = previous;
        _reader.Read();
        var end = Position();
        return Register(new TableCell(blocks, span, merge, borders), new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end)
        {
            Properties = properties,
            Scope = scope,
            Snapshot = new CellSnapshot(span, merge, borders),
        });
    }

    /// <summary>
    /// Consume un hijo de tabla o fila que no es estructura. Las marcas sin texto (marcadores, rangos de comentario,
    /// permisos) quedan dentro del fragmento del hermano siguiente; cualquier otra cosa hace la tabla no editable.
    /// </summary>
    private void SkipMarker(StringBuilder text)
    {
        var kind = _reader.LocalName;
        var marker = _reader.NamespaceURI == WordNames.Main && (kind == "proofErr" || kind.EndsWith("Start", StringComparison.Ordinal) || kind.EndsWith("End", StringComparison.Ordinal));
        var visible = ConsumeElement();
        text.Append(visible);
        if (!marker || visible.Length > 0)
        {
            _tableUnsupported = true;
        }
    }

    private PageSetup ReadPage()
    {
        var start = Position();
        var scope = Namespaces.Capture(_reader);
        ConsumeElement();
        var range = start..Position();
        var sectPr = new W.SectionProperties(scope.Inject(_source.Slice(range)));
        var defaults = PageSetup.Default;
        var size = sectPr.GetFirstChild<W.PageSize>();
        var margin = sectPr.GetFirstChild<W.PageMargin>();
        var d = defaults.Margins;
        var page = new PageSetup(
            Measures.Twips(size?.Width?.InnerText) ?? defaults.Width,
            Measures.Twips(size?.Height?.InnerText) ?? defaults.Height,
            size?.Orient?.InnerText == "landscape" ? PageOrientation.Landscape : PageOrientation.Portrait,
            new PageMargins(
                Measures.Twips(margin?.Top?.InnerText) ?? d.Top,
                Measures.Twips(margin?.Right?.InnerText) ?? d.Right,
                Measures.Twips(margin?.Bottom?.InnerText) ?? d.Bottom,
                Measures.Twips(margin?.Left?.InnerText) ?? d.Left,
                Measures.Twips(margin?.Header?.InnerText) ?? d.Header,
                Measures.Twips(margin?.Footer?.InnerText) ?? d.Footer,
                Measures.Twips(margin?.Gutter?.InnerText) ?? d.Gutter));
        page = Register(page, new Fragment(range, range, range, range) { Properties = range, Scope = scope, Snapshot = page });
        _source.PageKey = page.Origin!.Key;
        return page;
    }

    private (string? Style, ParagraphAlignment? Alignment) ReadParagraphProperties()
    {
        string? style = null;
        ParagraphAlignment? alignment = null;
        var depth = _reader.Depth;
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return (null, null);
        }

        while (_reader.Read() && !(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element || _reader.Depth != depth + 1)
            {
                continue;
            }

            if (IsWord("pStyle"))
            {
                style = _reader.GetAttribute("val", WordNames.Main);
            }
            else if (IsWord("jc") && _reader.GetAttribute("val", WordNames.Main) is { } jc)
            {
                alignment = StyleReader.Alignment(jc);
            }
        }

        _reader.Read();
        return (style, alignment);
    }

    private RunFormat ReadRunFormat()
    {
        var format = default(RunFormat);
        var depth = _reader.Depth;
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return format;
        }

        while (_reader.Read() && !(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element || _reader.Depth != depth + 1 || _reader.NamespaceURI != WordNames.Main)
            {
                continue;
            }

            var value = _reader.GetAttribute("val", WordNames.Main);
            switch (_reader.LocalName)
            {
                case "b":
                    format = format with { Bold = IsOn(value) };
                    break;
                case "i":
                    format = format with { Italic = IsOn(value) };
                    break;
                case "u":
                    format = format with { Underline = value is not null && value != "none" };
                    break;
            }
        }

        _reader.Read();
        return format;
    }

    private static bool IsOn(string? value) => value is null or "1" or "true" or "on";

    /// <summary>Consume el elemento actual completo y devuelve su texto visible.</summary>
    private string ConsumeElement()
    {
        var depth = _reader.Depth;
        var text = new StringBuilder();
        var inText = IsText();
        if (_reader.IsEmptyElement)
        {
            text.Append(VisibleTextOfEmpty());
            _reader.Read();
            return text.ToString();
        }

        while (_reader.Read())
        {
            switch (_reader.NodeType)
            {
                case XmlNodeType.EndElement when _reader.Depth == depth:
                    _reader.Read();
                    return text.ToString();
                case XmlNodeType.EndElement when IsText():
                    inText = false;
                    break;
                case XmlNodeType.Element when IsText():
                    inText = !_reader.IsEmptyElement;
                    break;
                case XmlNodeType.Element when _reader.IsEmptyElement:
                    text.Append(VisibleTextOfEmpty());
                    break;
                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace or XmlNodeType.CDATA
                    when inText:
                    text.Append(_reader.Value);
                    break;
            }
        }

        return text.ToString();
    }

    /// <summary>Elemento de texto: <c>w:t</c> o el texto eliminado de un cambio controlado (<c>w:delText</c>), que también se muestra.</summary>
    private bool IsText() => IsWord("t") || IsWord("delText");

    private string VisibleTextOfEmpty() =>
        _reader.NamespaceURI != WordNames.Main
            ? string.Empty
            : _reader.LocalName switch
            {
                "tab" or "ptab" => "\t",
                "br" or "cr" => "\n",
                "noBreakHyphen" => "\u2011",
                _ => string.Empty,
            };

    /// <summary>
    /// Carácter del modelo para un elemento vacío de un fragmento de texto que equivale a texto: <c>w:tab</c>,
    /// <c>w:br</c> sin <c>clear</c> (salto de línea, de página <c>\f</c> o de columna <c>\v</c>), <c>w:cr</c>,
    /// guion opcional y de no separación. <c>w:lastRenderedPageBreak</c> es una pista de maquetación sin texto.
    /// Devuelve <c>null</c> si el elemento no es uno de esos.
    /// </summary>
    private string? TextMark()
    {
        if (_reader.NamespaceURI != WordNames.Main || !_reader.IsEmptyElement)
        {
            return null;
        }

        var attributes = _reader.AttributeCount;
        return _reader.LocalName switch
        {
            "tab" when attributes == 0 => "\t",
            "cr" when attributes == 0 => "\n",
            "softHyphen" when attributes == 0 => "\u00AD",
            "noBreakHyphen" when attributes == 0 => "\u2011",
            "lastRenderedPageBreak" when attributes == 0 => string.Empty,
            "br" when attributes == 0 => "\n",
            "br" when attributes == 1 => _reader.GetAttribute("type", WordNames.Main) switch
            {
                "textWrapping" => "\n",
                "page" => "\f",
                "column" => "\v",
                _ => null,
            },
            _ => null,
        };
    }
    private bool IsWord(string localName) => _reader.LocalName == localName && _reader.NamespaceURI == WordNames.Main;

    /// <summary>Índice en el texto original donde empieza el nodo actual.</summary>
    private int Position()
    {
        if (_reader.EOF || _reader.ReadState != ReadState.Interactive)
        {
            return _xml.Length;
        }

        var index = _lineStarts[_info.LineNumber - 1] + _info.LinePosition - 1;
        if (_reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
        {
            return index;
        }

        while (_xml[index] != '<')
        {
            index--;
        }

        return index;
    }

    /// <summary>Inicio de cada línea, contando saltos igual que XmlReader (\r\n, \r y \n).</summary>
    private static int[] LineStarts(string xml)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < xml.Length; i++)
        {
            var c = xml[i];
            if (c == '\r')
            {
                if (i + 1 < xml.Length && xml[i + 1] == '\n')
                {
                    i++;
                }

                starts.Add(i + 1);
            }
            else if (c == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return [.. starts];
    }
}
