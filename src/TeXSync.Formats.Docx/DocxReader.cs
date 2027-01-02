using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Lee <c>document.xml</c> en una sola pasada con <see cref="XmlReader"/> y registra, para cada nodo,
/// su rango de caracteres en el texto original. No construye un DOM del documento: la memoria es el texto
/// del XML más un registro pequeño por nodo. Los fragmentos con estructura rica (propiedades de tabla y de
/// celda, dibujos, <c>w:sectPr</c>) se interpretan sueltos con las clases tipadas del SDK de OpenXML.
/// </summary>
internal sealed partial class DocxReader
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

    /// <summary>Anchos que piden las celdas de la tabla que se está leyendo, y la columna por la que va su fila.</summary>
    private List<(int Column, int Span, PreferredWidth? Width)> _cellWidths = [];
    private int _cellColumn;

    /// <summary>Lee un encabezado o pie por nombre de parte; <c>null</c> al leer uno de ellos (no tienen secciones).</summary>
    private readonly Func<string, HeaderFooter?>? _stories;

    /// <summary>Marcas de campo complejo por clave de fragmento: <c>w:fldChar</c> y texto de <c>w:instrText</c>.</summary>
    private readonly Dictionary<int, (string? Char, string? Instruction)> _fieldMarks = [];

    /// <summary>Contenido de una nota al pie o al final por su identificador; <c>null</c> al leer otra historia.</summary>
    private Func<bool, string, (Annotation Content, DocxSource? Source)?>? _notes;

    /// <summary>Contenido de un comentario por su identificador; <c>null</c> al leer otra historia.</summary>
    private Func<string, (Annotation Content, DocxSource? Source)?>? _comments;

    /// <summary>A qué comentario responde cada uno y si está resuelto (commentsExtended.xml).</summary>
    private Func<string, (string? Parent, bool Done)>? _threads;

    /// <summary>Numeración de las notas que dan los ajustes del documento a las secciones que no dicen otra.</summary>
    private NoteNumbering _footnotes = NoteNumbering.Footnotes, _endnotes = NoteNumbering.Endnotes;

    /// <summary>Texto de una nota o de un comentario, con el autor, sus iniciales y la fecha si es un comentario.</summary>
    private sealed record Annotation(ImmutableArray<Block> Blocks, string? Author = null, string? Initials = null, string? Date = null);

    /// <summary>Nombre de cada marcador abierto por su identificador.</summary>
    private readonly Dictionary<string, string> _marks = [];

    private DocxReader(string xml, PackageIndex package, Func<string, HeaderFooter?>? stories)
    {
        _xml = xml;
        _package = package;
        _stories = stories;
        _lineStarts = LineStarts(xml);
        _reader = XmlReader.Create(new StringReader(xml), Settings);
        _info = (IXmlLineInfo)_reader;
    }

    public static Document Import(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        var index = PackageIndex.Read(zip);
        (index.Theme, index.Styles) = Shapes.ReadTheme(zip, index);
        index.ThemeFonts = StyleReader.ThemeFonts(zip, index);
        var entry = zip.GetEntry(index.MainPart) ?? throw new InvalidDataException($"Falta la parte {index.MainPart}.");
        var bytes = PackageIndex.ReadBytes(zip, entry);

        var hadBom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        string xml;
        using (var text = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            xml = text.ReadToEnd();
        }

        var resources = ImmutableDictionary.CreateBuilder<string, Resource>(StringComparer.Ordinal);
        index.AddImages(package, zip, resources);

        // Cada encabezado o pie se lee una vez aunque lo usen varias secciones.
        var stories = new Dictionary<string, HeaderFooter?>(StringComparer.Ordinal);
        HeaderFooter? Story(string part)
        {
            if (!stories.TryGetValue(part, out var story))
            {
                stories[part] = story = ReadStory(package, zip, part, resources, index);
            }

            return story;
        }

        // Las notas se leen al encontrar la primera llamada.
        var notes = new (Dictionary<string, Annotation> Contents, DocxSource? Source)?[3];
        (Annotation Content, DocxSource? Source)? Read(int kind, string type, string id)
        {
            var read = notes[kind] ??= index.PartOfType(type) is { } part ? ReadNotes(package, zip, part, resources, index) : ([], null);
            return read.Contents.TryGetValue(id, out var content) ? (content, read.Source) : null;
        }

        Dictionary<string, (string? Parent, bool Done)>? threads = null;
        var settings = ReadSettings(zip, index);
        DocxReader reader = null!;
        Document ReadMain(string main)
        {
            reader = new DocxReader(main, index, Story)
            {
                _threads = id => (threads ??= CommentThreads.Read(zip, index)).GetValueOrDefault(id),
                _notes = (atEnd, id) => Read(atEnd ? 1 : 0, atEnd ? "/endnotes" : "/footnotes", id),
                _comments = id => Read(2, "/comments", id),
                _footnotes = settings.Footnotes,
                _endnotes = settings.Endnotes,
            };
            using (reader._reader)
            {
                return reader.ReadDocument(package, hadBom);
            }
        }

        Document document;
        try
        {
            document = ReadMain(xml);
        }
        catch (XmlException) when (Namespaces.Recover(xml) is { } recovered)
        {
            // Hasta la 0.1.0-preliminar.18, unir párrafos podía dejar un prefijo sin declarar: el texto sigue entero.
            document = ReadMain(recovered);
            ((DocxSource)document.Source!).Recovered = true;
        }

        var (works, citationStyle, sourcesPart) = ReadSources(zip, index);
        var styles = StyleReader.WithLists(StyleReader.Read(zip, index), NumberingReader.Read(zip, index));
        if (document.Source is DocxSource source)
        {
            source.Lists = styles.Lists;
            source.Styles = styles;
            source.Hyphenation = settings.Hyphenation;
            source.EvenAndOddHeaders = settings.EvenAndOddHeaders;
            source.Binding = settings.Binding;
            source.TrackRevisions = settings.TrackRevisions;
            (source.Works, source.CitationStyle, source.SourcesPart) = (works, citationStyle, sourcesPart);
        }

        document = document with { Blocks = reader.MarkContents(document.Blocks, styles) };
        if (WordLines.PartOf(zip, index) is { } lines)
        {
            document = document with { Blocks = WordLines.Read(PackageIndex.ReadText(zip, PackageIndex.Entry(zip, lines)!), document.Blocks, styles) };
        }

        return document with
        {
            Styles = styles with
            {
                DefaultTabStop = settings.DefaultTabStop ?? styles.DefaultTabStop,
                AddsParagraphSpacing = settings.AddsSpacing,
                KeepsSpaceAfterPageBreak = !settings.Modern,
                TablesHangOutside = !settings.Modern,
                OnlyStretchesSpaces = !settings.Modern,
                SplitsRowsAnywhere = !settings.Modern,
                StylesLinks = true,
                KernsOnRequest = true,
                KeepsBrokenLines = settings.KeepsBrokenLines,
                FontSubstitutes = StyleReader.FontSubstitutes(zip, index),
            },
            Resources = new ResourceSet(resources.ToImmutable()),
            EvenAndOddHeaders = settings.EvenAndOddHeaders,
            Binding = settings.Binding,
            TrackRevisions = settings.TrackRevisions,
            Hyphenation = settings.Hyphenation,
            Works = works,
            CitationStyle = citationStyle,
        };
    }

    /// <summary>Lee un encabezado o pie (<c>w:hdr</c>, <c>w:ftr</c>) como bloques, con sus propias relaciones.</summary>
    private static HeaderFooter? ReadStory(byte[] package, ZipArchive zip, string part, ImmutableDictionary<string, Resource>.Builder resources, PackageIndex main)
    {
        if (PackageIndex.Entry(zip, part) is not { } entry)
        {
            return null;
        }

        var index = PackageIndex.ForPart(zip, part);
        (index.Theme, index.Styles, index.ThemeFonts) = (main.Theme, main.Styles, main.ThemeFonts);
        index.AddImages(package, zip, resources);
        var reader = new DocxReader(PackageIndex.ReadText(zip, entry), index, null);
        try
        {
            using (reader._reader)
            {
                var blocks = reader.ReadStoryBlocks(package, part);
                return new HeaderFooter(blocks) { Source = reader._source };
            }
        }
        catch (XmlException)
        {
            // Un encabezado ilegible no impide abrir el documento: se queda sin mostrar y se guarda intacto.
            return null;
        }
    }

    /// <summary>Lee las notas de <c>footnotes.xml</c> o <c>endnotes.xml</c> por identificador, sin la marca que abre cada una.</summary>
    private static (Dictionary<string, Annotation> Contents, DocxSource? Source) ReadNotes(byte[] package, ZipArchive zip, string part, ImmutableDictionary<string, Resource>.Builder resources, PackageIndex main)
    {
        var notes = new Dictionary<string, Annotation>(StringComparer.Ordinal);
        if (PackageIndex.Entry(zip, part) is not { } entry)
        {
            return (notes, null);
        }

        var index = PackageIndex.ForPart(zip, part);
        (index.Theme, index.Styles, index.ThemeFonts) = (main.Theme, main.Styles, main.ThemeFonts);
        index.AddImages(package, zip, resources);
        var reader = new DocxReader(PackageIndex.ReadText(zip, entry), index, null);
        try
        {
            using var xml = reader._reader;
            xml.MoveToContent();
            reader._source = reader.NewSource(package, false, xml.Prefix, reader.RootNamespaces(), ..0, part);
            xml.Read();
            while (!xml.EOF)
            {
                if (xml.NodeType != XmlNodeType.Element || xml.IsEmptyElement || !(reader.IsWord("footnote") || reader.IsWord("endnote") || reader.IsWord("comment")))
                {
                    xml.Read();
                    continue;
                }

                var id = reader.WordAttribute("id");
                var (author, initials, date) = (reader.WordAttribute("author"), reader.WordAttribute("initials"), reader.WordAttribute("date"));
                var depth = xml.Depth;
                xml.Read();
                var previous = reader.Position();
                var blocks = reader.ReadBlocks(depth, ref previous, body: false);
                if (id is not null)
                {
                    notes[id] = new Annotation(WithoutMark(blocks), author, initials, date);
                }
            }
        }
        catch (XmlException)
        {
            // Las notas que no se pudieron leer se quedan como elementos conservados.
        }

        return (notes, reader._source);
    }

    /// <summary>La nota sin su marca (que se calcula) ni el espacio que la sigue.</summary>
    private static ImmutableArray<Block> WithoutMark(ImmutableArray<Block> blocks)
    {
        if (blocks is not [Paragraph first, ..])
        {
            return blocks;
        }

        var at = first.Inlines.ToList().FindIndex(i => i is PreservedInline { Kind: "r:footnoteRef" or "r:endnoteRef" or "r:annotationRef" });
        if (at < 0)
        {
            return blocks;
        }

        var inlines = first.Inlines.RemoveAt(at);
        if (at < inlines.Length && inlines[at] is TextRun { Text: [' ' or '\t', ..] } next)
        {
            inlines = next.Text.Length == 1 ? inlines.RemoveAt(at) : inlines.SetItem(at, next with { Text = next.Text[1..] });
        }

        return blocks.SetItem(0, first with { Inlines = inlines });
    }

    /// <summary>
    /// Marca los párrafos que son el resultado de un índice o una bibliografía (un campo que se abre en uno y se cierra en
    /// otro) con su instrucción, y el título que los antecede.
    /// </summary>
    private ImmutableArray<Block> MarkContents(ImmutableArray<Block> blocks, StyleSheet styles)
    {
        if (_fieldMarks.Count == 0)
        {
            return blocks;
        }

        var open = new Stack<(StringBuilder Instruction, int Start, bool Result)>();
        var marked = blocks.ToBuilder();
        for (var b = 0; b < blocks.Length; b++)
        {
            if (blocks[b] is not Paragraph paragraph)
            {
                continue;
            }

            for (var i = 0; i < paragraph.Inlines.Length; i++)
            {
                if (paragraph.Inlines[i].Origin is not { } origin || !_fieldMarks.TryGetValue(origin.Key, out var mark))
                {
                    continue;
                }

                if (mark.Char == "begin")
                {
                    open.Push((new StringBuilder(), b, false));
                }

                if (mark.Instruction is not null && open.TryPeek(out var current) && !current.Result)
                {
                    current.Instruction.Append(mark.Instruction);
                }

                if (mark.Char == "separate" && open.TryPop(out var field))
                {
                    open.Push((field.Instruction, field.Start, true));
                }
                else if (mark.Char == "end" && open.TryPop(out var closed)
                    && closed.Instruction.ToString().Trim() is var instruction && FieldCode.Parse(instruction) is { Name: FieldCode.Contents or FieldCode.Bibliography or FieldCode.Index } code)
                {
                    // Si tras el cierre el párrafo sigue, no es del campo.
                    var last = paragraph.Inlines.Skip(i + 1).Any(x => x.PlainText.Length > 0 || x is Image or Equation) && b > closed.Start ? b - 1 : b;
                    if (code.Name == FieldCode.Index && last != b)
                    {
                        continue; // Al rehacerlo quedaría suelta su marca de cierre: se queda como está.
                    }

                    var first = closed.Start > 0 && blocks[closed.Start - 1] is Paragraph { StyleId: { } style } && styles.Resolve(style).Name is { } name
                        && name.Equals("TOC Heading", StringComparison.OrdinalIgnoreCase) ? closed.Start - 1 : closed.Start;
                    for (var k = first; k <= last; k++)
                    {
                        marked[k] = marked[k] with { Field = instruction };
                    }
                }
            }
        }

        return marked.ToImmutable();
    }

    /// <summary>
    /// Lee los bloques de un encabezado o pie. Su instantánea es como la del cuerpo, con la parte como principal: lo
    /// previo al primer bloque es la cabecera y lo posterior al último, la cola. Una raíz vacía (<c>&lt;w:hdr/&gt;</c>)
    /// no tiene dónde escribir bloques y se queda sin instantánea: no se edita.
    /// </summary>
    private ImmutableArray<Block> ReadStoryBlocks(byte[] package, string? part = null)
    {
        _reader.MoveToContent();
        var namespaces = RootNamespaces();
        var depth = _reader.Depth;
        if (_reader.IsEmptyElement)
        {
            return [];
        }

        var prefix = _reader.Prefix;
        _reader.Read();
        var headEnd = Position();
        _source = NewSource(package, false, prefix, namespaces, ..headEnd, part);
        var previousEnd = headEnd;
        var blocks = ReadBlocks(depth, ref previousEnd, body: false);
        foreach (var block in blocks)
        {
            _source.BlockKeys.Add(block.Origin!.Key);
        }

        _source.Tail = previousEnd..;
        return blocks;
    }

    /// <summary>Instantánea de un encabezado o pie nuevo: una raíz <c>w:hdr</c> o <c>w:ftr</c> vacía donde escribir sus bloques.</summary>
    internal static DocxSource NewStorySource(byte[] package, string part, bool footer)
    {
        var root = footer ? "ftr" : "hdr";
        var xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n<w:{root} xmlns:w=\"{WordNames.Main}\" xmlns:r=\"{OfficeNames.Relationships}\"><w:p/></w:{root}>";
        var reader = new DocxReader(xml, new PackageIndex(part), null);
        using (reader._reader)
        {
            reader.ReadStoryBlocks(package, part);
        }

        // Sin bloques originales: el párrafo vacío de la plantilla solo servía para situar la cabecera y la cola.
        var source = reader._source;
        var tail = source.Fragments[source.BlockKeys[0]].Whole.End;
        source.BlockKeys.Clear();
        source.Tail = tail..;
        return source;
    }

    /// <summary>
    /// Ajustes de <c>settings.xml</c> que cambian el aspecto: <c>w:evenAndOddHeaders</c>, la distancia entre
    /// tabulaciones predeterminadas (<c>w:defaultTabStop</c>, en puntos) y la división con guiones.
    /// </summary>
    /// <summary>Las fuentes de Word, en la parte de datos propios que las tiene; si no hay, ninguna.</summary>
    private static (ImmutableArray<Work> Works, CitationStyle Style, string? Part) ReadSources(ZipArchive zip, PackageIndex index)
    {
        foreach (var part in index.PartsOfType("/customXml"))
        {
            if (PackageIndex.Entry(zip, part) is { } entry && PackageIndex.ReadText(zip, entry) is var xml && WordSources.IsSources(xml))
            {
                var (works, style) = WordSources.Read(xml);
                return (works, style, part);
            }
        }

        return ([], CitationStyle.Apa, null);
    }

    private static (bool EvenAndOddHeaders, PageBinding Binding, double? DefaultTabStop, Hyphenation Hyphenation, bool TrackRevisions, bool AddsSpacing, bool Modern, bool KeepsBrokenLines, NoteNumbering Footnotes, NoteNumbering Endnotes) ReadSettings(ZipArchive zip, PackageIndex index)
    {
        var hyphenation = Hyphenation.Off;
        if (index.PartOfType("/settings") is not { } part || PackageIndex.Entry(zip, part) is not { } entry)
        {
            return (false, default, null, hyphenation, false, false, false, false, NoteNumbering.Footnotes, NoteNumbering.Endnotes);
        }

        var evenAndOdd = false;
        var binding = default(PageBinding);
        var track = false;
        var adds = false;
        var keeps = false;
        var modern = false; // Modo de compatibilidad 15: Word 2013 y posteriores.
        double? tab = null;
        var (footnotes, endnotes, inNotes) = (NoteNumbering.Footnotes, NoteNumbering.Endnotes, string.Empty);
        using var reader = XmlReader.Create(entry.Open(), Settings);
        try
        {
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != WordNames.Main)
                {
                    continue;
                }

                if (reader.Depth == 2 && reader.LocalName == "doNotUseHTMLParagraphAutoSpacing")
                {
                    adds = IsOn(reader.GetAttribute("val", WordNames.Main));
                }
                else if (reader.Depth == 2 && reader.LocalName == "doNotExpandShiftReturn")
                {
                    keeps = IsOn(reader.GetAttribute("val", WordNames.Main));
                }
                else if (reader.Depth == 2 && reader.LocalName == "compatSetting" && reader.GetAttribute("name", WordNames.Main) == "compatibilityMode")
                {
                    modern = Measures.Integer(reader.GetAttribute("val", WordNames.Main)) >= 15;
                }

                if (reader.Depth == 2 && inNotes == "footnotePr")
                {
                    footnotes = Notes(footnotes, reader.LocalName, reader.GetAttribute("val", WordNames.Main));
                }
                else if (reader.Depth == 2 && inNotes == "endnotePr")
                {
                    endnotes = Notes(endnotes, reader.LocalName, reader.GetAttribute("val", WordNames.Main));
                }

                if (reader.Depth != 1)
                {
                    continue;
                }

                inNotes = reader.LocalName;
                if (reader.LocalName == "evenAndOddHeaders")
                {
                    evenAndOdd = IsOn(reader.GetAttribute("val", WordNames.Main));
                }
                else if (reader.LocalName == "mirrorMargins")
                {
                    binding = binding with { Mirrored = IsOn(reader.GetAttribute("val", WordNames.Main)) };
                }
                else if (reader.LocalName == "gutterAtTop")
                {
                    binding = binding with { GutterAtTop = IsOn(reader.GetAttribute("val", WordNames.Main)) };
                }
                else if (reader.LocalName == "trackRevisions")
                {
                    track = IsOn(reader.GetAttribute("val", WordNames.Main));
                }
                else if (reader.LocalName == "defaultTabStop" && Measures.Twips(reader.GetAttribute("val", WordNames.Main))?.Points is > 0 and var points)
                {
                    tab = points;
                }
                else if (reader.LocalName == "autoHyphenation")
                {
                    hyphenation = hyphenation with { Automatic = IsOn(reader.GetAttribute("val", WordNames.Main)) };
                }
                else if (reader.LocalName == "hyphenationZone" && Measures.Twips(reader.GetAttribute("val", WordNames.Main)) is { } zone)
                {
                    hyphenation = hyphenation with { Zone = zone };
                }
                else if (reader.LocalName == "consecutiveHyphenLimit" && Measures.Integer(reader.GetAttribute("val", WordNames.Main)) is { } limit)
                {
                    hyphenation = hyphenation with { ConsecutiveLimit = (int)Math.Clamp(limit, 0, 32767) };
                }
                else if (reader.LocalName == "doNotHyphenateCaps")
                {
                    hyphenation = hyphenation with { Capitals = !IsOn(reader.GetAttribute("val", WordNames.Main)) };
                }
            }
        }
        catch (XmlException)
        {
        }

        return (evenAndOdd, binding, tab, hyphenation, track, adds, modern, keeps, footnotes, endnotes);
    }

    /// <summary>Declaraciones xmlns del elemento raíz (el lector queda sobre él).</summary>
    private StringBuilder RootNamespaces()
    {
        var namespaces = new StringBuilder();
        if (_reader.MoveToFirstAttribute())
        {
            do
            {
                if (_reader.Prefix == "xmlns" || _reader.Name == "xmlns")
                {
                    namespaces.Append(' ').Append(_reader.Name).Append("=\"")
                        .Append(Escape.Attribute(_reader.Value)).Append('"');
                }
            }
            while (_reader.MoveToNextAttribute());

            _reader.MoveToElement();
        }

        return namespaces;
    }

    private Document ReadDocument(byte[] package, bool hadBom)
    {
        _reader.MoveToContent();
        var rootNamespaces = RootNamespaces();
        string? pageColor = null;

        while (!(_reader.NodeType == XmlNodeType.Element && IsWord("body")))
        {
            pageColor = _reader.NodeType == XmlNodeType.Element && IsWord("background") && WordAttribute("color") is { Length: 6 } color ? color.ToUpperInvariant() : pageColor;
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

        // Un archivo defectuoso puede repetir w:body: se sigue leyendo, y el cierre y la nueva apertura quedan
        // como lo previo al primer bloque siguiente (se copian tal cual; la reparación al guardar los une).
        while (_reader.NodeType == XmlNodeType.EndElement && IsWord("body") && NextBody())
        {
            blocks = blocks.AddRange(ReadBlocks(bodyDepth, ref previousEnd, body: true));
        }
        foreach (var block in blocks)
        {
            _source.BlockKeys.Add(block.Origin!.Key);
        }

        var document = new Document(blocks, _source) { PageColor = pageColor };
        if (_reader.NodeType == XmlNodeType.Element && IsWord("sectPr"))
        {
            var section = ReadSection();
            var page = Register(section.Page, new Fragment(section.Range, section.Range, section.Range, section.Range)
            {
                Properties = section.Range,
                Scope = section.Scope,
                Snapshot = section.Page,
            });
            _source.PageKey = page.Origin!.Key;
            _source.LastStart = section.Start;
            _source.LastHeaders = section.Headers.Fingerprint;
            document = document with { Page = page, Headers = section.Headers, LastSectionStart = section.Start };
        }

        _source.Tail = previousEnd..;
        return document;
    }

    /// <summary>Avanza tras el cierre de w:body; si le sigue otro w:body con contenido, entra en él.</summary>
    private bool NextBody()
    {
        _reader.Read();
        while (_reader.NodeType is not (XmlNodeType.Element or XmlNodeType.EndElement or XmlNodeType.None))
        {
            _reader.Read();
        }

        if (_reader.NodeType != XmlNodeType.Element || !IsWord("body") || _reader.IsEmptyElement)
        {
            return false;
        }

        _reader.Read();
        return true;
    }

    private DocxSource NewSource(byte[] package, bool hadBom, string prefix, StringBuilder namespaces, Range head, string? part = null) =>
        new()
        {
            Package = package,
            DocumentPartName = part ?? _package.MainPart,
            Xml = _xml,
            HadBom = hadBom,
            W = prefix,
            RootNamespaces = namespaces.Append(Namespaces.InnerDeclarations(_xml)).ToString(),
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

            ReadBlock(previousEnd, Position(), null, blocks);
            previousEnd = Position();
        }

        return blocks.ToImmutable();
    }

    private void ReadBlock(int previousEnd, int start, Wrapper? wrapper, ImmutableArray<Block>.Builder blocks)
    {
        if (IsWord("p"))
        {
            blocks.Add(ReadParagraph(previousEnd, start, wrapper));
        }
        else if (IsWord("tbl"))
        {
            blocks.Add(ReadTable(previousEnd, start, wrapper));
        }
        else if (BlockWrapperKind() is { } kind)
        {
            var name = _reader.LocalName;
            if (!ReadWrapper(previousEnd, start, kind, wrapper, blocks, (p, s, w) => ReadBlock(p, s, w, blocks), out var hidden))
            {
                blocks.Add(Register(new PreservedBlock(name, hidden) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position())));
            }
        }
        else
        {
            blocks.Add(ReadPreservedBlock(previousEnd, start, wrapper));
        }
    }

    private PreservedBlock ReadPreservedBlock(int previousEnd, int start, Wrapper? wrapper)
    {
        var kind = _reader.LocalName;
        var text = ConsumeElement();
        return Register(new PreservedBlock(kind, text)
        {
            Wrapper = wrapper,
            IsMark = kind is "bookmarkStart" or "bookmarkEnd" or "proofErr" or "permStart" or "permEnd" or "commentRangeStart" or "commentRangeEnd"
                or "moveFromRangeStart" or "moveFromRangeEnd" or "moveToRangeStart" or "moveToRangeEnd",
        }, Fragment.Atomic(previousEnd, start, Position()));
    }

    private Paragraph ReadParagraph(int previousEnd, int start, Wrapper? wrapper)
    {
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return Register(new Paragraph(null, []) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position()) with { Snapshot = ParagraphSnapshot.Empty });
        }

        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        var headerEnd = openEnd;
        var previous = openEnd;
        Range? properties = null;
        string? styleId = null;
        ParagraphAlignment? alignment = null;
        var format = ParagraphFormat.None;
        ListItem? list = null;
        Section? section = null;
        Wrapper? mark = null;
        ParagraphRevision? change = null;
        var look = default(RunFormat);
        ParagraphFrame? frame = null;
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
                (_mark, _frame) = (default, null);
                (styleId, alignment, format, list, section, mark, change) = ReadParagraphProperties();
                look = _mark;
                frame = _frame;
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
        MarkFields(inlines);
        var paragraph = new Paragraph(styleId, inlines.ToImmutable()) { Alignment = alignment, Format = format, List = list, Section = section, Wrapper = wrapper, MarkRevision = mark, FormatChange = change, Mark = look, Frame = frame };
        return Register(paragraph, new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end)
        {
            Properties = properties,
            Snapshot = new ParagraphSnapshot(styleId, alignment, format, list, mark) { Change = change },
        });
    }

    /// <summary>Lee un hijo en línea de un párrafo o de un envoltorio.</summary>
    private void ReadInline(int previousEnd, int start, Wrapper? wrapper, ImmutableArray<Inline>.Builder inlines)
    {
        if (IsWord("r"))
        {
            inlines.Add(ReadRun(previousEnd, start, wrapper));
        }
        else if (IsWord("bookmarkStart") || IsWord("bookmarkEnd"))
        {
            var (end, id) = (IsWord("bookmarkEnd"), WordAttribute("id") ?? string.Empty);
            var mark = end ? _marks.GetValueOrDefault(id) : WordAttribute("name");
            ConsumeElement();
            if (mark is not null && !end)
            {
                _marks[id] = mark;
            }

            Inline marker = mark is null ? new PreservedInline(end ? "bookmarkEnd" : "bookmarkStart", string.Empty) : new Bookmark(mark, end);
            inlines.Add(Register(marker with { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position())));
        }
        else if ((IsWord("commentRangeStart") || IsWord("commentRangeEnd")) && WordAttribute("id") is { } commentId)
        {
            var isEnd = IsWord("commentRangeEnd");
            ConsumeElement();
            inlines.Add(Register(new CommentMark(commentId, isEnd) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position())));
        }
        else if (WrapperKind() is { } kind)
        {
            var name = _reader.LocalName;
            var instruction = name == "fldSimple" ? _reader.GetAttribute("instr", WordNames.Main) : null;
            var first = inlines.Count;
            if (!ReadWrapper(previousEnd, start, kind, wrapper, inlines, (p, s, w) => ReadInline(p, s, w, inlines), out var hidden))
            {
                inlines.Add(Register(new PreservedInline(name, hidden) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position())));
            }
            else if (instruction is not null)
            {
                // Lo que contiene un campo simple es su resultado.
                for (var i = first; i < inlines.Count; i++)
                {
                    inlines[i] = inlines[i] with { Field = inlines[i].Field ?? instruction.Trim() };
                }
            }
        }
        else if (_reader.NamespaceURI == OmmlToLatex.MathNamespace && _reader.LocalName is "oMath" or "oMathPara")
        {
            // Ecuación: se traduce a LaTeX; si tiene algo que aún no se traduce, se conserva como antes.
            var display = _reader.LocalName == "oMathPara";
            var scope = Namespaces.Capture(_reader);
            var text = ConsumeElement();
            var fragment = Fragment.Atomic(previousEnd, start, Position());
            Inline equation = ReadEquation(start..Position(), scope) is var (latex, numbers, side)
                ? new Equation(latex, display) { Numbers = numbers, Side = side }
                : new PreservedInline(display ? "oMathPara" : "oMath", text);
            inlines.Add(Register(equation with { Wrapper = wrapper }, fragment));
        }
        else
        {
            var name = _reader.LocalName;
            var text = ConsumeElement();
            inlines.Add(Register(new PreservedInline(name, text) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position())));
        }
    }

    /// <summary>LaTeX, números y lado de la ecuación de <paramref name="range"/>, o <c>null</c> si no se puede traducir.</summary>
    private (string Latex, ImmutableArray<EquationNumber?> Numbers, ParagraphAlignment? Side)? ReadEquation(Range range, Namespaces scope)
    {
        try
        {
            var math = XElement.Parse(scope.Inject(_source.Slice(range)), LoadOptions.PreserveWhitespace);
            var numbers = OmmlToLatex.TakeNumbers(math);
            return OmmlToLatex.Convert(math) is { } latex ? (latex, numbers, OmmlToLatex.SideOf(math)) : null;
        }
        catch (XmlException)
        {
            return null;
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

    /// <summary>Clase de envoltorio de bloques, filas o celdas del elemento actual, o <c>null</c>.</summary>
    private string? BlockWrapperKind() => _reader.NamespaceURI != WordNames.Main ? null : _reader.LocalName switch
    {
        "sdt" => Wrapper.Control,
        "customXml" => "tag",
        _ => null,
    };

    /// <summary>
    /// Lee un envoltorio: su etiqueta y propiedades (<c>w:sdtPr</c>, <c>w:smartTagPr</c>...) forman la cabecera
    /// y cada hijo de su contenido se lee con <paramref name="readChild"/>, que lo añade a <paramref name="items"/>
    /// con el envoltorio en <see cref="Node.Wrapper"/>. Devuelve <c>false</c> si no tenía contenido modelable:
    /// el llamante lo conserva entero desde <paramref name="start"/> hasta la posición actual.
    /// </summary>
    /// <param name="hidden">Texto visible que no forma parte del contenido (marcador de posición...).</param>
    private bool ReadWrapper<T>(
        int previousEnd, int start, string kind, Wrapper? outer, ImmutableArray<T>.Builder items, Action<int, int, Wrapper> readChild, out string hidden)
        where T : Node
    {
        var isControl = _reader.LocalName == "sdt";
        var target = kind != Wrapper.Link ? null
            : _reader.GetAttribute("id", OfficeNames.Relationships) is { } link && _package.Link(link) is { } address ? address + (WordAttribute("anchor") is { } fragment ? "#" + fragment : string.Empty)
            : WordAttribute("anchor") is { } anchor ? "#" + anchor : null;
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            hidden = string.Empty;
            return false;
        }

        // La clave se reserva antes de leer el contenido: sus elementos ya apuntan al envoltorio.
        var key = _source.Add(Fragment.Atomic(previousEnd, start, start));
        var revision = kind is Wrapper.Insertion or Wrapper.Deletion;
        var wrapper = new Wrapper(kind, outer) { Target = target, Author = revision ? WordAttribute("author") : null, Date = revision ? WordAttribute("date") : null };
        wrapper = wrapper with { Origin = new Origin(key, wrapper.Fingerprint) };
        var first = items.Count;
        var depth = _reader.Depth;
        _reader.Read();
        var openEnd = Position();
        var headerEnd = openEnd;
        var contentDepth = isControl ? -1 : depth;
        var text = new StringBuilder();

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

            text.Append(ConsumeElement());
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

                // Una marca sin texto que no se modela (en filas y celdas) queda en el fragmento del hermano siguiente.
                var count = items.Count;
                readChild(previous, Position(), wrapper);
                previous = items.Count != count ? Position() : previous;
            }
        }

        // Lo que quede hasta cerrar el envoltorio (el cierre de w:sdtContent, en un control) es su cola.
        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType == XmlNodeType.Element)
            {
                text.Append(ConsumeElement());
            }
            else
            {
                _reader.Read();
            }
        }

        _reader.Read();
        var end = Position();
        hidden = text.ToString();
        if (items.Count == first)
        {
            return false;
        }

        var children = ImmutableArray.CreateBuilder<int>(items.Count - first);
        for (var i = first; i < items.Count; i++)
        {
            children.Add(items[i].Origin!.Key);
        }

        _source.Fragments[key] = new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, previous..end) { Snapshot = children.MoveToImmutable() };
        return true;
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
        FormatRevision? formatChange = null;
        var text = new StringBuilder();
        List<string>? otherKinds = null;
        Range? drawing = null;
        Namespaces? drawingScope = null;
        Range? shape = null;
        Namespaces? shapeScope = null;
        Range? vml = null;
        TabAlignment? marginTab = null;
        Namespaces? vmlScope = null;
        string? fieldChar = null;
        StringBuilder? instruction = null;
        (bool AtEnd, string Id, bool Custom)? note = null;
        string? commented = null;
        FormCheckBox? checkBox = null;
        Ruby? ruby = null;
        string? symbolFont = null;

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
                formatChange = _formatChange;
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
            else if (IsWord("instrText"))
            {
                (otherKinds ??= []).Add("instrText");
                (instruction ??= new StringBuilder()).Append(_reader.IsEmptyElement ? ConsumeElement() : _reader.ReadElementContentAsString());
            }
            else if (IsWord("sym"))
            {
                // Un símbolo insertado: se ve con su fuente si va solo en su fragmento, como lo escribe Word.
                (otherKinds ??= []).Add("sym");
                (symbolFont, var symbol) = (WordAttribute("font"), WordAttribute("char"));
                ConsumeElement();
                text.Append(SymbolFonts.Symbol(symbol, symbolFont));
            }
            else if (IsWord("ruby"))
            {
                (otherKinds ??= []).Add("ruby");
                (ruby, var under, format) = ReadRuby();
                text.Append(under);
            }
            else
            {
                if ((IsWord("footnoteReference") || IsWord("endnoteReference")) && WordAttribute("id") is { } noteId)
                {
                    note = (IsWord("endnoteReference"), noteId, WordAttribute("customMarkFollows") is { } custom && IsOn(custom));
                }

                commented = IsWord("commentReference") ? WordAttribute("id") : commented;

                fieldChar = IsWord("fldChar") ? _reader.GetAttribute("fldCharType", WordNames.Main) : fieldChar;
                var isDrawing = IsWord("drawing");
                marginTab = IsWord("ptab") ? WordAttribute("alignment") switch { "right" => TabAlignment.Right, "center" => TabAlignment.Center, _ => TabAlignment.Left } : marginTab;
                var isVml = IsWord("object") || IsWord("pict");
                vmlScope = isVml ? Namespaces.Capture(_reader) : vmlScope;
                var isShape = isDrawing || (_reader.LocalName == "AlternateContent" && _reader.NamespaceURI == MarkupCompatibility);
                drawingScope = isDrawing ? Namespaces.Capture(_reader) : drawingScope;
                shapeScope = isShape && shape is null ? Namespaces.Capture(_reader) : shapeScope;
                (otherKinds ??= []).Add(_reader.LocalName);
                if (fieldChar == "begin" && IsWord("fldChar"))
                {
                    (checkBox, var chosen) = ReadFormField();
                    text.Append(chosen);
                }
                else
                {
                    text.Append(ConsumeElement());
                }

                drawing = isDrawing ? childStart..Position() : drawing;
                shape = isShape && shape is null ? childStart..Position() : shape;
                vml = isVml ? childStart..Position() : vml;
            }
        }

        var closeStart = Position();
        _reader.Read();
        var end = Position();
        var fragment = new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end)
        {
            Properties = properties,
            Snapshot = formatChange is null ? format : new RunSnapshot(format, formatChange),
        };

        if (otherKinds is null)
        {
            return Register(new TextRun(text.ToString(), format) { Wrapper = wrapper, FormatChange = formatChange }, fragment);
        }

        if (note is var (atEnd, called, marked) && otherKinds.Count == 1 && (marked || text.Length == 0) && _notes?.Invoke(atEnd, called) is ({ Blocks: var contents }, var noteSource))
        {
            var custom = marked && text.Length > 0 ? text.ToString() : null;
            if (custom is not null && contents is [Paragraph { Inlines: [TextRun opening, ..] } first, ..] && opening.Text.StartsWith(custom, StringComparison.Ordinal))
            {
                // La marca puesta a mano también abre la nota: se escribe sola.
                var inlines = first.Inlines.SetItem(0, opening with { Text = opening.Text[custom.Length..] });
                inlines = inlines[0].PlainText.Trim().Length == 0 ? inlines.RemoveAt(0) : inlines;
                inlines = inlines is [TextRun { Text: [' ', ..] } space, ..] ? inlines.SetItem(0, space with { Text = space.Text.TrimStart() }) : inlines;
                contents = contents.SetItem(0, first with { Inlines = inlines });
            }

            return Register(new Note(contents, atEnd) { Wrapper = wrapper, Mark = custom, Source = noteSource }, fragment);
        }

        if (commented is not null && otherKinds.Count == 1 && text.Length == 0 && _comments?.Invoke(commented) is ({ } said, var commentSource))
        {
            var (parent, done) = _threads?.Invoke(commented) ?? default;
            return Register(new Comment(commented, said.Blocks) { Author = said.Author, Initials = said.Initials, Date = said.Date, Source = commentSource, Wrapper = wrapper, ParentId = parent, Done = done }, fragment);
        }

        // Una imagen es un fragmento con un único w:drawing de imagen y sin texto visible.
        if (text.Length == 0 && otherKinds.Count(k => k == "drawing") == 1 && drawing is { } range
            && Drawings.Read(_source.Slice(range), drawingScope!, _package) is { } image)
        {
            var border = fragment is { Properties: { } look, Scope: { } around } && new W.RunProperties(around.Inject(_source.Slice(look))).GetFirstChild<W.Border>() is { } line ? Measures.Border(line) : (Border?)null;
            return Register(image with { Wrapper = wrapper, Format = format, Border = border }, fragment with { Inner = range, Snapshot = image, Scope = drawingScope });
        }

        // Un gráfico o un SmartArt se dibuja con lo que guardan sus partes y se escribe como estaba; se puede mover y cambiar de tamaño.
        if (text.Length == 0 && otherKinds is ["drawing"] && drawing is { } wholeRange
            && Drawings.ReadWhole(_source.Slice(wholeRange), drawingScope!, _package) is { } whole)
        {
            return Register(new PreservedInline("r:drawing", string.Empty) { Wrapper = wrapper, Format = format, Shape = whole }, fragment with { Inner = wholeRange, Snapshot = whole, Scope = drawingScope });
        }

        var drawn = shape is { } shapeRange && otherKinds.Count == 1
            ? ExtendedChartDrawings.Read(shapeScope!.Inject(_source.Slice(shapeRange)), _package) ?? ReadShape(shapeRange, shapeScope!) : null;
        var view = drawn is not null || otherKinds.Count != 1 ? null
            : vml is { } vmlRange ? VmlReader.Read(vmlScope!.Inject(_source.Slice(vmlRange)), _package, content => ReadBox(content).Blocks)
            : drawing is { } alternate && text.Length == 0 ? Drawings.ReadAlternate(_source.Slice(alternate), drawingScope!, _package) : null;
        var preserved = Register(
            // El texto de una forma es una historia aparte (sus párrafos), no texto del párrafo que la ancla.
            new PreservedInline("r:" + string.Join('+', otherKinds.Distinct()), drawn is null ? text.ToString() : string.Empty) { Wrapper = wrapper, Format = otherKinds is ["sym"] && text.Length == 1 && symbolFont is not null ? format with { Font = symbolFont } : format, Shape = drawn, View = view, MarginTab = otherKinds.Count == 1 && text.ToString() == "\t" ? marginTab : null, CheckBox = checkBox, Ruby = otherKinds.Count == 1 ? ruby : null },
            drawn is null ? fragment : fragment with { Inner = shape, Snapshot = drawn, Scope = shapeScope });
        if (fieldChar is not null || instruction is not null)
        {
            _fieldMarks[preserved.Origin!.Key] = (fieldChar, instruction?.ToString());
        }

        return preserved;
    }

    /// <summary>
    /// Marca el resultado de los campos complejos de un párrafo (entre <c>separate</c> y <c>end</c>) con la
    /// instrucción del campo, para mostrarlo calculado. Los anidados toman la del campo más interior.
    /// </summary>
    private void MarkFields(ImmutableArray<Inline>.Builder inlines)
    {
        if (_fieldMarks.Count == 0)
        {
            return;
        }

        var open = new Stack<(StringBuilder Instruction, bool Result, int At)>();
        for (var i = 0; i < inlines.Count; i++)
        {
            if (inlines[i].Origin is { } origin && _fieldMarks.TryGetValue(origin.Key, out var mark))
            {
                if (mark.Char == "begin")
                {
                    open.Push((new StringBuilder(), false, -1));
                }

                if (mark.Instruction is not null && open.TryPeek(out var current) && !current.Result)
                {
                    current.Instruction.Append(mark.Instruction);
                    if (current.At < 0)
                    {
                        open.Pop();
                        open.Push(current with { At = i });
                    }
                }

                if (mark.Char == "separate" && open.TryPop(out var field))
                {
                    open.Push(field with { Result = true });
                }
                else if (mark.Char == "end" && open.TryPop(out var closed) && !closed.Result && closed.At >= 0 && IndexEntry.Parse(closed.Instruction.ToString()) is { } entry)
                {
                    // Una entrada de índice no tiene resultado: la representa su instrucción, y sus marcas se conservan.
                    entry = entry with { Wrapper = inlines[closed.At].Wrapper };
                    inlines[closed.At] = entry with { Origin = new Origin(inlines[closed.At].Origin!.Key, entry.Fingerprint) };
                }
            }
            else if (open.TryPeek(out var field) && field.Result)
            {
                inlines[i] = inlines[i] with { Field = field.Instruction.ToString().Trim() };
            }
        }
    }

    private Block ReadTable(int previousEnd, int start, Wrapper? wrapper)
    {
        if (_reader.IsEmptyElement || _tableDepth >= MaxTableDepth)
        {
            return ReadPreservedBlock(previousEnd, start, wrapper);
        }

        var outerUnsupported = _tableUnsupported;
        _tableUnsupported = false;
        var outerWidths = (_cellWidths, _cellColumn);
        _cellWidths = [];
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
        var indent = Length.Zero;
        var tableAlignment = ParagraphAlignment.Left;
        var margins = default(CellMargins);
        var look = default(TableOptions);
        var fitsText = false;
        var isFixed = false;
        PreferredWidth? wanted = null;
        Length? spacing = null;
        FloatingPlacement? floating = null;
        var mirrored = false;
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
                margins = StyleReader.Margins(tblPr.TableCellMarginDefault);
                look = StyleReader.Look(tblPr.TableLook);
                floating = StyleReader.Floating(tblPr.TablePositionProperties);
                mirrored = tblPr.BiDiVisual is { } visual && (visual.Val is null || IsOn(visual.Val.InnerText));
                spacing = tblPr.TableCellSpacing is { } apart && apart.Type?.InnerText is null or "dxa" ? Measures.Twips(tblPr.TableCellSpacing?.Width?.InnerText) : null;
                fitsText = tblPr.TableWidth?.Type?.InnerText is null or "auto" && tblPr.TableLayout?.Type?.InnerText != "fixed";
                isFixed = tblPr.TableLayout?.Type?.InnerText == "fixed";
                wanted = WidthOf(tblPr.TableWidth?.Width?.InnerText, tblPr.TableWidth?.Type?.InnerText);
                if (tblPr.TableIndentation is { } indentation && indentation.Type?.InnerText is null or "dxa")
                {
                    indent = Measures.Twips(indentation.Width?.InnerText) ?? Length.Zero;
                }

                tableAlignment = tblPr.TableJustification?.Val?.InnerText switch
                {
                    "center" => ParagraphAlignment.Center,
                    "right" or "end" => ParagraphAlignment.Right,
                    _ => ParagraphAlignment.Left,
                };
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
            else
            {
                var count = rows.Count;
                ReadRowChild(previous, childStart, null, rows, text);
                previous = rows.Count != count ? Position() : previous;
            }
        }

        var closeStart = previous;
        _reader.Read();
        var end = Position();
        var unsupported = _tableUnsupported || properties is null;
        _tableDepth--;
        _tableUnsupported = outerUnsupported;
        var preferred = PreferredOf(_cellWidths, spacing is null or { Emu: 0 } ? columns : [], wanted, isFixed);
        (_cellWidths, _cellColumn) = outerWidths;

        if (unsupported)
        {
            return Register(new PreservedBlock("tbl", text.ToString().TrimEnd('\n')) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, end));
        }

        // Con ancho fijo mandan las celdas, sin mirar su texto: la rejilla se cambia por lo que piden.
        if (preferred is { Fixed: true } asked && asked.Columns.All(c => c is { Share: null }))
        {
            columns = [.. asked.Columns.Select(c => c!.Value.Length)];
        }

        var table = new Table(styleId, columns, borders, rows.ToImmutable()) { Preferred = preferred is null ? null : preferred with { Grid = columns }, Wrapper = wrapper, Indent = indent, Alignment = tableAlignment, Margins = margins, Look = look, FitsText = fitsText, CellSpacing = spacing, Floating = floating, RightToLeft = mirrored };
        return Register(table, new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end)
        {
            Properties = properties,
            Inner = grid,
            Scope = scope,
            Snapshot = new TableSnapshot(styleId, columns, borders),
        });
    }

    /// <summary>Un ancho de <c>w:tblW</c> o <c>w:tcW</c>: una medida o un porcentaje; <c>null</c> si es automático.</summary>
    private static PreferredWidth? WidthOf(string? width, string? type)
    {
        if (type is "auto" or "nil")
        {
            return null;
        }

        if (width?.Trim() is [.. var number, '%'])
        {
            return double.TryParse(number, System.Globalization.CultureInfo.InvariantCulture, out var percent) && percent > 0 ? new PreferredWidth(default, percent / 100) : null;
        }

        return type == "pct" ? (Measures.Integer(width) is > 0 and var fiftieths ? new PreferredWidth(default, fiftieths / 5000d) : null)
            : Measures.Twips(width) is { Emu: > 0 } length ? new PreferredWidth(length) : null;
    }

    /// <summary>
    /// Lo que pide cada columna: la mayor de sus celdas (la primera si el ancho es fijo). Una celda que abarca varias da a las que
    /// no piden nada lo que le falta.
    /// </summary>
    private static PreferredWidths? PreferredOf(List<(int Column, int Span, PreferredWidth? Width)> cells, ImmutableArray<Length> grid, PreferredWidth? table, bool isFixed)
    {
        var count = cells.Select(c => c.Column + c.Span).DefaultIfEmpty(0).Max();
        var columns = new PreferredWidth?[count];

        // La rejilla que ya cumple lo que se pide es la que calculó Word, y también cuenta con el texto.
        static bool Near(long a, long b) => Math.Abs(a - b) <= Math.Max(b / 100, 2 * Length.EmuPerPoint);
        if (grid.Length >= count && (table is { Share: null } whole ? Near(grid.Sum(g => g.Emu), whole.Length.Emu)
            : table is null && isFixed && cells.TrueForAll(c => c.Width is { Share: null } own && Near(grid.Skip(c.Column).Take(c.Span).Sum(g => g.Emu), own.Length.Emu))))
        {
            return null;
        }

        foreach (var (column, span, width) in cells.OrderBy(c => c.Span))
        {
            if (width is not { } own)
            {
                continue;
            }

            if (span == 1)
            {
                columns[column] = columns[column] is not { } known || (!isFixed && known.Share is null == own.Share is null && (own.Share ?? own.Length.Emu) > (known.Share ?? known.Length.Emu)) ? own : known;
                continue;
            }

            var inside = columns.AsSpan(column, span);
            var (free, emu, share, mixed) = (0, own.Length.Emu, own.Share, false);
            foreach (var part in inside)
            {
                free += part is null ? 1 : 0;
                mixed |= part is { } p && p.Share is null != own.Share is null;
                emu -= part?.Length.Emu ?? 0;
                share -= part?.Share ?? 0;
            }

            if (free > 0 && !mixed && (share ?? emu) > 0)
            {
                foreach (ref var part in inside)
                {
                    part ??= new PreferredWidth(new Length(share is null ? emu / free : 0), share / free);
                }
            }
        }

        return count == 0 || (isFixed && table is null && !grid.IsEmpty && columns.Contains(null)) ? null : new PreferredWidths([], [.. columns], table, isFixed);
    }

    /// <summary>Lee un hijo de tabla: una fila, un envoltorio de filas o una marca sin texto.</summary>
    private void ReadRowChild(int previousEnd, int start, Wrapper? wrapper, ImmutableArray<TableRow>.Builder rows, StringBuilder text)
    {
        if (IsWord("tr"))
        {
            rows.Add(ReadRow(previousEnd, start, text, wrapper));
            text.Append('\n');
        }
        else if (BlockWrapperKind() is { } kind)
        {
            if (!ReadWrapper(previousEnd, start, kind, wrapper, rows, (p, s, w) => ReadRowChild(p, s, w, rows, text), out var hidden))
            {
                text.Append(hidden);
                _tableUnsupported = true;
            }
        }
        else
        {
            SkipMarker(text);
        }
    }

    /// <summary>Lee un hijo de fila: una celda, un envoltorio de celdas o una marca sin texto.</summary>
    private void ReadCellChild(int previousEnd, int start, Wrapper? wrapper, ImmutableArray<TableCell>.Builder cells, StringBuilder text)
    {
        if (IsWord("tc"))
        {
            var cell = ReadCell(previousEnd, start, wrapper);
            cells.Add(cell);
            text.Append(cell.PlainText).Append('\t');
        }
        else if (BlockWrapperKind() is { } kind)
        {
            if (!ReadWrapper(previousEnd, start, kind, wrapper, cells, (p, s, w) => ReadCellChild(p, s, w, cells, text), out var hidden))
            {
                text.Append(hidden);
                _tableUnsupported = true;
            }
        }
        else
        {
            SkipMarker(text);
        }
    }

    private TableRow ReadRow(int previousEnd, int start, StringBuilder text, Wrapper? wrapper)
    {
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return Register(new TableRow([]) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position()));
        }

        var depth = _reader.Depth;
        _cellColumn = 0;
        _reader.Read();
        var openEnd = Position();
        var headerEnd = openEnd;
        var previous = openEnd;
        var cells = ImmutableArray.CreateBuilder<TableCell>();
        var minHeight = Length.Zero;
        var (repeat, whole, exact) = (false, false, false);
        var margins = default(CellMargins);
        var rowBorders = default(BorderSet);
        Range? properties = null;
        Namespaces? propertiesScope = null;

        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
                continue;
            }

            var childStart = Position();
            if (IsWord("trPr") && cells.Count == 0)
            {
                var scope = Namespaces.Capture(_reader);
                ConsumeElement();
                headerEnd = previous = Position();
                (properties, propertiesScope) = (childStart..Position(), scope);
                var trPr = new W.TableRowProperties(scope.Inject(_source.Slice(childStart..Position())));
                var height = trPr.GetFirstChild<W.TableRowHeight>();
                minHeight = Measures.Twips(height?.Val?.InnerText) is { } h && height?.HeightType?.InnerText != "auto" ? h : Length.Zero;
                exact = height?.HeightType?.InnerText == "exact";
                whole = trPr.GetFirstChild<W.CantSplit>() is { } split && split.Val?.InnerText is null or "1" or "true" or "on";
                repeat = trPr.GetFirstChild<W.TableHeader>() is { } header && header.Val?.InnerText is null or "1" or "true" or "on";
            }
            else if (IsWord("tblPrEx") && cells.Count == 0)
            {
                // Excepciones de la fila a los bordes y al aire de las celdas de su tabla.
                var scope = Namespaces.Capture(_reader);
                ConsumeElement();
                headerEnd = previous = Position();
                var exceptions = new W.TablePropertyExceptions(scope.Inject(_source.Slice(childStart..Position())));
                (margins, rowBorders) = (StyleReader.Margins(exceptions.TableCellMarginDefault), Measures.Borders(exceptions.TableBorders));
            }
            else
            {
                var count = cells.Count;
                ReadCellChild(previous, childStart, null, cells, text);
                previous = cells.Count != count ? Position() : previous;
            }
        }

        var closeStart = previous;
        _reader.Read();
        var end = Position();
        return Register(new TableRow(margins == default ? cells.ToImmutable() : [.. cells.Select(c => c with { Margins = c.Margins.Or(margins) })]) { Wrapper = wrapper, MinHeight = minHeight, RepeatHeader = repeat, FixedHeight = exact, KeepTogether = whole, Borders = rowBorders }, new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end)
        {
            Properties = properties,
            Scope = propertiesScope,
            Snapshot = (minHeight, repeat),
        });
    }

    private TableCell ReadCell(int previousEnd, int start, Wrapper? wrapper)
    {
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return Register(new TableCell([]) { Wrapper = wrapper }, Fragment.Atomic(previousEnd, start, Position()) with { Snapshot = new CellSnapshot(1, VerticalMerge.None, default) });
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
        var alignment = CellAlignment.Top;
        PreferredWidth? preferred = null;
        string? shading = null;
        var margins = default(CellMargins);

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
            preferred = WidthOf(tcPr.TableCellWidth?.Width?.InnerText, tcPr.TableCellWidth?.Type?.InnerText);
            merge = tcPr.VerticalMerge is null ? VerticalMerge.None
                : tcPr.VerticalMerge.Val?.InnerText == "restart" ? VerticalMerge.Restart : VerticalMerge.Continue;
            borders = Measures.Borders(tcPr.TableCellBorders);
            margins = StyleReader.Margins(tcPr.TableCellMargin);
            alignment = tcPr.TableCellVerticalAlignment?.Val?.InnerText switch
            {
                "center" => CellAlignment.Center,
                "bottom" => CellAlignment.Bottom,
                _ => CellAlignment.Top,
            };

            // Con color del tema, w:fill guarda el RGB ya calculado.
            shading = tcPr.Shading?.Fill?.InnerText is { Length: 6 } fill && !fill.Equals("auto", StringComparison.OrdinalIgnoreCase) ? fill : null;
        }

        _cellWidths.Add((_cellColumn, span, preferred));
        _cellColumn += span;
        var blocks = ReadBlocks(depth, ref previous, body: false);
        var closeStart = previous;
        _reader.Read();
        var end = Position();
        return Register(new TableCell(blocks, span, merge, borders) { Wrapper = wrapper, VerticalAlignment = alignment, Shading = shading, Margins = margins }, new Fragment(previousEnd..end, start..openEnd, openEnd..headerEnd, closeStart..end)
        {
            Properties = properties,
            Scope = scope,
            Snapshot = new CellSnapshot(span, merge, borders, alignment, shading),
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

    /// <summary>Borde de página de <c>w:pgBorders</c>, con la distancia de cada lado (<c>w:space</c>, en puntos).</summary>
    private static PageBorders? PageBorders(W.PageBorders? borders)
    {
        var sides = Measures.Borders(borders);
        if (borders is null || sides.IsEmpty)
        {
            return null;
        }

        static double Space(W.BorderType? side) => Measures.Integer(side?.Space?.InnerText) ?? 0;
        return new PageBorders(
            sides,
            borders.OffsetFrom?.InnerText == "page",
            Space(borders.TopBorder),
            Space(borders.RightBorder),
            Space(borders.BottomBorder),
            Space(borders.LeftBorder));
    }

    /// <summary>Lee el <c>w:sectPr</c> actual: página, encabezados y pies, y cómo empieza la sección.</summary>
    private (PageSetup Page, HeaderSet Headers, SectionStart Start, Range Range, Namespaces Scope) ReadSection()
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
                Measures.Twips(margin?.Gutter?.InnerText) ?? d.Gutter))
        {
            Borders = PageBorders(sectPr.GetFirstChild<W.PageBorders>()),
            LineNumbers = LineNumbers(sectPr.GetFirstChild<W.LineNumberType>()),
            Columns = Columns(sectPr.GetFirstChild<W.Columns>()),
            VerticalAlignment = sectPr.GetFirstChild<W.VerticalTextAlignmentOnPage>()?.Val?.InnerText switch
            {
                "center" => PageAlignment.Center,
                "both" => PageAlignment.Justify,
                "bottom" => PageAlignment.Bottom,
                _ => PageAlignment.Top,
            },
            Numbering = Numbering(sectPr.GetFirstChild<W.PageNumberType>()),
            Footnotes = Notes(_footnotes, sectPr.GetFirstChild<W.FootnoteProperties>()),
            Endnotes = Notes(_endnotes, sectPr.GetFirstChild<W.EndnoteProperties>()),
        };

        var headers = HeaderSet.Empty;
        if (_stories is not null)
        {
            foreach (var reference in sectPr.Elements<W.HeaderFooterReferenceType>())
            {
                if (reference.Id?.Value is not { } id || _package.Target(id) is not { } part || _stories(part) is not { } story)
                {
                    continue;
                }

                _source.StoryParts[id] = part;

                var footer = reference is W.FooterReference;
                headers = reference.Type?.InnerText switch
                {
                    "first" => footer ? headers with { FirstFooter = story } : headers with { FirstHeader = story },
                    "even" => footer ? headers with { EvenFooter = story } : headers with { EvenHeader = story },
                    _ => footer ? headers with { Footer = story } : headers with { Header = story },
                };
            }
        }

        if (sectPr.GetFirstChild<W.TitlePage>() is { } titlePage)
        {
            headers = headers with { TitlePage = IsOn(titlePage.Val?.InnerText) };
        }

        var kind = sectPr.GetFirstChild<W.SectionType>()?.Val?.InnerText switch
        {
            "continuous" => SectionStart.Continuous,
            "evenPage" => SectionStart.EvenPage,
            "oddPage" => SectionStart.OddPage,
            _ => SectionStart.NextPage,
        };
        return (page, headers, kind, range, scope);
    }

    /// <summary>
    /// Columnas de texto de la sección: <c>w:num</c> iguales separadas por <c>w:space</c> (0,5 in si no lo dice) o, sin
    /// <c>w:equalWidth</c>, una <c>w:col</c> con su ancho por columna. Una sola columna es <c>null</c>.
    /// </summary>
    private static TextColumns? Columns(W.Columns? element)
    {
        if (element is null)
        {
            return null;
        }

        var own = element.Elements<W.Column>().Select(c => (Width: Measures.Twips(c.Width?.InnerText), Space: Measures.Twips(c.Space?.InnerText) ?? Length.Zero)).ToList();
        var unequal = element.EqualWidth?.InnerText is { } equal && !IsOn(equal) && own.Count > 1 && own.TrueForAll(c => c.Width is not null);
        var count = unequal ? own.Count : (int)(Measures.Integer(element.ColumnCount?.InnerText) ?? 1);
        if (count < 2)
        {
            return null;
        }

        return new TextColumns(count, Measures.Twips(element.Space?.InnerText) ?? TextColumns.DefaultSpacing, element.Separator?.InnerText is { } line && IsOn(line))
        {
            Widths = unequal ? [.. own.Select(c => (c.Width!.Value, c.Space))] : [],
        };
    }

    private static NoteNumbering Notes(NoteNumbering numbering, OpenXmlElement? element) =>
        element is null ? numbering : element.ChildElements.Aggregate(numbering, (n, child) => Notes(n, child.LocalName, child.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value));

    /// <summary>Numeración de las notas con lo que dice un elemento de <c>w:footnotePr</c> o <c>w:endnotePr</c>.</summary>
    private static NoteNumbering Notes(NoteNumbering numbering, string name, string? value) => name switch
    {
        "numFmt" => numbering with { Format = NumberingReader.Format(value) },
        "numStart" when Measures.Integer(value) is >= 0 and <= 32767 and var start => numbering with { Start = (int)start },
        "numRestart" => numbering with { Restart = value switch { "eachSect" => NoteRestart.EachSection, "eachPage" => NoteRestart.EachPage, _ => NoteRestart.Continuous } },
        _ => numbering,
    };

    /// <summary>Números de página de la sección: formato, comienzo y capítulo (<c>w:chapStyle</c> es el nivel del título).</summary>
    private static PageNumbering Numbering(W.PageNumberType? element) =>
        element is null ? PageNumbering.Default : new PageNumbering(
            NumberingReader.Format(element.Format?.InnerText),
            (int?)Measures.Integer(element.Start?.InnerText),
            Measures.Integer(element.ChapterStyle?.InnerText) is { } level and >= 1 and <= 9 ? (int)level : null,
            element.ChapterSeparator?.InnerText switch
            {
                "period" => ChapterSeparator.Period,
                "colon" => ChapterSeparator.Colon,
                "emDash" => ChapterSeparator.EmDash,
                "enDash" => ChapterSeparator.EnDash,
                _ => ChapterSeparator.Hyphen,
            });

    /// <summary>
    /// Números de línea de la sección. Sin <c>w:countBy</c> no se muestran, como en Word; <c>w:start</c> cuenta
    /// desde cero (0 = empieza en 1).
    /// </summary>
    private static LineNumbering? LineNumbers(W.LineNumberType? element) =>
        element is null || Measures.Integer(element.CountBy?.InnerText) is not ({ } countBy and > 0)
            ? null
            : new LineNumbering(
                (int)countBy,
                (int)(Measures.Integer(element.Start?.InnerText) ?? 0) + 1,
                element.Restart?.InnerText switch
                {
                    "newSection" => LineNumberRestart.NewSection,
                    "continuous" => LineNumberRestart.Continuous,
                    _ => LineNumberRestart.NewPage,
                },
                Measures.Twips(element.Distance?.InnerText));

    /// <summary>Letra de la marca del último <c>w:pPr</c> leído.</summary>
    private RunFormat _mark;

    /// <summary>Marco del párrafo que se lee.</summary>
    private ParagraphFrame? _frame;

    private ParagraphFrame Frame()
    {
        static FrameAnchor Anchor(string? value, FrameAnchor other) => value switch { "text" => FrameAnchor.Text, "margin" => FrameAnchor.Margin, "page" => FrameAnchor.Page, _ => other };
        Length Of(string name) => Measures.Twips(WordAttribute(name)) ?? Length.Zero;
        var side = WordAttribute("xAlign") switch
        {
            "left" or "inside" => PositionAlignment.Start,
            "center" => PositionAlignment.Center,
            "right" or "outside" => PositionAlignment.End,
            _ => PositionAlignment.None,
        };
        return new ParagraphFrame(Measures.Twips(WordAttribute("w")), Anchor(WordAttribute("hAnchor"), FrameAnchor.Page), side, Of("x"), Anchor(WordAttribute("vAnchor"), FrameAnchor.Page), Of("y"))
        {
            VerticalAlignment = WordAttribute("yAlign") switch
            {
                "top" or "inside" => PositionAlignment.Start,
                "center" => PositionAlignment.Center,
                "bottom" or "outside" => PositionAlignment.End,
                _ => PositionAlignment.None,
            },
            Height = WordAttribute("hRule") == "auto" ? null : Measures.Twips(WordAttribute("h")),
            ExactHeight = WordAttribute("hRule") == "exact",
            HorizontalSpace = Of("hSpace"),
            VerticalSpace = Of("vSpace"),
            Beside = WordAttribute("wrap") is not ("notBeside" or "none"),
        };
    }

    private (string? Style, ParagraphAlignment? Alignment, ParagraphFormat Format, ListItem? List, Section? Section, Wrapper? Mark, ParagraphRevision? Change) ReadParagraphProperties()
    {
        ParagraphRevision? change = null;
        Wrapper? mark = null;
        var inMark = false;
        string? style = null;
        ParagraphAlignment? alignment = null;
        var format = ParagraphFormat.None;
        Section? section = null;
        var inTabs = false;
        var inNumbering = false;
        int? listId = null, listLevel = null;
        var tabs = ImmutableArray.CreateBuilder<TabStop>();
        var depth = _reader.Depth;
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return (null, null, format, null, null, null, null);
        }

        _reader.Read();
        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.EOF)
            {
                throw new InvalidDataException("El documento termina dentro de w:pPr.");
            }

            if (_reader.NodeType == XmlNodeType.Element && _reader.Depth == depth + 2 && inTabs && IsWord("tab")
                && StyleReader.Tab(WordAttribute("val"), WordAttribute("pos"), WordAttribute("leader")) is { } tab)
            {
                tabs.Add(tab);
            }

            if (_reader.NodeType == XmlNodeType.Element && _reader.Depth == depth + 2 && inMark && (IsWord("ins") || IsWord("del")))
            {
                // El final de párrafo insertado o eliminado con control de cambios.
                mark = new Wrapper(IsWord("ins") ? Wrapper.Insertion : Wrapper.Deletion) { Author = WordAttribute("author"), Date = WordAttribute("date") };
            }

            if (_reader.NodeType == XmlNodeType.Element && _reader.Depth == depth + 2 && inMark)
            {
                if (IsWord("sz") && Measures.Integer(WordAttribute("val")) is { } half and > 0)
                {
                    _mark = _mark with { Size = half / 2.0 };
                }
                else if (IsWord("vanish"))
                {
                    _mark = _mark with { Hidden = IsOn(WordAttribute("val")) };
                }
                else if (IsWord("rFonts") && (WordAttribute("ascii") ?? WordAttribute("hAnsi")) is { Length: > 0 } family)
                {
                    _mark = _mark with { Font = family };
                }
            }

            if (_reader.NodeType == XmlNodeType.Element && _reader.Depth == depth + 2 && inNumbering)
            {
                if (IsWord("numId") && Measures.Integer(WordAttribute("val")) is { } id)
                {
                    listId = (int)id;
                }
                else if (IsWord("ilvl") && Measures.Integer(WordAttribute("val")) is { } level)
                {
                    listLevel = (int)level;
                }
            }

            if (_reader.NodeType == XmlNodeType.Element && _reader.Depth == depth + 1)
            {
                inTabs = IsWord("tabs");
                inNumbering = IsWord("numPr");
                inMark = IsWord("rPr");
                if (IsWord("pPrChange") && !_reader.IsEmptyElement)
                {
                    // El formato de antes de un cambio controlado: un w:pPr dentro, que se lee igual que este.
                    var (author, date, changeDepth) = (WordAttribute("author"), WordAttribute("date"), _reader.Depth);
                    _reader.Read();
                    while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == changeDepth))
                    {
                        if (_reader.NodeType == XmlNodeType.Element && IsWord("pPr"))
                        {
                            var old = ReadParagraphProperties();
                            change = new ParagraphRevision(old.Style, old.Alignment, old.Format, old.List) { Author = author, Date = date };
                            continue;
                        }

                        _reader.Read();
                    }
                }

                if (IsWord("sectPr") && section is null)
                {
                    // El salto de sección de este párrafo: lee el elemento entero y deja el lector tras él.
                    var read = ReadSection();
                    section = Register(new Section(read.Page, read.Headers, read.Start), new Fragment(read.Range, read.Range, read.Range, read.Range)
                    {
                        Properties = read.Range,
                        Scope = read.Scope,
                        Snapshot = read.Page,
                    });
                    continue;
                }

                if (IsWord("pBdr"))
                {
                    // Los bordes se leen enteros con el SDK, como un fragmento suelto, y el lector queda tras ellos.
                    format = format with { Borders = Measures.Borders(new W.ParagraphBorders(_reader.ReadOuterXml())) };
                    continue;
                }

                if (IsWord("pStyle"))
                {
                    style = _reader.GetAttribute("val", WordNames.Main);
                }
                else if (IsWord("shd"))
                {
                    format = format with { Shading = Measures.Shading(WordAttribute("fill")) };
                }
                else if (IsWord("jc") && _reader.GetAttribute("val", WordNames.Main) is { } jc)
                {
                    alignment = StyleReader.Alignment(jc);
                }
                else if (IsWord("spacing"))
                {
                    var (before, after, line, exact, minimum) = StyleReader.Spacing(WordAttribute("before"), WordAttribute("after"), WordAttribute("line"), WordAttribute("lineRule"), WordAttribute("beforeAutospacing"), WordAttribute("afterAutospacing"));
                    format = format with { SpaceBefore = before, SpaceAfter = after, LineSpacing = line, ExactLineHeight = exact, MinimumLineHeight = minimum };
                }
                else if (IsWord("contextualSpacing"))
                {
                    format = format with { ContextualSpacing = IsOn(WordAttribute("val")) };
                }
                else if (IsWord("framePr") && WordAttribute("dropCap") is "drop" or "margin")
                {
                    format = format with { DropCap = new DropCap((int)Math.Clamp(Measures.Integer(WordAttribute("lines")) ?? 1, 1, 10), WordAttribute("dropCap") == "margin") };
                }
                else if (IsWord("framePr"))
                {
                    _frame = Frame();
                }
                else if (IsWord("keepNext"))
                {
                    format = format with { KeepWithNext = IsOn(WordAttribute("val")) };
                }
                else if (IsWord("keepLines"))
                {
                    format = format with { KeepLinesTogether = IsOn(WordAttribute("val")) };
                }
                else if (IsWord("widowControl"))
                {
                    format = format with { WidowControl = IsOn(WordAttribute("val")) };
                }
                else if (IsWord("pageBreakBefore"))
                {
                    format = format with { PageBreakBefore = IsOn(WordAttribute("val")) };
                }
                else if (IsWord("suppressLineNumbers"))
                {
                    format = format with { SuppressLineNumbers = IsOn(WordAttribute("val")) };
                }
                else if (IsWord("bidi"))
                {
                    format = format with { RightToLeft = IsOn(WordAttribute("val")) };
                }
                else if (IsWord("suppressAutoHyphens"))
                {
                    format = format with { SuppressHyphenation = IsOn(WordAttribute("val")) };
                }
                else if (IsWord("ind"))
                {
                    var (left, right, first) = StyleReader.Indent(
                        WordAttribute("left") ?? WordAttribute("start"), WordAttribute("right") ?? WordAttribute("end"), WordAttribute("firstLine"), WordAttribute("hanging"));
                    format = format with { LeftIndent = left, RightIndent = right, FirstLineIndent = first };
                }
            }

            _reader.Read();
        }

        _reader.Read();
        ListItem? list = listId is { } numbered ? new ListItem(numbered, Math.Clamp(listLevel ?? 0, 0, 8)) : null;
        return (style, alignment, tabs.Count > 0 ? format with { Tabs = tabs.ToImmutable() } : format, list, section, mark, change);
    }

    private string? WordAttribute(string localName) => _reader.GetAttribute(localName, WordNames.Main);

    /// <summary>El cambio de formato controlado (<c>w:rPrChange</c>) del último <c>w:rPr</c> leído, o <c>null</c>.</summary>
    private FormatRevision? _formatChange;

    private RunFormat ReadRunFormat()
    {
        var format = default(RunFormat);
        FormatRevision? change = null;
        _formatChange = null;
        var depth = _reader.Depth;
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return format;
        }

        string? highlight = null, shading = null;
        List<XElement>? effects = null;
        var (complex, script) = (false, default(ComplexScript));

        while (_reader.Read() && !(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType == XmlNodeType.Element && _reader.Depth == depth + 1 && _reader.NamespaceURI == CommentThreads.W14
                && _reader.LocalName is "textOutline" or "textFill" or "shadow" or "reflection" or "glow" or "props3d")
            {
                // Los efectos de texto de Word 2010 (WordArt): contorno, relleno degradado, sombra, reflejo, iluminado y bisel.
                using var effect = _reader.ReadSubtree();
                if (TextPaints.FromWord(XElement.Load(effect)) is { } read)
                {
                    (effects ??= []).Add(read);
                }

                continue;
            }

            if (_reader.NodeType != XmlNodeType.Element || _reader.Depth != depth + 1 || _reader.NamespaceURI != WordNames.Main)
            {
                continue;
            }

            var value = _reader.GetAttribute("val", WordNames.Main);
            switch (_reader.LocalName)
            {
                case "b":
                    format = format with { Bold = IsOn(value), Off = IsOn(value) ? format.Off & ~RunToggles.Bold : format.Off | RunToggles.Bold };
                    break;
                case "i":
                    format = format with { Italic = IsOn(value), Off = IsOn(value) ? format.Off & ~RunToggles.Italic : format.Off | RunToggles.Italic };
                    break;
                case "u":
                    format = format with { Underline = value is not null && value != "none", UnderlineKind = Measures.UnderlineKind(value), Off = value == "none" ? format.Off | RunToggles.Underline : format.Off };
                    break;
                case "vanish":
                    format = format with { Hidden = IsOn(value) };
                    break;
                case "rStyle":
                    format = format with { Style = value };
                    break;
                case "caps":
                    format = format with { AllCaps = IsOn(value), Off = IsOn(value) ? format.Off & ~RunToggles.AllCaps : format.Off | RunToggles.AllCaps };
                    break;
                case "rFonts":
                    // Un tipo de letra del tema (asciiTheme...) manda sobre el explícito.
                    var themed = _reader.GetAttribute("asciiTheme", WordNames.Main) ?? _reader.GetAttribute("hAnsiTheme", WordNames.Main);
                    var font = _reader.GetAttribute("ascii", WordNames.Main) ?? _reader.GetAttribute("hAnsi", WordNames.Main);
                    format = format with { Font = themed is null ? font : themed.StartsWith("major", StringComparison.Ordinal) ? _package.ThemeFonts.Major : _package.ThemeFonts.Minor };
                    script = script with { Font = _reader.GetAttribute("cstheme", WordNames.Main) is not null ? null : _reader.GetAttribute("cs", WordNames.Main) };
                    break;
                case "rtl":
                case "cs":
                    complex |= IsOn(value);
                    break;
                case "bCs":
                    script = script with { Bold = IsOn(value) };
                    break;
                case "iCs":
                    script = script with { Italic = IsOn(value) };
                    break;
                case "szCs":
                    script = script with { Size = Measures.HalfPoints(value) };
                    break;
                case "sz" when Measures.Integer(value) is { } halfPoints and > 0:
                    format = format with { Size = halfPoints / 2d };
                    break;
                case "color":
                    // Con color del tema, w:val guarda el RGB ya calculado.
                    format = format with { Color = value is null || value.Equals("auto", StringComparison.OrdinalIgnoreCase) ? null : value };
                    break;
                case "strike":
                    format = format with { Strike = IsOn(value), Off = IsOn(value) ? format.Off & ~RunToggles.Strike : format.Off | RunToggles.Strike };
                    break;
                case "smallCaps":
                    format = format with { SmallCaps = IsOn(value), Off = IsOn(value) ? format.Off & ~RunToggles.SmallCaps : format.Off | RunToggles.SmallCaps };
                    break;
                case "dstrike":
                    format = format with { DoubleStrike = IsOn(value) };
                    break;
                case "vertAlign":
                    format = format with
                    {
                        Script = value switch
                        {
                            "superscript" => ScriptPosition.Superscript,
                            "subscript" => ScriptPosition.Subscript,
                            _ => ScriptPosition.Normal,
                        },
                    };
                    break;
                case "spacing":
                    format = format with { LetterSpacing = Measures.Twips(value)?.Points };
                    break;
                case "w":
                    format = format with { LetterScale = Measures.LetterScale(value) };
                    break;
                case "position":
                    format = format with { Raise = Measures.HalfPoints(value) };
                    break;
                case "kern":
                    format = format with { KernFrom = Measures.HalfPoints(value) };
                    break;
                case "highlight":
                    highlight = Highlights.ToRgb(value);
                    break;
                case "shd":
                    var fill = _reader.GetAttribute("fill", WordNames.Main);
                    shading = fill is null || fill.Equals("auto", StringComparison.OrdinalIgnoreCase) ? null : fill;
                    break;
                case "rPrChange":
                    var (author, date) = (WordAttribute("author"), WordAttribute("date"));
                    var previous = default(RunFormat);
                    if (!_reader.IsEmptyElement)
                    {
                        var changeDepth = _reader.Depth;
                        while (_reader.Read() && !(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == changeDepth))
                        {
                            if (_reader.NodeType == XmlNodeType.Element && IsWord("rPr"))
                            {
                                // Lee el formato de antes y queda tras él, dentro de w:rPrChange: el bucle de fuera sigue desde ahí.
                                previous = ReadRunFormat();
                                break;
                            }
                        }
                    }

                    change = new FormatRevision(previous) { Author = author, Date = date };
                    break;
            }
        }

        _reader.Read();
        _formatChange = change;

        if (effects is not null && TextPaints.Read(TextPaints.Gather(effects), new DrawingReader(_package.Theme, (_, _) => null, (_, shape) => shape, styles: _package.Styles), format.Color) is { } paint)
        {
            format = paint.On(format);
        }

        // El resaltado se ve por encima del sombreado; sin él, el sombreado del texto hace de resaltado.
        return (complex ? script.Apply(format) : format) with { Highlight = highlight ?? shading };
    }

    private static bool IsOn(string? value) => value is null or "1" or "true" or "on";

    private const string MarkupCompatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private const string WordDrawing = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";

    /// <summary>
    /// Lee la forma, el cuadro de texto o el grupo de formas de un fragmento, con los párrafos de dentro leídos
    /// con este mismo lector. Devuelve <c>null</c> si es otra cosa.
    /// </summary>
    private Shape? ReadShape(Range range, Namespaces scope) =>
        Shapes.Read(scope.Inject(_source.Slice(range)), _package.Theme, ReadBox, _package.Picture, _package.Styles);

    /// <summary>Los párrafos de un cuadro de texto (<c>w:txbxContent</c>) y la instantánea con la que se reescriben.</summary>
    private (ImmutableArray<Block> Blocks, DocxSource? Story) ReadBox(string content)
    {
        var nested = new DocxReader(content, _package, null);
        using (nested._reader)
        {
            var blocks = nested.ReadStoryBlocks(_source.Package);
            return (blocks, nested._source);
        }
    }

    /// <summary>
    /// Consume el elemento actual completo y devuelve su texto visible. De un <c>mc:AlternateContent</c> solo
    /// cuenta la primera opción (la alternativa repite el mismo contenido en otro formato) y los párrafos
    /// anidados, como los de un cuadro de texto, van en líneas separadas.
    /// </summary>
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

        var skipping = -1;
        var paragraphs = 0;
        while (_reader.Read())
        {
            if (skipping >= 0)
            {
                if (_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == skipping)
                {
                    skipping = -1;
                }

                continue;
            }

            switch (_reader.NodeType)
            {
                case XmlNodeType.EndElement when _reader.Depth == depth:
                    _reader.Read();
                    return text.ToString();
                case XmlNodeType.Element when _reader.LocalName == "Fallback" && _reader.NamespaceURI == MarkupCompatibility:
                    skipping = _reader.IsEmptyElement ? -1 : _reader.Depth;
                    break;
                case XmlNodeType.Element when IsWord("p"):
                    text.Append(paragraphs++ > 0 ? "\n" : string.Empty);
                    break;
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
