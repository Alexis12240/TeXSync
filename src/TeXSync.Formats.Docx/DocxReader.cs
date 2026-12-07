using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Xml;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Lee <c>document.xml</c> en una sola pasada con <see cref="XmlReader"/> y registra, para cada nodo,
/// su rango de caracteres en el texto original. No construye un DOM: la memoria es el texto del XML
/// más un registro pequeño por nodo.
/// </summary>
internal sealed class DocxReader
{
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
    private DocxSource _source = null!;

    private DocxReader(string xml)
    {
        _xml = xml;
        _lineStarts = LineStarts(xml);
        _reader = XmlReader.Create(new StringReader(xml), Settings);
        _info = (IXmlLineInfo)_reader;
    }

    public static Document Import(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        var partName = FindMainPart(zip);
        var entry = zip.GetEntry(partName) ?? throw new InvalidDataException($"Falta la parte {partName}.");

        byte[] bytes;
        using (var stream = entry.Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }

        var hadBom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        string xml;
        using (var text = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            xml = text.ReadToEnd();
        }

        var reader = new DocxReader(xml);
        using (reader._reader)
        {
            return reader.ReadDocument(package, partName, hadBom);
        }
    }

    private Document ReadDocument(byte[] package, string partName, bool hadBom)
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

        while (!(_reader.NodeType == XmlNodeType.Element && _reader.LocalName == "body" && _reader.NamespaceURI == WordNames.Main))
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
            _source = NewSource(package, partName, hadBom, prefix, rootNamespaces, ..^0, ^0..);
            return new Document([], _source);
        }

        _reader.Read();
        var headEnd = Position();
        var blocks = ImmutableArray.CreateBuilder<Block>();
        var pendingBlocks = new List<(Block Block, Fragment Fragment)>();
        var previousEnd = headEnd;

        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == bodyDepth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            if (IsWord("sectPr"))
            {
                break; // El sectPr final del cuerpo pertenece a la cola.
            }

            var start = Position();
            (Block block, Fragment fragment) = IsWord("p")
                ? ReadParagraph(previousEnd, start)
                : ReadPreservedBlock(previousEnd);
            pendingBlocks.Add((block, fragment));
            previousEnd = fragment.Whole.End.Value;
        }

        _source = NewSource(package, partName, hadBom, prefix, rootNamespaces, ..headEnd, previousEnd..);
        foreach (var (block, fragment) in pendingBlocks)
        {
            var key = _source.Add(fragment);
            _source.BlockKeys.Add(key);
            blocks.Add(block with { Origin = new Origin(key, block.Fingerprint) });
        }

        // Las claves de los nodos en línea se asignan al registrar el párrafo.
        return new Document(RegisterInlines(blocks.ToImmutable()), _source);
    }

    private readonly List<List<(Inline Inline, Fragment Fragment)>> _paragraphInlines = [];

    private ImmutableArray<Block> RegisterInlines(ImmutableArray<Block> blocks)
    {
        var result = ImmutableArray.CreateBuilder<Block>(blocks.Length);
        var paragraphIndex = 0;
        foreach (var block in blocks)
        {
            if (block is not Paragraph paragraph)
            {
                result.Add(block);
                continue;
            }

            var pending = _paragraphInlines[paragraphIndex++];
            var inlines = ImmutableArray.CreateBuilder<Inline>(pending.Count);
            foreach (var (inline, fragment) in pending)
            {
                var key = _source.Add(fragment);
                inlines.Add(inline with { Origin = new Origin(key, inline.Fingerprint) });
            }

            // El contenido modelado no cambia, así que la huella del párrafo se conserva.
            result.Add(paragraph with { Inlines = inlines.MoveToImmutable() });
        }

        return result.MoveToImmutable();
    }

    private DocxSource NewSource(
        byte[] package, string partName, bool hadBom, string prefix, StringBuilder namespaces, Range head, Range tail) =>
        new()
        {
            Package = package,
            DocumentPartName = partName,
            Xml = _xml,
            HadBom = hadBom,
            W = prefix,
            RootNamespaces = namespaces.ToString(),
            Head = head,
            Tail = tail,
        };

    private (Block, Fragment) ReadPreservedBlock(int previousEnd)
    {
        var start = Position();
        var kind = _reader.LocalName;
        var text = ConsumeElement();
        var end = Position();
        return (new PreservedBlock(kind, text), new Fragment(previousEnd..end, start..end, null, end..end));
    }

    private (Block, Fragment) ReadParagraph(int previousEnd, int start)
    {
        var inlines = new List<(Inline, Fragment)>();
        _paragraphInlines.Add(inlines);

        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            var emptyEnd = Position();
            return (new Paragraph(null, []), new Fragment(previousEnd..emptyEnd, start..emptyEnd, null, emptyEnd..emptyEnd));
        }

        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        var previous = openEnd;
        Range? properties = null;
        string? styleId = null;

        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            var childStart = Position();
            if (IsWord("pPr"))
            {
                styleId = ReadParagraphStyle();
                properties = childStart..Position();
            }
            else if (IsWord("r"))
            {
                inlines.Add(ReadRun(previous, childStart));
            }
            else
            {
                var kind = _reader.LocalName;
                var text = ConsumeElement();
                var end = Position();
                inlines.Add((new PreservedInline(kind, text), new Fragment(previous..end, childStart..end, null, end..end)));
            }

            previous = Position();
        }

        var closeStart = previous;
        _reader.Read();
        var paragraphEnd = Position();
        var paragraph = new Paragraph(styleId, [.. inlines.Select(i => i.Item1)]);
        return (paragraph, new Fragment(previousEnd..paragraphEnd, start..openEnd, properties, closeStart..paragraphEnd, styleId));
    }

    private (Inline, Fragment) ReadRun(int previousEnd, int start)
    {
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            var emptyEnd = Position();
            return (new TextRun(string.Empty), new Fragment(previousEnd..emptyEnd, start..emptyEnd, null, emptyEnd..emptyEnd));
        }

        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        Range? properties = null;
        var format = default(RunFormat);
        var text = new StringBuilder();
        List<string>? otherKinds = null;

        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            var childStart = Position();
            if (IsWord("rPr"))
            {
                format = ReadRunFormat();
                properties = childStart..Position();
            }
            else if (IsWord("t"))
            {
                text.Append(ConsumeElement());
            }
            else
            {
                (otherKinds ??= []).Add(_reader.LocalName);
                text.Append(ConsumeElement());
            }
        }

        var closeStart = Position();
        _reader.Read();
        var end = Position();
        Inline inline = otherKinds is null
            ? new TextRun(text.ToString(), format)
            : new PreservedInline("r:" + string.Join('+', otherKinds.Distinct()), text.ToString());
        return (inline, new Fragment(previousEnd..end, start..openEnd, properties, closeStart..end, Format: format));
    }

    private string? ReadParagraphStyle()
    {
        string? style = null;
        var depth = _reader.Depth;
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return null;
        }

        while (_reader.Read() && !(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType == XmlNodeType.Element && _reader.Depth == depth + 1 && IsWord("pStyle"))
            {
                style = _reader.GetAttribute("val", WordNames.Main);
            }
        }

        _reader.Read();
        return style;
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
        var inText = IsWord("t");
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
                case XmlNodeType.EndElement when IsWord("t"):
                    inText = false;
                    break;
                case XmlNodeType.Element when IsWord("t"):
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

    private string VisibleTextOfEmpty() =>
        _reader.NamespaceURI != WordNames.Main
            ? string.Empty
            : _reader.LocalName switch
            {
                "tab" or "ptab" => "\t",
                "br" or "cr" => "\n",
                "noBreakHyphen" => "‑",
                _ => string.Empty,
            };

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

    private static string FindMainPart(ZipArchive zip)
    {
        var rels = zip.GetEntry("_rels/.rels") ?? throw new InvalidDataException("No es un paquete Office: falta _rels/.rels.");
        using var stream = rels.Open();
        using var reader = XmlReader.Create(stream, Settings);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship")
            {
                var type = reader.GetAttribute("Type");
                if (type is WordNames.OfficeDocumentRelationship or WordNames.StrictOfficeDocumentRelationship)
                {
                    var target = reader.GetAttribute("Target") ?? throw new InvalidDataException("Relación sin destino.");
                    return Uri.UnescapeDataString(target.TrimStart('/'));
                }
            }
        }

        throw new InvalidDataException("El paquete no tiene documento principal.");
    }
}
