using System.Globalization;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Escribe un documento sobre el paquete del que vino. Cada nodo sin cambios se copia byte a byte
/// desde el XML original; solo los nodos editados se generan, conservando sus atributos y propiedades.
/// Dentro de un nodo editado, solo se reescriben las propiedades modeladas que cambiaron.
/// El resto de partes del paquete (estilos, imágenes, encabezados...) se copian sin tocar.
/// </summary>
internal sealed partial class DocxWriter
{
    private static readonly XNamespace Ns = WordNames.Main;
    private const string MarkupCompatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private readonly DocxSource _source;
    private readonly TextWriter _out;

    /// <summary>
    /// Claves de fragmentos ya escritos. Al partir un párrafo o un fragmento de texto, las dos mitades heredan
    /// el mismo origen (y con él estilo y propiedades no modeladas); la segunda aparición se escribe como copia:
    /// etiqueta nueva y sin lo previo al elemento, para no duplicar marcadores ni identificadores (paraId).
    /// </summary>
    private readonly HashSet<int> _written = [];

    /// <summary>Último <c>w:id</c> asignado a una copia; empieza en el mayor del documento original.</summary>
    private long? _nextId;

    /// <summary>Último <c>wp:docPr/@id</c> asignado a una imagen insertada.</summary>
    private long? _nextDrawingId;

    private NewParts _media = null!;
    private ResourceSet _resources = ResourceSet.Empty;

    private DocxWriter(DocxSource source, TextWriter output)
    {
        _source = source;
        _out = output;
    }

    public static void Export(Document document, Stream output)
    {
        var fontFiles = WordFonts.Write(document.Resources);
        var isConverted = document.Source is not DocxSource;
        if (document.Source is not DocxSource source)
        {
            // De otro formato: su contenido pasa a un documento nuevo de Word, con el aspecto de sus estilos.
            document = DocxReader.Import(BlankPackage.Create(document.Page ?? PageSetup.Default, document.Styles.DefaultParagraph.Language ?? "es-ES", document.Styles)).Receive(ChaptersBelow(DisplayEquations.Apart(document)));
            source = (DocxSource)document.Source!;
        }

        if (IsUntouched(document, source) && !Stories.AnyChanged(document))
        {
            output.Write(source.Package);
            return;
        }

        using var input = new ZipArchive(new MemoryStream(source.Package, writable: false), ZipArchiveMode.Read);
        var entries = new HashSet<string>(input.Entries.Select(e => e.FullName), StringComparer.Ordinal);
        var media = NewParts.Read(input, source.DocumentPartName, entries);
        var stories = Stories.Prepare(document, source, input, media, entries);
        var xml = new StringWriter(new StringBuilder(source.Xml.Length + 1024), CultureInfo.InvariantCulture);
        var shared = new Shared(source, input) { IsConverted = isConverted };
        var body = new DocxWriter(source, xml) { _media = media, _resources = document.Resources, _storyIds = stories.Ids, _shared = shared };
        body.WriteDocument(document);
        var main = DocxRepair.Text(source.DocumentPartName, xml.ToString());
        var drawings = body._nextDrawingId ?? body.DocPrIds().DefaultIfEmpty(0).Max();
        var written = WriteNotes(document, source, main, input, media, entries, shared, ref drawings);
        written.AddRange(stories.Write(document, drawings, shared));
        var (threadsPart, threadsXml) = Threads(document, input, media, main, written, shared);
        var lists = NumberingWriter.Added(document, source);
        var stylesChanged = source.Styles is { } loaded && StylesChanged(loaded, document.Styles);
        var styles = shared.LinkStyleUsed || stylesChanged ? PackageIndex.Read(input).PartOfType("/styles") : null;
        var numbering = PackageIndex.Read(input).PartOfType("/numbering") is { } part && PackageIndex.Entry(input, part) is not null ? part : null;
        var settingsChanged = SettingsChanged(document, source);
        var settings = settingsChanged ? PackageIndex.Read(input).PartOfType("/settings") : null;
        if (settingsChanged && (settings is null || PackageIndex.Entry(input, settings) is null))
        {
            // Sin settings.xml, se crea con solo esos ajustes.
            var empty = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:settings xmlns:w=\"{WordNames.Main}\"/>";
            media.AddPart(SettingsRelationship, "settings.xml", SettingsContentType, Encoding.UTF8.GetBytes(Settings(empty, document)));
            settings = null;
        }
        if (lists.Count > 0 && numbering is null)
        {
            media.AddPart(NumberingWriter.Relationship, "numbering.xml", NumberingWriter.ContentType, Encoding.UTF8.GetBytes(NumberingWriter.Write(null, lists)));
        }

        // Las fuentes: se reescribe su parte o, si no la había, se crea con sus propiedades, como hace Word.
        var sourcesChanged = SourcesChanged(document, source);
        var sourcesPart = sourcesChanged && source.SourcesPart is { } own && PackageIndex.Entry(input, own) is not null ? own : null;
        NewParts? sourcesProperties = null;
        if (sourcesChanged && sourcesPart is null && !document.Works.IsEmpty)
        {
            var (_, item) = media.AddPart(WordSources.Relationship, "sources.xml", "application/xml", Encoding.UTF8.GetBytes(WordSources.Write(document.Works, document.CitationStyle, null)));
            sourcesProperties = NewParts.Read(input, item, entries);
            sourcesProperties.AddPart(WordSources.PropertiesRelationship, "sourcesProps.xml", WordSources.PropertiesContentType, Encoding.UTF8.GetBytes(WordSources.Properties(item)));
        }

        if (fontFiles is { } fonts && PackageIndex.Read(input).PartOfType("/fontTable") is null)
        {
            media.AddPart(WordFonts.Relationship, "fontTable.xml", WordFonts.ContentType, fonts.Table, fonts.Files);
        }

        var lines = WordLines.Write(document);
        var linesPart = WordLines.PartOf(input, PackageIndex.Read(input));
        if (lines is not null && linesPart is null)
        {
            media.AddPart(WordSources.Relationship, "lines.xml", "application/xml", lines);
        }

        // Partes nuevas del documento y de cada encabezado o pie reescrito, con sus relaciones.
        var allMedia = new List<NewParts> { media };
        if (sourcesProperties is not null)
        {
            allMedia.Add(sourcesProperties);
        }

        allMedia.AddRange(written.Select(w => w.Media));
        var pending = allMedia.Where(m => !m.IsEmpty).ToList();
        var charts = EditedDrawings(input, shared);

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var entry in input.Entries)
        {
            var copy = zip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            copy.LastWriteTime = entry.LastWriteTime;
            using var target = copy.Open();
            var relationships = pending.FirstOrDefault(m => entry.FullName.Equals(m.RelationshipsPart, StringComparison.OrdinalIgnoreCase));
            if (entry.FullName == source.DocumentPartName)
            {
                using var writer = new StreamWriter(target, new UTF8Encoding(source.HadBom), bufferSize: 1 << 16);
                writer.Write(main);
            }
            else if (written.FindIndex(w => w.Part == entry.FullName) is var story and >= 0)
            {
                WriteText(target, written[story].Xml);
            }
            else if (lists.Count > 0 && entry.FullName == numbering)
            {
                WriteText(target, NumberingWriter.Write(PackageIndex.ReadText(input, entry), lists));
            }
            else if (entry.FullName == styles)
            {
                var text = PackageIndex.ReadText(input, entry);
                text = shared.LinkStyleUsed ? AddLinkStyle(text, entries.Any(e => e.Contains("/theme/", StringComparison.Ordinal))) : text;
                WriteText(target, stylesChanged ? WriteStyles(text, source.Styles!, document.Styles) : text);
            }
            else if (entry.FullName == sourcesPart)
            {
                WriteText(target, WordSources.Write(document.Works, document.CitationStyle, PackageIndex.ReadText(input, entry)));
            }
            else if (lines is not null && entry.FullName == linesPart)
            {
                target.Write(lines);
            }
            else if (entry.FullName == threadsPart)
            {
                WriteText(target, threadsXml!);
            }
            else if (entry.FullName == settings)
            {
                WriteText(target, Settings(PackageIndex.ReadText(input, entry), document));
            }
            else if (relationships is not null)
            {
                pending.Remove(relationships);
                WriteText(target, relationships.Relationships(PackageIndex.ReadText(input, entry)));
            }
            else if (entry.FullName == "[Content_Types].xml" && allMedia.Any(m => !m.IsEmpty))
            {
                WriteText(target, allMedia.Aggregate(PackageIndex.ReadText(input, entry), (types, m) => m.ContentTypes(types)));
            }
            else if (charts.TryGetValue(entry.FullName, out var chart))
            {
                target.Write(chart);
            }
            else
            {
                // Al guardar un documento editado se reparan también los defectos de esquema de las demás partes.
                target.Write(DocxRepair.Part(entry.FullName, PackageIndex.ReadBytes(input, entry)));
            }
        }

        // Relaciones de las partes que no tenían, y las partes nuevas.
        foreach (var parts in pending)
        {
            using var target = zip.CreateEntry(parts.RelationshipsPart, CompressionLevel.Optimal).Open();
            WriteText(target, parts.Relationships(null));
        }

        foreach (var parts in allMedia)
        {
            parts.WriteParts(zip);
        }
    }

    private const string SettingsRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings";
    private const string SettingsContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml";

    /// <summary>
    /// <c>settings.xml</c> con la división con guiones, Pares e impares diferentes y la encuadernación del documento: se quitan <c>w:autoHyphenation</c>,
    /// <c>w:consecutiveHyphenLimit</c>, <c>w:hyphenationZone</c> y <c>w:doNotHyphenateCaps</c> y se escriben los
    /// que no tienen el valor por defecto, en su sitio. El resto de la parte queda igual.
    /// </summary>
    private static string Settings(string xml, Document edited)
    {
        var hyphenation = edited.Hyphenation;
        var document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        var root = document.Root!;
        XNamespace w = WordNames.Main;
        root.Elements().Where(e => e.Name.Namespace == w && e.Name.LocalName is "autoHyphenation" or "consecutiveHyphenLimit" or "hyphenationZone" or "doNotHyphenateCaps").Remove();
        var added = new List<XElement>();
        if (hyphenation.Automatic)
        {
            added.Add(new XElement(w + "autoHyphenation"));
        }

        if (hyphenation.ConsecutiveLimit > 0)
        {
            added.Add(new XElement(w + "consecutiveHyphenLimit", new XAttribute(w + "val", hyphenation.ConsecutiveLimit)));
        }

        if (hyphenation.Zone != Hyphenation.Off.Zone)
        {
            added.Add(new XElement(w + "hyphenationZone", new XAttribute(w + "val", Measures.ToTwips(hyphenation.Zone))));
        }

        if (!hyphenation.Capitals)
        {
            added.Add(new XElement(w + "doNotHyphenateCaps"));
        }

        foreach (var element in added)
        {
            SchemaOrder.Set<W.Settings>(root, element.Name, element);
        }

        SchemaOrder.Set<W.Settings>(root, w + "evenAndOddHeaders", edited.EvenAndOddHeaders ? new XElement(w + "evenAndOddHeaders") : null);
        SchemaOrder.Set<W.Settings>(root, w + "mirrorMargins", edited.Binding.Mirrored ? new XElement(w + "mirrorMargins") : null);
        SchemaOrder.Set<W.Settings>(root, w + "gutterAtTop", edited.Binding.GutterAtTop ? new XElement(w + "gutterAtTop") : null);
        SchemaOrder.Set<W.Settings>(root, w + "trackRevisions", edited.TrackRevisions ? new XElement(w + "trackRevisions") : null);

        return document.Declaration + document.ToString(SaveOptions.DisableFormatting);
    }

    private static void WriteText(Stream target, string text)
    {
        using var writer = new StreamWriter(target, new UTF8Encoding(false));
        writer.Write(text);
    }

    /// <summary>Las fuentes o su estilo cambiaron: hay que escribir la parte de las fuentes.</summary>
    private static bool SourcesChanged(Document document, DocxSource source) =>
        !document.Works.SequenceEqual(source.Works) || (document.CitationStyle != source.CitationStyle && (!document.Works.IsEmpty || source.SourcesPart is not null));

    /// <summary>Cambió algún ajuste del documento: hay que escribir <c>settings.xml</c>.</summary>
    private static bool SettingsChanged(Document document, DocxSource source) =>
        document.Hyphenation != source.Hyphenation || document.EvenAndOddHeaders != source.EvenAndOddHeaders || document.Binding != source.Binding || document.TrackRevisions != source.TrackRevisions;

    private static bool IsUntouched(Document document, DocxSource source)
    {
        if (SourcesChanged(document, source))
        {
            return false;
        }

        if (document.Blocks.Length != source.BlockKeys.Count || !TailUntouched(document, source) || SettingsChanged(document, source))
        {
            return false;
        }

        for (var i = 0; i < document.Blocks.Length; i++)
        {
            var block = document.Blocks[i];
            if (!block.IsUnchanged || block.Origin!.Key != source.BlockKeys[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool TailUntouched(Document document, DocxSource source) =>
        document.LastSectionStart == source.LastStart
        && document.Headers.Fingerprint == source.LastHeaders
        && (document.Page is { } page ? page.IsUnchanged && page.Origin!.Key == source.PageKey : source.PageKey is null);

    private void WriteDocument(Document document)
    {
        Write(_source.Head);
        FindSectionTemplates(document);
        FindContents(document.Blocks);
        WriteGrouped(document.Blocks, 0, document.Blocks.Length, null, WriteBlock);
        WriteTail(document);
    }

    private void WriteTail(Document document)
    {
        if (TailUntouched(document, _source))
        {
            Write(_source.Tail);
            return;
        }

        var (page, start) = (document.Page, document.LastSectionStart);
        var original = _source.PageKey is { } key ? _source.Fragments[key] : null;
        if (original is null)
        {
            // No había w:sectPr final: se crea al principio de la cola, antes de cerrar w:body.
            var created = new XElement(Ns + "sectPr");
            if (page is not null)
            {
                PageElement(created, PageSetup.Default, page, created: true);
            }

            SetSectionType(created, start);
            HeaderReferences(created, document.Headers);
            WriteIfNotEmpty(created);
            Write(_source.Tail);
            return;
        }

        var replacement = page is null
            ? string.Empty
            : EditProperties(original.Properties!.Value, original.Scope, e =>
            {
                SetSectionType(e, start);
                HeaderReferences(e, document.Headers);
                return PageElement(e, (PageSetup)original.Snapshot!, page, created: false);
            });
        WriteSpan(_source.Tail, (original.Properties!.Value, replacement));
    }

    /// <summary>
    /// Para cada sección nueva (un salto insertado en TeXSync), la clave del w:sectPr original de la sección de la
    /// que salió: el de la siguiente sección importada o el final. Su copia conserva encabezados, columnas y demás
    /// propiedades que el modelo no conoce, como hace Word al insertar el salto.
    /// </summary>
    private void FindSectionTemplates(Document document)
    {
        var next = _source.PageKey;
        for (var i = document.Blocks.Length - 1; i >= 0; i--)
        {
            if (document.Blocks[i] is Paragraph { Section: { } section })
            {
                if (section.Origin is { } origin)
                {
                    next = origin.Key;
                }
                else
                {
                    _sectionTemplates[section] = next;
                }
            }
        }
    }

    private readonly Dictionary<Section, int?> _sectionTemplates = new(ReferenceEqualityComparer.Instance);

    /// <summary>El w:sectPr de una sección nueva: copia del de su sección de origen con su página y comienzo.</summary>
    private XElement NewSectionElement(Section section)
    {
        XElement sectPr;
        if (_sectionTemplates.GetValueOrDefault(section) is { } key)
        {
            sectPr = SectionElement(key);
            var before = (PageSetup)_source.Fragments[key].Snapshot!;
            PageElement(sectPr, before, section.Page ?? before, created: false);
        }
        else
        {
            sectPr = new XElement(Ns + "sectPr");
            PageElement(sectPr, PageSetup.Default, section.Page ?? PageSetup.Default, created: true);
        }

        SetSectionType(sectPr, section.Start);
        HeaderReferences(sectPr, section.Headers);
        return sectPr;
    }

    /// <summary>Escribe <c>w:type</c> si el comienzo de la sección cambió; "página siguiente" es el valor por omisión.</summary>
    private static void SetSectionType(XElement sectPr, SectionStart start)
    {
        var name = start switch
        {
            SectionStart.Continuous => "continuous",
            SectionStart.EvenPage => "evenPage",
            SectionStart.OddPage => "oddPage",
            _ => "nextPage",
        };
        var current = sectPr.Element(Ns + "type")?.Attribute(Ns + "val")?.Value ?? "nextPage";
        if (current != name)
        {
            Set<W.SectionProperties>(sectPr, "type", start == SectionStart.NextPage ? null : new XElement(Ns + "type", new XAttribute(Ns + "val", name)));
        }
    }

    private void WriteBlock(Block block)
    {
        if (block.IsUnchanged && _written.Add(block.Origin!.Key))
        {
            Write(FragmentOf(block.Origin!).Whole);
            return;
        }

        switch (block)
        {
            case Paragraph paragraph:
                OpenContents(paragraph);
                WriteParagraph(paragraph);
                CloseContents(paragraph);
                break;
            case Table table:
                WriteTable(table);
                break;
            case PreservedBlock preserved:
                WriteCopy(preserved, "bloque conservado");
                break;
            default:
                throw new NotSupportedException($"Tipo de bloque desconocido: {block.GetType().Name}.");
        }
    }

    /// <summary>
    /// «Capítulo 1» va solo en su renglón: su tabulación llega al margen y el título baja. Word no cambia de renglón entre el
    /// número y el texto, y dejaría arriba la primera letra; con un espacio delante, que al final del renglón no ocupa sitio, baja entero.
    /// </summary>
    private static Document ChaptersBelow(Document document) => document with
    {
        Blocks = [.. document.Blocks.Select(b => b is Paragraph { List: { } item, Inlines.Length: > 0 } title
            && document.Styles.Lists.GetValueOrDefault(item.List)?.Level(item.Level) is { Word: not null, Suffix: ListSuffix.Tab }
            ? title with { Inlines = title.Inlines.Insert(0, new TextRun(" ")) } : b)],
    };

    private void WriteParagraph(Paragraph paragraph)
    {
        var (fragment, copy) = Claim(paragraph);
        var selfClosing = WriteOpenTag(fragment, copy, "p");
        var before = fragment?.Snapshot as ParagraphSnapshot ?? ParagraphSnapshot.Empty;
        var after = new ParagraphSnapshot(paragraph.StyleId, paragraph.Alignment, paragraph.Format, paragraph.List, paragraph.MarkRevision) { Change = paragraph.FormatChange };

        // El salto de sección viaja con la marca de párrafo: si el párrafo ya no es el que lo tenía (al partirlo
        // o unirlo), se quita de su w:pPr o se copia el w:sectPr original.
        var section = paragraph.Section?.Origin is { } origin ? _source.Fragments[origin.Key].Properties : null;
        var owned = fragment?.Properties is { } own && section is { } range && range.Start.Value >= own.Start.Value && range.End.Value <= own.End.Value;
        var paged = section is not null && !paragraph.Section!.IsUnchanged;
        var created = paragraph.Section is { Origin: null } fresh ? NewSectionElement(fresh) : null;
        XElement Apply(XElement e)
        {
            if (!owned)
            {
                e.Element(Ns + "sectPr")?.Remove();
                if (section is not null)
                {
                    Set<W.ParagraphProperties>(e, "sectPr", SectionElement(paragraph.Section!.Origin!.Key));
                }
                else if (created is not null)
                {
                    Set<W.ParagraphProperties>(e, "sectPr", created);
                }
            }

            if (paged && e.Element(Ns + "sectPr") is { } sectPr)
            {
                var original = (PageSetup)_source.Fragments[paragraph.Section!.Origin!.Key].Snapshot!;
                PageElement(sectPr, original, paragraph.Section.Page ?? original, created: false);
                SetSectionType(sectPr, paragraph.Section.Start);
                HeaderReferences(sectPr, paragraph.Section.Headers);
            }

            if (fragment is null && paragraph.Mark != default)
            {
                // La letra de la marca, que da su alto a un párrafo vacío.
                Set<W.ParagraphProperties>(e, "rPr", ApplyFormat(new XElement(Ns + "rPr"), default, paragraph.Mark));
            }

            if (!Equals(before.Mark, after.Mark))
            {
                // La revisión del final de párrafo va en las propiedades de su marca (w:pPr/w:rPr).
                var mark = e.Element(Ns + "rPr");
                if (mark is null)
                {
                    mark = new XElement(Ns + "rPr");
                    Set<W.ParagraphProperties>(e, "rPr", mark);
                }

                Set<W.ParagraphMarkRunProperties>(mark, "ins", after.Mark?.Kind == Wrapper.Insertion ? MarkElement("ins", after.Mark) : null);
                Set<W.ParagraphMarkRunProperties>(mark, "del", after.Mark?.Kind == Wrapper.Deletion ? MarkElement("del", after.Mark) : null);
                RemoveIfBare(mark);
            }

            var applied = ApplyParagraph(e, before, after, StyleReader.Justified(_source.Styles));
            if (!Equals(before.Change, after.Change))
            {
                // El formato de antes de un cambio controlado, escrito como un w:pPr nuevo dentro de w:pPrChange.
                Set<W.ParagraphProperties>(applied, "pPrChange", after.Change is { } change
                    ? new XElement(
                        Ns + "pPrChange",
                        new XAttribute(Ns + "id", NextId()),
                        new XAttribute(Ns + "author", change.Author ?? "TeXSync"),
                        change.Date is { } date ? new XAttribute(Ns + "date", date) : null,
                        ApplyParagraph(new XElement(Ns + "pPr"), ParagraphSnapshot.Empty, new ParagraphSnapshot(change.StyleId, change.Alignment, change.Format, change.List), StyleReader.Justified(_source.Styles)))
                    : null);
            }

            return applied;
        }

        XElement MarkElement(string name, Wrapper revision) => new(
            Ns + name,
            new XAttribute(Ns + "id", NextId()),
            new XAttribute(Ns + "author", revision.Author ?? "TeXSync"),
            revision.Date is { } date ? new XAttribute(Ns + "date", date) : null);

        if (fragment?.Properties is { } properties)
        {
            var moved = paged || created is not null || (!owned && (section is not null || _source.Slice(properties).Contains("sectPr", StringComparison.Ordinal)));
            WriteSpan(fragment.Header, before == after && !moved ? [] : [(properties, EditProperties(properties, null, Apply))]);
        }
        else
        {
            if (fragment is not null)
            {
                Write(fragment.Header);
            }

            if (before != after || section is not null || created is not null || (fragment is null && paragraph.Mark != default))
            {
                WriteIfNotEmpty(Apply(new XElement(Ns + "pPr")));
            }
        }

        WriteNoteMark();
        WriteFieldStart(paragraph);
        WriteGrouped(paragraph.Inlines, 0, paragraph.Inlines.Length, null, WriteInline);
        WriteFieldEnd(paragraph);
        WriteClose(fragment, copy || selfClosing, "p");
    }

    /// <summary>
    /// Escribe <c>items[from..to]</c> (hermanos dentro de <paramref name="current"/>) con <paramref name="write"/>.
    /// Los consecutivos que comparten un envoltorio hijo de <paramref name="current"/> se escriben juntos dentro de él.
    /// </summary>
    private void WriteGrouped<T>(ImmutableArray<T> items, int from, int to, Wrapper? current, Action<T> write)
        where T : Node
    {
        var i = from;
        while (i < to)
        {
            if (ChildOf(items[i].Wrapper, current) is not { } child)
            {
                write(items[i]);
                i++;
                continue;
            }

            var j = i + 1;
            while (j < to && Equals(ChildOf(items[j].Wrapper, current), child))
            {
                j++;
            }

            WriteWrapper(child, items, i, j, write);
            i = j;
        }
    }

    /// <summary>El envoltorio de la cadena de <paramref name="wrapper"/> que está justo dentro de <paramref name="current"/>.</summary>
    private static Wrapper? ChildOf(Wrapper? wrapper, Wrapper? current)
    {
        while (wrapper is not null && !Equals(wrapper.Outer, current))
        {
            wrapper = wrapper.Outer;
        }

        return wrapper;
    }

    /// <summary>
    /// Escribe un envoltorio con su contenido. Si el contenido es exactamente el original y sin cambios, se copia
    /// entero; si no, se copian su apertura y cabecera, se escribe el contenido y se copia su cierre.
    /// </summary>
    private void WriteWrapper<T>(Wrapper wrapper, ImmutableArray<T> items, int from, int to, Action<T> write)
        where T : Node
    {
        if (wrapper.Origin is not { } origin)
        {
            // Un vínculo o una revisión nuevos se crean; de los demás envoltorios nuevos solo se escribe su contenido.
            var (open, tag) = LinkOpen(wrapper) is { } link ? (link, "hyperlink")
                : RevisionOpen(wrapper) is { } revision ? (revision, wrapper.Kind == Wrapper.Insertion ? "ins" : "del")
                : (null, null);
            _out.Write(open);
            WriteGrouped(items, from, to, wrapper, write);
            if (tag is not null)
            {
                _out.Write($"</{Tag(tag)}>");
            }

            return;
        }

        var fragment = FragmentOf(origin);
        if (fragment.Snapshot is ImmutableArray<int> keys && IsOriginalContent(origin.Key, keys, items, from, to))
        {
            Write(fragment.Whole);
            _written.Add(origin.Key);
            foreach (var key in keys)
            {
                _written.Add(key);
            }

            return;
        }

        if (_written.Add(origin.Key))
        {
            Write(fragment.Whole.Start..fragment.Header.End);
        }
        else
        {
            // Una copia (el envoltorio quedó partido en dos) necesita identificadores propios: w:id es único.
            _out.Write(FreshIds(_source.Slice(fragment.Open.Start..fragment.Header.End).ToString()));
        }

        WriteGrouped(items, from, to, wrapper, write);
        Write(fragment.Close);
    }

    /// <summary>Sustituye cada <c>w:id</c> (atributo o elemento <c>w:id w:val</c>) por uno sin usar en el documento.</summary>
    private string FreshIds(string xml)
    {
        if (_nextId is null)
        {
            _nextId = 0;
            foreach (Match match in IdPattern(_source.W).Matches(_source.Xml))
            {
                if (long.TryParse(match.Groups["id"].ValueSpan, out var id))
                {
                    _nextId = Math.Max(_nextId.Value, id);
                }
            }
        }

        return IdPattern(_source.W).Replace(xml, m => $"{m.Groups["head"].Value}{++_nextId}\"");
    }

    private static Regex IdPattern(string w)
    {
        var p = w.Length == 0 ? string.Empty : Regex.Escape(w) + ":";
        return new Regex($"(?<head>(?:\\s{p}id=\"|<{p}id\\s+{p}val=\"))(?<id>-?\\d+)\"", RegexOptions.CultureInvariant);
    }

    private bool IsOriginalContent<T>(int key, ImmutableArray<int> keys, ImmutableArray<T> items, int from, int to)
        where T : Node
    {
        if (to - from != keys.Length || _written.Contains(key))
        {
            return false;
        }

        for (var i = 0; i < keys.Length; i++)
        {
            var item = items[from + i];
            if (!item.IsUnchanged || item.Origin!.Key != keys[i] || _written.Contains(keys[i]))
            {
                return false;
            }
        }

        return true;
    }

    private void WriteInline(Inline inline)
    {
        if (inline.IsUnchanged && _written.Add(inline.Origin!.Key))
        {
            Write(FragmentOf(inline.Origin!).Whole);
            return;
        }

        switch (inline)
        {
            case TextRun run:
                WriteRun(run);
                break;
            case Image image:
                WriteImage(image);
                break;
            case PreservedInline { Shape: { } shape, Origin: { } origin } when FragmentOf(origin) is { Inner: { } drawing, Snapshot: Shape before } fragment:
                WriteShape(origin, fragment, drawing, before, shape);
                break;
            case PreservedInline { Shape: { } shape, Origin: null }:
                WriteNewShape(shape);
                break;
            case Note { Source: DocxSource } or Comment { Source: DocxSource } when inline.Origin is { } origin && _written.Add(origin.Key):
                WriteEditedNote(inline, origin);
                break;
            case PreservedInline or IndexEntry { Origin: not null } or Note { Origin: not null } or Comment { Origin: not null } or CommentMark { Origin: not null }:
                WriteCopy(inline, "elemento conservado");
                break;
            case Equation equation:
                // Ecuación nueva o editada: OMML generado desde su LaTeX (ADR-0024).
                WriteEquation(equation);
                break;
            case Bookmark bookmark:
                WriteBookmark(bookmark);
                break;
            case IndexEntry entry:
                _out.Write($"<{Tag("r")}><{Tag("fldChar")} {Tag("fldCharType")}=\"begin\"/></{Tag("r")}><{Tag("r")}><{Tag("instrText")} xml:space=\"preserve\"> {Escape.Text(entry.Instruction)} </{Tag("instrText")}></{Tag("r")}><{Tag("r")}><{Tag("fldChar")} {Tag("fldCharType")}=\"end\"/></{Tag("r")}>");
                break;
            case Note note:
                WriteNote(note);
                break;
            case CommentMark mark:
                _out.Write(string.Create(CultureInfo.InvariantCulture, $"<{Tag(mark.IsEnd ? "commentRangeEnd" : "commentRangeStart")} {Tag("id")}=\"{CommentId(mark.Id)}\"/>"));
                break;
            case Comment comment:
                WriteComment(comment);
                break;
            default:
                throw new NotSupportedException($"Tipo en línea desconocido: {inline.GetType().Name}.");
        }
    }

    private void WriteRun(TextRun run)
    {
        var (fragment, copy) = Claim(run);

        // Un campo nuevo va en un w:fldSimple con su resultado. Si tiene formato, desplegado: al actualizarlo, Word le da
        // el de sus marcas, que un w:fldSimple no tiene.
        var field = fragment is null ? run.Field : null;
        if (field is not null && run.Format != default)
        {
            void Mark(string content)
            {
                _out.Write($"<{Tag("r")}>");
                WriteIfNotEmpty(ApplyFormat(new XElement(Ns + "rPr"), default, run.Format));
                _out.Write($"{content}</{Tag("r")}>");
            }

            Mark($"<{Tag("fldChar")} {Tag("fldCharType")}=\"begin\"/>");
            Mark($"<{Tag("instrText")} xml:space=\"preserve\"> {Escape.Text(Instruction(field))} </{Tag("instrText")}>");
            Mark($"<{Tag("fldChar")} {Tag("fldCharType")}=\"separate\"/>");
            WriteRun(run with { Field = null });
            Mark($"<{Tag("fldChar")} {Tag("fldCharType")}=\"end\"/>");
            return;
        }

        if (field is not null)
        {
            _out.Write($"<{Tag("fldSimple")} {Tag("instr")}=\"{Escape.Attribute(" " + Instruction(field) + " ")}\">");
        }

        WriteOpenTag(fragment, copy, "r");
        var (before, beforeChange) = fragment?.Snapshot switch
        {
            RunSnapshot snapshot => (snapshot.Format, snapshot.Change),
            RunFormat format => (format, null),
            _ => (default(RunFormat), (FormatRevision?)null),
        };
        var formatChanged = !Equals(run.FormatChange, beforeChange);

        // El texto de un vínculo nuevo lleva el estilo de carácter Hyperlink, como el que crea Word. El de un vínculo
        // quitado lo pierde.
        var linked = run.Wrapper?.Is(Wrapper.Link) ?? false;
        var styled = linked && NewLink(run.Wrapper) is { IsPlain: false };
        _shared.LinkStyleUsed |= styled;
        if (fragment?.Properties is { } properties)
        {
            var hasStyle = _source.Slice(properties).ToString().Contains("\"Hyperlink\"", StringComparison.Ordinal);
            var unlinked = !linked && hasStyle;
            var restyle = styled && !hasStyle;
            WriteSpan(fragment.Header, run.Format == before && !formatChanged && !unlinked && !restyle ? [] : [(properties, EditProperties(properties, null, e =>
            {
                if (unlinked)
                {
                    e.Elements(Ns + "rStyle").Where(s => (string?)s.Attribute(Ns + "val") == LinkStyle).Remove();
                }

                var edited = WithLinkStyle(ApplyFormat(e, before, run.Format), restyle);
                if (formatChanged)
                {
                    Set<W.RunProperties>(edited, "rPrChange", FormatChangeElement(run.FormatChange));
                }

                return edited;
            }))]);
        }
        else if (run.Format != default || styled || run.FormatChange is not null)
        {
            var created = WithLinkStyle(ApplyFormat(new XElement(Ns + "rPr"), default, run.Format), styled);
            Set<W.RunProperties>(created, "rPrChange", FormatChangeElement(run.FormatChange));
            WriteIfNotEmpty(created);
        }

        WriteRunText(run.Text, run.Wrapper?.Is(Wrapper.Deletion) ?? false);
        _out.Write($"</{Tag("r")}>");
        if (field is not null)
        {
            _out.Write($"</{Tag("fldSimple")}>");
        }
    }

    private void WriteImage(Image image)
    {
        if (image.Origin is not { } origin || FragmentOf(origin) is not { Inner: { } drawing, Snapshot: Image before } fragment)
        {
            WriteNewImage(image);
            return;
        }

        if (before.ResourceId != image.ResourceId)
        {
            throw new NotSupportedException("Cambiar la imagen de origen aún no se admite; solo su tamaño y posición.");
        }

        WriteDrawing(origin, fragment, drawing, Drawings.Extent.Of(before), Drawings.Extent.Of(image), xml => Shapes.Reframe(xml, fragment.Scope!, before, image));
    }

    private void WriteDrawing(Origin origin, Fragment fragment, Range drawing, Drawings.Extent before, Drawings.Extent after, Func<string, string>? text = null)
    {
        var patched = Drawings.Patch(_source.Slice(drawing).ToString(), fragment.Scope!, before, after);
        WriteSpan(_written.Add(origin.Key) ? fragment.Whole : fragment.Open.Start..fragment.Whole.End, (drawing, text?.Invoke(patched) ?? patched));
    }

    /// <summary>
    /// Forma importada y editada: se reescriben solo su tamaño, posición, ajuste y orden, su relleno y su contorno, y el contenido de los
    /// cuadros de texto que cambiaron (el suyo o los de las formas de su grupo).
    /// </summary>
    private void WriteShape(Origin origin, Fragment fragment, Range drawing, Shape before, Shape after)
    {
        NoteChart(_source.Slice(drawing).ToString(), before, after);
        NoteDiagram(_source.Slice(drawing).ToString(), before, after);
        var texts = new Dictionary<int, string>();
        var leaves = after.Leaves();
        for (var i = 0; i < leaves.Length; i++)
        {
            if (StoryText(leaves[i]) is { } text)
            {
                texts[i] = text;
            }
        }

        var (from, to) = (Drawings.Extent.Of(before), Drawings.Extent.Of(after));
        var original = _source.Slice(drawing).ToString();
        WriteDrawing(origin, fragment, drawing, from, to, xml =>
            WithFallback(ExtendedChartDrawings.KeepReserve(original, Shapes.ReplaceText(Shapes.Repaint(before.Warp == after.Warp ? xml : Shapes.SetWarp(xml, after), fragment.Scope!, leaves), fragment.Scope!, texts), d => Drawings.Patch(d, fragment.Scope!, from, to)), fragment.Scope!, after));
    }

    /// <summary>
    /// Vuelve a poner la copia VML (<c>mc:Fallback</c>) de una forma editada que va en un <c>mc:AlternateContent</c>,
    /// hecha de la forma ya cambiada: la vieja se quitó al reescribir el dibujo.
    /// </summary>
    private static string WithFallback(string xml, Namespaces scope, Shape shape)
    {
        XElement root;
        try
        {
            root = XElement.Parse(scope.Inject(xml));
        }
        catch (System.Xml.XmlException)
        {
            return xml;
        }

        XNamespace mc = MarkupCompatibility;
        if (root.Name != mc + "AlternateContent" || root.Element(mc + "Fallback") is not null
            || root.Descendants(XName.Get("graphicData", "http://schemas.openxmlformats.org/drawingml/2006/main")).FirstOrDefault()?.Elements().FirstOrDefault() is not { } graphic)
        {
            return xml;
        }

        var close = xml.LastIndexOf("</", StringComparison.Ordinal);
        var name = xml[(close + 2)..xml.IndexOf('>', close)].Trim();
        var prefix = name.Contains(':', StringComparison.Ordinal) ? name[..(name.IndexOf(':', StringComparison.Ordinal) + 1)] : string.Empty;
        return string.Concat(xml.AsSpan(0, close), $"<{prefix}Fallback>{Vml.Pict(shape, graphic)}</{prefix}Fallback>", xml.AsSpan(close));
    }

    /// <summary>
    /// Forma o grupo nuevo, al agrupar o desagrupar: un fragmento de texto con su dibujo hecho de las formas,
    /// imágenes y grupos originales, en un <c>mc:AlternateContent</c> como los escribe Word. Una imagen suelta va
    /// sin él.
    /// </summary>
    private void WriteNewShape(Shape shape)
    {
        if (shape.Chart is { } chart)
        {
            WriteNewChart(shape, chart);
            return;
        }

        if (!shape.Diagram.IsEmpty && WriteNewDiagram(shape))
        {
            return;
        }

        _nextDrawingId ??= DocPrIds().DefaultIfEmpty(0).Max();
        var id = ++_nextDrawingId;
        var (uri, graphic) = Shapes.Graphic(shape, StoryText, Relationship, Home);
        var group = !shape.Children.IsEmpty;
        var name = (group ? "Grupo " : shape.Picture is not null ? "Imagen " : "Forma ") + id.Value.ToString(CultureInfo.InvariantCulture);
        var drawing = Drawings.CreateShape(Drawings.Extent.Of(shape), uri, graphic, id.Value, name);
        if (uri == Drawings.PictureNamespace)
        {
            _out.Write($"<{Tag("r")}><{Tag("drawing")}>{drawing}</{Tag("drawing")}></{Tag("r")}>");
            return;
        }

        // La copia VML, para los lectores que no conocen las formas de Word 2010.
        var requires = group ? "wpg" : "wps";
        var fallback = Vml.Pict(shape, XElement.Parse(graphic));
        _out.Write(
            $"<{Tag("r")}><mc:AlternateContent xmlns:mc=\"{MarkupCompatibility}\"><mc:Choice xmlns:{requires}=\"{uri}\" Requires=\"{requires}\">" +
            $"<{Tag("drawing")}>{drawing}</{Tag("drawing")}></mc:Choice><mc:Fallback>{fallback}</mc:Fallback></mc:AlternateContent></{Tag("r")}>");
    }

    /// <summary>Formas leídas de la parte que se escribe (las de sus dibujos y cuadros de texto), cuyas relaciones valen aquí.</summary>
    private HashSet<ShapeSource>? _home;

    /// <summary>
    /// La forma se leyó de la parte que se escribe: sus relaciones valen aquí. Una pegada de otro archivo o de un
    /// encabezado no está entre las de sus dibujos originales.
    /// </summary>
    private bool Home(ShapeSource source)
    {
        if (_home is null)
        {
            _home = new HashSet<ShapeSource>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<Shape>(_source.Fragments.Select(f => f.Snapshot).OfType<Shape>());
            while (pending.TryPop(out var shape))
            {
                if (shape.Source is ShapeSource own)
                {
                    _home.Add(own);
                }

                foreach (var inner in shape.Children.Concat(shape.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>()))
                {
                    pending.Push(inner);
                }
            }
        }

        return _home.Contains(source);
    }

    /// <summary>
    /// Contenido nuevo del cuadro de texto de una forma; <c>null</c> si su texto no cambió desde que se importó. El
    /// de una forma pegada (párrafos sin origen) siempre es nuevo: el original puede traer identificadores repetidos
    /// o relaciones de otro archivo.
    /// </summary>
    private string? StoryText(Shape shape)
    {
        var source = shape.Source as ShapeSource;
        var pasted = shape.Blocks.Length > 0 && shape.Blocks.All(b => b.Origin is null);
        if (shape.Picture is not null || (source?.Text == shape.TextFingerprint && !pasted))
        {
            return null;
        }

        // Los párrafos se escriben con la instantánea del cuadro de texto: los que no cambiaron, byte a byte.
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        var writer = new DocxWriter(pasted ? _source : source?.Story ?? _source, text) { _media = _media, _resources = _resources, _nextDrawingId = _nextDrawingId, _nextId = NextId(), _shared = _shared };
        if (shape.Blocks.IsEmpty)
        {
            text.Write($"<{Tag("p")}/>");
        }
        else
        {
            writer.WriteGrouped(shape.Blocks, 0, shape.Blocks.Length, null, writer.WriteBlock);
        }

        _nextDrawingId = writer._nextDrawingId;
        _nextId = writer._nextId;
        return text.ToString();
    }

    /// <summary>Relaciones con las que el documento apunta a un recurso de imagen y a su dibujo en SVG; las crea si no existen.</summary>
    private BlipLink Relationship(string resourceId)
    {
        var resource = _resources.Find(resourceId)
            ?? throw new InvalidOperationException($"La imagen apunta a un recurso que no existe: {resourceId}.");
        var id = _media.RelationshipFor(resourceId, resource);
        if (resource.Vector is not { ContentType: "image/svg+xml" } vector)
        {
            return new BlipLink(id);
        }

        // El SVG puede ser ya una parte del paquete.
        var part = _resources.Ids.FirstOrDefault(i => ReferenceEquals(_resources.Find(i), vector)) ?? resourceId + "#svg";
        return new BlipLink(id, _media.RelationshipFor(part, vector));
    }

    /// <summary>Imagen insertada: un fragmento de texto nuevo con su <c>w:drawing</c> generado y su relación.</summary>
    private void WriteNewImage(Image image)
    {
        if (_resources.Find(image.ResourceId) is { ContentType: "application/pdf" or "application/postscript" })
        {
            // Un PDF o EPS sin copia en píxeles (dañado): Word no lo abriría como imagen, así que va su nombre.
            _out.Write($"<{Tag("r")}><{Tag("t")}>[{Escape.Text(image.ResourceId)}]</{Tag("t")}></{Tag("r")}>");
            return;
        }

        var relationship = Relationship(image.ResourceId);
        _nextDrawingId ??= DocPrIds().DefaultIfEmpty(0).Max();
        var id = ++_nextDrawingId;
        var name = Path.GetFileName(image.ResourceId);
        _out.Write($"<{Tag("r")}><{Tag("drawing")}>{Drawings.Create(image, relationship, id.Value, name)}</{Tag("drawing")}></{Tag("r")}>");
    }

    /// <summary>Identificadores <c>wp:docPr/@id</c> del documento original (deben ser únicos).</summary>
    private IEnumerable<long> DocPrIds()
    {
        foreach (Match match in Regex.Matches(_source.Xml, "docPr\\b[^>]*?\\sid=\"(\\d+)\"", RegexOptions.CultureInvariant))
        {
            if (long.TryParse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture, out var id))
            {
                yield return id;
            }
        }
    }

    /// <summary>Rejilla de la tabla que se escribe, para el ancho de cada celda.</summary>
    private ImmutableArray<Length> _grid = [];

    /// <summary>La rejilla de la tabla que se escribe es nueva o cambió: todas sus celdas reescriben su ancho.</summary>
    private bool _gridChanged;

    /// <summary>Columna de la rejilla donde empieza la siguiente celda de la fila que se escribe.</summary>
    private int _column;

    private void WriteTable(Table table)
    {
        var outer = (_grid, _gridChanged, _column);
        try
        {
            WriteTableContent(table);
        }
        finally
        {
            (_grid, _gridChanged, _column) = outer;
        }
    }

    private void WriteTableContent(Table table)
    {
        var (fragment, copy) = Claim(table);
        _grid = table.Grid;
        _gridChanged = fragment?.Snapshot is not TableSnapshot snapshot || !snapshot.Grid.SequenceEqual(table.Grid);
        WriteOpenTag(fragment, copy, "tbl");
        var before = fragment?.Snapshot as TableSnapshot;
        if (fragment is not null && before is not null)
        {
            var edits = new List<(Range, string)>();
            var gridChanged = !before.Grid.SequenceEqual(table.Grid);
            var properties = fragment.Properties!.Value;
            var propertiesChanged = before.StyleId != table.StyleId || before.Borders != table.Borders;
            var resized = gridChanged && Math.Abs(before.Grid.Sum(c => c.Emu) - table.Grid.Sum(c => c.Emu)) > 0.005 * table.Grid.Sum(c => c.Emu);
            if (propertiesChanged || resized || (gridChanged && fragment.Inner is null))
            {
                var text = propertiesChanged || resized
                    ? EditProperties(properties, fragment.Scope, e => resized ? ApplyWidth(ApplyTable(e, before, table), table) : ApplyTable(e, before, table))
                    : _source.Slice(properties).ToString();

                // Sin w:tblGrid original, la rejilla nueva se crea justo después de w:tblPr.
                edits.Add((properties, gridChanged && fragment.Inner is null ? text + Serialize(ApplyGrid(new XElement(Ns + "tblGrid"), table)) : text));
            }

            if (gridChanged && fragment.Inner is { } grid)
            {
                edits.Add((grid, EditProperties(grid, fragment.Scope, e => ApplyGrid(e, table))));
            }

            WriteSpan(fragment.Header, [.. edits]);
        }
        else
        {
            var empty = new TableSnapshot(null, [], default);
            var tblPr = ApplyTable(new XElement(Ns + "tblPr"), empty, table);
            Set<W.TableProperties>(tblPr, "tblW", new XElement(Ns + "tblW", new XAttribute(Ns + "w", "0"), new XAttribute(Ns + "type", "auto")));
            if (_shared.IsConverted)
            {
                Set<W.TableProperties>(tblPr, "tblLayout", new XElement(Ns + "tblLayout", new XAttribute(Ns + "type", "fixed"))); // Word no reajusta unas columnas que ya vienen medidas.
            }

            Set<W.TableProperties>(tblPr, "tblLook", new XElement(Ns + "tblLook", new XAttribute(Ns + "val", "04A0")));
            ApplyPlace(tblPr, table);
            _out.Write(Serialize(tblPr));
            _out.Write(Serialize(ApplyGrid(new XElement(Ns + "tblGrid"), table)));
        }

        WriteGrouped(table.Rows, 0, table.Rows.Length, null, WriteRow);

        WriteClose(fragment, copy, "tbl");
    }

    private void WriteRow(TableRow row)
    {
        _column = 0;
        if (row.IsUnchanged && !_gridChanged && _written.Add(row.Origin!.Key))
        {
            Write(FragmentOf(row.Origin!).Whole);
            return;
        }

        var (fragment, copy) = Claim(row);
        var selfClosing = WriteOpenTag(fragment, copy, "tr");

        // El alto de la fila (w:trHeight) y si se repite como encabezado (w:tblHeader) es lo único que se edita de sus
        // propiedades; el resto sigue igual.
        var (height, repeat) = fragment?.Snapshot is (Length original, bool header) ? (original, header) : (Length.Zero, false);
        if (fragment?.Properties is { } properties)
        {
            WriteSpan(fragment.Header, height == row.MinHeight && repeat == row.RepeatHeader ? [] : [(properties, EditProperties(properties, fragment.Scope, e => ApplyRow(e, row, height != row.MinHeight, repeat != row.RepeatHeader)))]);
        }
        else
        {
            if (fragment is not null)
            {
                Write(fragment.Header);
            }

            if (row.MinHeight.Emu > 0 || row.RepeatHeader || (fragment is null && row.KeepTogether))
            {
                var created = ApplyRow(new XElement(Ns + "trPr"), row, height: true, header: true);
                if (fragment is null && row.KeepTogether)
                {
                    Set<W.TableRowProperties>(created, "cantSplit", new XElement(Ns + "cantSplit"));
                }

                WriteIfNotEmpty(created);
            }
        }

        WriteGrouped(row.Cells, 0, row.Cells.Length, null, WriteCell);

        WriteClose(fragment, copy || selfClosing, "tr");
    }

    /// <summary>
    /// Alto mínimo de la fila en <c>w:trPr</c> (cero lo quita, para que la fila crezca con su contenido) y la marca de
    /// encabezado que se repite, en el orden del esquema.
    /// </summary>
    private static XElement ApplyRow(XElement trPr, TableRow row, bool height, bool header)
    {
        if (height)
        {
            Set<W.TableRowProperties>(trPr, "trHeight", row.MinHeight.Emu > 0
                ? new XElement(Ns + "trHeight", new XAttribute(Ns + "val", Measures.ToTwips(row.MinHeight)), new XAttribute(Ns + "hRule", "atLeast"))
                : null);
        }

        if (header)
        {
            Set<W.TableRowProperties>(trPr, "tblHeader", row.RepeatHeader ? new XElement(Ns + "tblHeader") : null);
        }

        return trPr;
    }

    private void WriteCell(TableCell cell)
    {
        var span = Math.Max(cell.GridSpan, 1);
        var width = new Length(_grid.Skip(_column).Take(span).Sum(g => g.Emu));
        _column += span;
        if (cell.IsUnchanged && !_gridChanged && _written.Add(cell.Origin!.Key))
        {
            Write(FragmentOf(cell.Origin!).Whole);
            return;
        }

        var (fragment, copy) = Claim(cell);
        var selfClosing = WriteOpenTag(fragment, copy, "tc");
        var before = fragment?.Snapshot as CellSnapshot ?? new CellSnapshot(1, VerticalMerge.None, default);
        var after = new CellSnapshot(cell.GridSpan, cell.Merge, cell.Borders, cell.VerticalAlignment, cell.Shading);

        // El ancho preferido de la celda (w:tcW) sigue a la rejilla, que es la que se edita.
        Length? resized = (_gridChanged || fragment is null || before.GridSpan != after.GridSpan) && width.Emu > 0 ? width : null;
        if (fragment?.Properties is { } properties)
        {
            WriteSpan(fragment.Header, before == after && resized is null ? [] : [(properties, EditProperties(properties, fragment.Scope, e => ApplyCell(e, before, after, resized)))]);
        }
        else
        {
            if (fragment is not null)
            {
                Write(fragment.Header);
            }

            var margins = fragment is null ? cell.Margins : default;
            if (before != after || resized is not null || margins != default)
            {
                var created = ApplyCell(new XElement(Ns + "tcPr"), before, after, resized);
                Set<W.TableCellProperties>(created, "tcMar", margins != default ? MarginsElement("tcMar", margins) : null);
                WriteIfNotEmpty(created);
            }
        }

        WriteGrouped(cell.Blocks, 0, cell.Blocks.Length, null, WriteBlock);

        if (cell.Blocks.IsEmpty)
        {
            _out.Write($"<{Tag("p")}/>"); // Una celda debe contener al menos un párrafo.
        }

        WriteClose(fragment, copy || selfClosing, "tc");
    }

    /// <summary>Escribe el texto; tabuladores y saltos de línea son elementos propios en WordprocessingML.</summary>
    private void WriteRunText(string text, bool deleted)
    {
        var t = deleted ? "delText" : "t";
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not ('\t' or '\n' or '\f' or '\v' or '\u00AD' or '\u2011'))
            {
                continue;
            }

            if (i > start)
            {
                var piece = text[start..i];
                var preserve = char.IsWhiteSpace(piece[0]) || char.IsWhiteSpace(piece[^1]) ? " xml:space=\"preserve\"" : string.Empty;
                _out.Write($"<{Tag(t)}{preserve}>{Escape.Text(piece)}</{Tag(t)}>");
            }

            if (i < text.Length)
            {
                _out.Write(text[i] switch
                {
                    '\t' => $"<{Tag("tab")}/>",
                    '\f' => Break("page"),
                    '\v' => Break("column"),
                    '\u00AD' => $"<{Tag("softHyphen")}/>",
                    '\u2011' => $"<{Tag("noBreakHyphen")}/>",
                    _ => $"<{Tag("br")}/>",
                });
            }

            start = i + 1;
        }
    }

    /// <summary>
    /// Escribe lo previo al elemento (espacios y marcas sin texto) y su etiqueta de apertura original
    /// (con rsid y demás), o una nueva. Devuelve si era autocerrada.
    /// </summary>
    private bool WriteOpenTag(Fragment? fragment, bool copy, string localName)
    {
        if (fragment is null || copy)
        {
            // Una copia no repite los atributos (identificadores únicos), pero sí los espacios de nombres que declare:
            // su contenido copiado byte a byte puede usarlos (una ecuación m:oMath declara m en su w:p).
            var namespaces = fragment is null ? string.Empty : string.Concat(NamespaceDeclaration().Matches(_source.Slice(fragment.Open).ToString()).Select(m => m.Value));
            _out.Write($"<{Tag(localName)}{namespaces}>");
            return false;
        }

        Write(fragment.Whole.Start..fragment.Open.Start);
        var open = _source.Slice(fragment.Open);
        if (open.EndsWith("/>"))
        {
            _out.Write(open[..^2].TrimEnd());
            _out.Write('>');
            return true;
        }

        _out.Write(open);
        return false;
    }

    [GeneratedRegex("\\s+xmlns(?::[\\w.-]+)?=(?:\"[^\"]*\"|'[^']*')")]
    private static partial Regex NamespaceDeclaration();

    /// <param name="fresh">Cierre nuevo: el elemento era autocerrado o se escribe como copia.</param>
    private void WriteClose(Fragment? fragment, bool fresh, string localName)
    {
        if (fragment is null || fresh)
        {
            _out.Write($"</{Tag(localName)}>");
        }
        else
        {
            Write(fragment.Close);
        }
    }

    private static XElement ApplyParagraph(XElement properties, ParagraphSnapshot before, ParagraphSnapshot after, string justified)
    {
        if (before.StyleId != after.StyleId)
        {
            Set<W.ParagraphProperties>(properties, "pStyle", after.StyleId is { } style ? Val("pStyle", style) : null);
        }

        if (before.Alignment != after.Alignment)
        {
            var value = after.Alignment switch
            {
                ParagraphAlignment.Left => "left",
                ParagraphAlignment.Center => "center",
                ParagraphAlignment.Right => "right",
                ParagraphAlignment.Justify => justified,
                _ => null,
            };
            Set<W.ParagraphProperties>(properties, "jc", value is null ? null : Val("jc", value));
        }

        if (before.List != after.List)
        {
            Set<W.ParagraphProperties>(properties, "numPr", after.List is { } item
                ? new XElement(Ns + "numPr", Val("ilvl", item.Level.ToString(System.Globalization.CultureInfo.InvariantCulture)), Val("numId", item.List.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                : null);
        }

        if (before.Format.DropCap != after.Format.DropCap)
        {
            Set<W.ParagraphProperties>(properties, "framePr", after.Format.DropCap is { } drop
                ? new XElement(Ns + "framePr", new XAttribute(Ns + "dropCap", drop.InMargin ? "margin" : "drop"), new XAttribute(Ns + "lines", drop.Lines.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    new XAttribute(Ns + "wrap", "around"), new XAttribute(Ns + "vAnchor", "text"), new XAttribute(Ns + "hAnchor", drop.InMargin ? "page" : "text"))
                : null);
        }

        Toggle(properties, "keepNext", before.Format.KeepWithNext, after.Format.KeepWithNext);
        Toggle(properties, "keepLines", before.Format.KeepLinesTogether, after.Format.KeepLinesTogether);
        Toggle(properties, "widowControl", before.Format.WidowControl, after.Format.WidowControl);
        Toggle(properties, "pageBreakBefore", before.Format.PageBreakBefore, after.Format.PageBreakBefore);
        Toggle(properties, "suppressLineNumbers", before.Format.SuppressLineNumbers, after.Format.SuppressLineNumbers);
        Toggle(properties, "suppressAutoHyphens", before.Format.SuppressHyphenation, after.Format.SuppressHyphenation);
        ApplySpacing(properties, before.Format, after.Format);
        ApplyIndent(properties, before.Format, after.Format);
        if (before.Format.Borders != after.Format.Borders)
        {
            ApplyBorders<W.ParagraphProperties, W.ParagraphBorders>(properties, "pBdr", before.Format.Borders ?? default, after.Format.Borders ?? default, paragraph: true);
        }

        if (before.Format.Shading != after.Format.Shading)
        {
            Set<W.ParagraphProperties>(properties, "shd", after.Format.Shading is { } fill
                ? new XElement(Ns + "shd", new XAttribute(Ns + "val", "clear"), new XAttribute(Ns + "color", "auto"), new XAttribute(Ns + "fill", fill))
                : null);
        }

        if (!before.Format.Tabs.SequenceEqual(after.Format.Tabs))
        {
            Set<W.ParagraphProperties>(properties, "tabs", after.Format.Tabs.IsEmpty ? null : new XElement(Ns + "tabs", after.Format.Tabs.Select(TabElement)));
        }

        return properties;
    }

    /// <summary>Una tabulación propia del párrafo (<c>w:tab</c>); las que anulan las del estilo llevan <c>clear</c>.</summary>
    private static XElement TabElement(TabStop tab) => new(
        Ns + "tab",
        new XAttribute(Ns + "val", tab.Alignment switch
        {
            TabAlignment.Center => "center",
            TabAlignment.Right => "right",
            TabAlignment.DecimalPoint => "decimal",
            TabAlignment.Clear => "clear",
            _ => "left",
        }),
        tab.Leader == TabLeader.None ? null : new XAttribute(Ns + "leader", tab.Leader switch
        {
            TabLeader.Dot => "dot",
            TabLeader.Hyphen => "hyphen",
            TabLeader.Underscore => "underscore",
            _ => "middleDot",
        }),
        new XAttribute(Ns + "pos", Twips(tab.Position)!));

    /// <summary>Propiedad de sí o no del párrafo: presente si está activa, con <c>w:val="0"</c> si se desactiva y ausente si se hereda.</summary>
    private static void Toggle(XElement properties, string name, bool? before, bool? after)
    {
        if (before != after)
        {
            Set<W.ParagraphProperties>(properties, name, after switch
            {
                true => new XElement(Ns + name),
                false => Val(name, "0"),
                null => null,
            });
        }
    }

    /// <summary>
    /// Escribe en <c>w:spacing</c> solo los valores que cambiaron; los demás atributos (automáticos, en
    /// líneas de cuadrícula) se conservan salvo los que mandarían sobre el valor nuevo.
    /// </summary>
    private static void ApplySpacing(XElement properties, ParagraphFormat before, ParagraphFormat after)
    {
        Toggle(properties, "contextualSpacing", before.ContextualSpacing, after.ContextualSpacing);

        var line = before.LineSpacing != after.LineSpacing || before.ExactLineHeight != after.ExactLineHeight || before.MinimumLineHeight != after.MinimumLineHeight;
        if (before.SpaceBefore == after.SpaceBefore && before.SpaceAfter == after.SpaceAfter && !line)
        {
            return;
        }

        var spacing = PropertyElement(properties, "spacing");
        if (before.SpaceBefore != after.SpaceBefore)
        {
            Attribute(spacing, "before", Twips(after.SpaceBefore), "beforeLines", "beforeAutospacing");
        }

        if (before.SpaceAfter != after.SpaceAfter)
        {
            Attribute(spacing, "after", Twips(after.SpaceAfter), "afterLines", "afterAutospacing");
        }

        if (line)
        {
            var (value, rule) = after switch
            {
                { ExactLineHeight: { } exact } => (Twips(exact), "exact"),
                { MinimumLineHeight: { } minimum } => (Twips(minimum), "atLeast"),
                { LineSpacing: { } multiple } => (Math.Round(multiple * 240).ToString(System.Globalization.CultureInfo.InvariantCulture), "auto"),
                _ => (null, null),
            };
            Attribute(spacing, "line", value);
            Attribute(spacing, "lineRule", rule);
        }

        RemoveIfBare(spacing);
    }

    /// <summary>Escribe en <c>w:ind</c> las sangrías que cambiaron; la primera línea negativa es francesa.</summary>
    private static void ApplyIndent(XElement properties, ParagraphFormat before, ParagraphFormat after)
    {
        if (before.LeftIndent == after.LeftIndent && before.RightIndent == after.RightIndent && before.FirstLineIndent == after.FirstLineIndent)
        {
            return;
        }

        var ind = PropertyElement(properties, "ind");
        if (before.LeftIndent != after.LeftIndent)
        {
            Attribute(ind, "left", Twips(after.LeftIndent), "start", "leftChars", "startChars");
        }

        if (before.RightIndent != after.RightIndent)
        {
            Attribute(ind, "right", Twips(after.RightIndent), "end", "rightChars", "endChars");
        }

        if (before.FirstLineIndent != after.FirstLineIndent)
        {
            var first = after.FirstLineIndent;
            Attribute(ind, "firstLine", first is >= 0 ? Twips(first) : null, "firstLineChars");
            Attribute(ind, "hanging", first is < 0 ? Twips(-first) : null, "hangingChars");
        }

        RemoveIfBare(ind);
    }

    /// <summary>El hijo de <c>w:pPr</c> con ese nombre; si no existe, se crea en su sitio del orden del esquema.</summary>
    private static XElement PropertyElement(XElement properties, string localName)
    {
        if (properties.Element(Ns + localName) is { } existing)
        {
            return existing;
        }

        var created = new XElement(Ns + localName);
        Set<W.ParagraphProperties>(properties, localName, created);
        return created;
    }

    /// <summary>Pone o quita un atributo de WordprocessingML y quita los que lo sustituirían.</summary>
    private static void Attribute(XElement element, string localName, string? value, params string[] overriding)
    {
        element.SetAttributeValue(Ns + localName, value);
        foreach (var name in overriding)
        {
            element.SetAttributeValue(Ns + name, null);
        }
    }

    private static void RemoveIfBare(XElement element)
    {
        if (!element.HasAttributes && !element.HasElements)
        {
            element.Remove();
        }
    }

    private static string? Twips(double? points) => points is { } value ? Measures.ToTwips(Length.FromPoints(value)) : null;

    /// <summary>Un cambio de formato controlado como <c>w:rPrChange</c>, con el formato de antes; <c>null</c> sin cambio.</summary>
    private XElement? FormatChangeElement(FormatRevision? change) =>
        change is null ? null
        : new XElement(
            Ns + "rPrChange",
            new XAttribute(Ns + "id", NextId()),
            new XAttribute(Ns + "author", change.Author ?? "TeXSync"),
            change.Date is { } date ? new XAttribute(Ns + "date", date) : null,
            ApplyFormat(new XElement(Ns + "rPr"), default, change.Previous));

    private static XElement ApplyFormat(XElement properties, RunFormat before, RunFormat after)
    {
        bool Quits(RunToggles toggle) => ((before.Off ^ after.Off) & toggle) != 0;
        if (before.Style != after.Style)
        {
            Set<W.RunProperties>(properties, "rStyle", after.Style is { } style ? Val("rStyle", style) : null);
        }

        if (before.Bold != after.Bold || Quits(RunToggles.Bold))
        {
            Set<W.RunProperties>(properties, "b", after.Bold ? new XElement(Ns + "b") : after.Off.HasFlag(RunToggles.Bold) ? Val("b", "0") : null);
            if (IsComplex(properties))
            {
                Set<W.RunProperties>(properties, "bCs", after.Bold ? new XElement(Ns + "bCs") : null);
            }
        }

        if (before.Italic != after.Italic || Quits(RunToggles.Italic))
        {
            Set<W.RunProperties>(properties, "i", after.Italic ? new XElement(Ns + "i") : after.Off.HasFlag(RunToggles.Italic) ? Val("i", "0") : null);
            if (IsComplex(properties))
            {
                Set<W.RunProperties>(properties, "iCs", after.Italic ? new XElement(Ns + "iCs") : null);
            }
        }

        if (before.Underline != after.Underline || Quits(RunToggles.Underline) || (after.Underline && before.UnderlineKind != after.UnderlineKind))
        {
            Set<W.RunProperties>(properties, "u", after.Underline ? Val("u", Measures.UnderlineValue(after.UnderlineKind)) : after.Off.HasFlag(RunToggles.Underline) ? Val("u", "none") : null);
        }

        if (before.Hidden != after.Hidden)
        {
            Set<W.RunProperties>(properties, "vanish", after.Hidden ? new XElement(Ns + "vanish") : null);
        }

        if (before.AllCaps != after.AllCaps || Quits(RunToggles.AllCaps))
        {
            Set<W.RunProperties>(properties, "caps", after.AllCaps ? new XElement(Ns + "caps") : after.Off.HasFlag(RunToggles.AllCaps) ? Val("caps", "0") : null);
        }

        if (before.Font != after.Font)
        {
            // Se sustituye entero: un tipo de letra del tema que quedara mandaría sobre el elegido.
            Set<W.RunProperties>(properties, "rFonts", after.Font is { } font
                ? new XElement(Ns + "rFonts", new XAttribute(Ns + "ascii", font), new XAttribute(Ns + "hAnsi", font), new XAttribute(Ns + "eastAsia", font), new XAttribute(Ns + "cs", font))
                : null);
        }

        if (before.Size != after.Size)
        {
            var halfPoints = after.Size is { } size ? Math.Round(size * 2).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            Set<W.RunProperties>(properties, "sz", halfPoints is null ? null : Val("sz", halfPoints));
            Set<W.RunProperties>(properties, "szCs", halfPoints is null ? null : Val("szCs", halfPoints));
            if (after.Size is { } exact && after.LetterScale is null && Math.Abs((exact * 2) - Math.Round(exact * 2)) > 0.001)
            {
                Set<W.RunProperties>(properties, "w", Val("w", BlankPackage.WidthAtHalfPoint(exact).ToString(System.Globalization.CultureInfo.InvariantCulture))); // También al 100 %: su estilo puede llevar otro.
            }
        }

        if (before.Color != after.Color)
        {
            // Un color elegido sustituye también al del tema.
            Set<W.RunProperties>(properties, "color", after.Color is { } color ? Val("color", color) : null);
        }

        if (before.Strike != after.Strike || Quits(RunToggles.Strike))
        {
            Set<W.RunProperties>(properties, "strike", after.Strike ? new XElement(Ns + "strike") : after.Off.HasFlag(RunToggles.Strike) ? Val("strike", "0") : null);
        }

        if (before.Font != after.Font && after.Font?.StartsWith("LM Mono", StringComparison.Ordinal) == true)
        {
            Set<W.RunProperties>(properties, "noProof", new XElement(Ns + "noProof")); // LaTeX no divide lo escrito a máquina.
        }

        if (before.DoubleStrike != after.DoubleStrike)
        {
            Set<W.RunProperties>(properties, "dstrike", after.DoubleStrike ? new XElement(Ns + "dstrike") : null);
        }

        // Efectos de texto de Word 2010, con su espacio de nombres declarado en el propio elemento.
        XNamespace w14 = CommentThreads.W14;
        XElement Color(string rgb) => new(w14 + "srgbClr", new XAttribute(w14 + "val", rgb));
        if (before.Outline != after.Outline)
        {
            SchemaOrder.Set<W.RunProperties>(properties, w14 + "textOutline", after.Outline is { } outline
                ? new XElement(
                    w14 + "textOutline",
                    new XAttribute(XNamespace.Xmlns + "w14", w14),
                    new XAttribute(w14 + "w", "9525"),
                    new XAttribute(w14 + "cap", "flat"),
                    new XAttribute(w14 + "cmpd", "sng"),
                    new XAttribute(w14 + "algn", "ctr"),
                    new XElement(w14 + "solidFill", Color(outline)),
                    new XElement(w14 + "prstDash", new XAttribute(w14 + "val", "solid")),
                    new XElement(w14 + "round"))
                : null);
        }

        if (before.Gradient != after.Gradient || (after.Gradient is not null && before.Color != after.Color))
        {
            SchemaOrder.Set<W.RunProperties>(properties, w14 + "textFill", after.Gradient is { } end
                ? new XElement(
                    w14 + "textFill",
                    new XAttribute(XNamespace.Xmlns + "w14", w14),
                    new XElement(
                        w14 + "gradFill",
                        new XElement(
                            w14 + "gsLst",
                            new XElement(w14 + "gs", new XAttribute(w14 + "pos", "0"), Color(after.Color ?? "000000")),
                            new XElement(w14 + "gs", new XAttribute(w14 + "pos", "100000"), Color(end))),
                        new XElement(w14 + "lin", new XAttribute(w14 + "ang", "5400000"), new XAttribute(w14 + "scaled", "0"))))
                : null);
        }

        // Sombra, reflejo, iluminado y bisel: los de Word por defecto en su galería de efectos de texto.
        XAttribute W14(string name, string value) => new(w14 + name, value);
        if (before.Glow != after.Glow)
        {
            SchemaOrder.Set<W.RunProperties>(properties, w14 + "glow", after.Glow is { } glow
                ? new XElement(w14 + "glow", new XAttribute(XNamespace.Xmlns + "w14", w14), W14("rad", "63500"),
                    new XElement(w14 + "srgbClr", W14("val", glow), new XElement(w14 + "alpha", W14("val", "60000"))))
                : null);
        }

        if ((before.Effects ^ after.Effects).HasFlag(TextEffects.Shadow))
        {
            SchemaOrder.Set<W.RunProperties>(properties, w14 + "shadow", after.Effects.HasFlag(TextEffects.Shadow)
                ? new XElement(w14 + "shadow", new XAttribute(XNamespace.Xmlns + "w14", w14), W14("blurRad", "38100"), W14("dist", "38100"), W14("dir", "2700000"),
                    W14("sx", "100000"), W14("sy", "100000"), W14("kx", "0"), W14("ky", "0"), W14("algn", "tl"),
                    new XElement(w14 + "srgbClr", W14("val", "000000"), new XElement(w14 + "alpha", W14("val", "60000"))))
                : null);
        }

        if ((before.Effects ^ after.Effects).HasFlag(TextEffects.Reflection))
        {
            SchemaOrder.Set<W.RunProperties>(properties, w14 + "reflection", after.Effects.HasFlag(TextEffects.Reflection)
                ? new XElement(w14 + "reflection", new XAttribute(XNamespace.Xmlns + "w14", w14), W14("blurRad", "6350"), W14("stA", "55000"), W14("stPos", "0"),
                    W14("endA", "300"), W14("endPos", "45500"), W14("dist", "0"), W14("dir", "5400000"), W14("fadeDir", "5400000"),
                    W14("sx", "100000"), W14("sy", "-100000"), W14("kx", "0"), W14("ky", "0"), W14("algn", "bl"))
                : null);
        }

        if ((before.Effects ^ after.Effects).HasFlag(TextEffects.Bevel))
        {
            SchemaOrder.Set<W.RunProperties>(properties, w14 + "props3d", after.Effects.HasFlag(TextEffects.Bevel)
                ? new XElement(w14 + "props3d", new XAttribute(XNamespace.Xmlns + "w14", w14), W14("extrusionH", "0"), W14("contourW", "0"), W14("prstMaterial", "warmMatte"),
                    new XElement(w14 + "bevelT", W14("w", "38100"), W14("h", "38100"), W14("prst", "circle")))
                : null);
        }

        if (before.Paint != after.Paint && after.Paint is not null)
        {
            // Los efectos que siguen como se leyeron van con todo su detalle.
            foreach (var (name, element) in TextPaints.ToWord(after))
            {
                SchemaOrder.Set<W.RunProperties>(properties, w14 + name, element);
            }
        }

        if (before.Highlight != after.Highlight)
        {
            // Un color con nombre de resaltado va como resaltado; cualquier otro, como sombreado del texto.
            var name = after.Highlight is { } rgb ? Highlights.ToName(rgb) : null;
            Set<W.RunProperties>(properties, "highlight", name is null ? null : Val("highlight", name));
            Set<W.RunProperties>(properties, "shd", name is null && after.Highlight is { } fill
                ? new XElement(Ns + "shd", new XAttribute(Ns + "val", "clear"), new XAttribute(Ns + "color", "auto"), new XAttribute(Ns + "fill", fill))
                : null);
        }

        if (before.SmallCaps != after.SmallCaps || Quits(RunToggles.SmallCaps))
        {
            Set<W.RunProperties>(properties, "smallCaps", after.SmallCaps ? new XElement(Ns + "smallCaps") : after.Off.HasFlag(RunToggles.SmallCaps) ? Val("smallCaps", "0") : null);
        }

        if (before.Script != after.Script)
        {
            Set<W.RunProperties>(properties, "vertAlign", after.Script switch
            {
                ScriptPosition.Superscript => Val("vertAlign", "superscript"),
                ScriptPosition.Subscript => Val("vertAlign", "subscript"),
                _ => null,
            });
        }

        ApplyLetterMetrics(properties, before, after);
        return properties;
    }

    private static XElement ApplyTable(XElement properties, TableSnapshot before, Table after)
    {
        if (before.StyleId != after.StyleId)
        {
            Set<W.TableProperties>(properties, "tblStyle", after.StyleId is { } style ? Val("tblStyle", style) : null);
        }

        ApplyBorders<W.TableProperties, W.TableBorders>(properties, "tblBorders", before.Borders, after.Borders);
        return properties;
    }

    /// <summary>El ancho que pide la tabla sigue a sus columnas: si pidiera el de antes, Word volvería a estirarlas. El automático se queda.</summary>
    private static XElement ApplyWidth(XElement properties, Table table)
    {
        if (properties.Element(Ns + "tblW") is { } width && (string?)width.Attribute(Ns + "type") is not ("auto" or "nil"))
        {
            Set<W.TableProperties>(properties, "tblW", new XElement(Ns + "tblW", new XAttribute(Ns + "w", Measures.ToTwips(new Length(table.Grid.Sum(c => c.Emu)))), new XAttribute(Ns + "type", "dxa")));
        }

        return properties;
    }

    private static XElement ApplyGrid(XElement grid, Table table)
    {
        grid.Elements(Ns + "gridCol").Remove();
        var columns = table.Grid.Select(width => new XElement(Ns + "gridCol", new XAttribute(Ns + "w", Measures.ToTwips(width)))).ToList();
        if (grid.Element(Ns + "tblGridChange") is { } change)
        {
            change.AddBeforeSelf(columns);
        }
        else
        {
            grid.Add(columns);
        }

        return grid;
    }

    private static XElement ApplyCell(XElement properties, CellSnapshot before, CellSnapshot after, Length? width)
    {
        if (width is { } w)
        {
            Set<W.TableCellProperties>(properties, "tcW", new XElement(Ns + "tcW", new XAttribute(Ns + "w", Measures.ToTwips(w)), new XAttribute(Ns + "type", "dxa")));
        }

        if (before.VerticalAlignment != after.VerticalAlignment)
        {
            Set<W.TableCellProperties>(properties, "vAlign", after.VerticalAlignment switch
            {
                CellAlignment.Center => Val("vAlign", "center"),
                CellAlignment.Bottom => Val("vAlign", "bottom"),
                _ => null,
            });
        }

        if (before.Shading != after.Shading)
        {
            Set<W.TableCellProperties>(properties, "shd", after.Shading is { } fill
                ? new XElement(Ns + "shd", new XAttribute(Ns + "val", "clear"), new XAttribute(Ns + "color", "auto"), new XAttribute(Ns + "fill", fill))
                : null);
        }

        if (before.GridSpan != after.GridSpan)
        {
            Set<W.TableCellProperties>(properties, "gridSpan", after.GridSpan > 1 ? Val("gridSpan", after.GridSpan.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null);
        }

        if (before.Merge != after.Merge)
        {
            var merge = after.Merge switch
            {
                VerticalMerge.Restart => Val("vMerge", "restart"),
                VerticalMerge.Continue => new XElement(Ns + "vMerge"),
                _ => null,
            };
            Set<W.TableCellProperties>(properties, "vMerge", merge);
        }

        ApplyBorders<W.TableCellProperties, W.TableCellBorders>(properties, "tcBorders", before.Borders, after.Borders);
        return properties;
    }

    private static XElement PageElement(XElement sectPr, PageSetup before, PageSetup after, bool created)
    {
        var size = sectPr.Element(Ns + "pgSz");
        if (size is null && (created || before.Width != after.Width || before.Height != after.Height || before.Orientation != after.Orientation))
        {
            size = new XElement(Ns + "pgSz");
            Set<W.SectionProperties>(sectPr, "pgSz", size);
            before = before with { Width = Length.FromPoints(-1), Height = Length.FromPoints(-1) };
        }

        if (size is not null)
        {
            SetTwips(size, "w", before.Width, after.Width);
            SetTwips(size, "h", before.Height, after.Height);
            if (before.Width != after.Width || before.Height != after.Height)
            {
                size.SetAttributeValue(Ns + "code", null); // Es el papel de antes: la impresora lo usaría en vez del nuevo.
            }

            if (before.Orientation != after.Orientation || (created && after.Orientation == PageOrientation.Landscape))
            {
                size.SetAttributeValue(Ns + "orient", after.Orientation == PageOrientation.Landscape ? "landscape" : size.Attribute(Ns + "orient") is null ? null : "portrait");
            }
        }

        var (b, a) = (before.Margins, after.Margins);
        var margins = sectPr.Element(Ns + "pgMar");
        if (margins is null && (created || b != a))
        {
            margins = new XElement(Ns + "pgMar");
            Set<W.SectionProperties>(sectPr, "pgMar", margins);
            var unset = Length.FromPoints(-1e6);
            b = new PageMargins(unset, unset, unset, unset, unset, unset, unset); // pgMar exige los siete atributos.
        }

        if (margins is not null)
        {
            SetTwips(margins, "top", b.Top, a.Top);
            SetTwips(margins, "right", b.Right, a.Right);
            SetTwips(margins, "bottom", b.Bottom, a.Bottom);
            SetTwips(margins, "left", b.Left, a.Left);
            SetTwips(margins, "header", b.Header, a.Header);
            SetTwips(margins, "footer", b.Footer, a.Footer);
            SetTwips(margins, "gutter", b.Gutter, a.Gutter);
        }

        if (before.LineNumbers != after.LineNumbers)
        {
            Set<W.SectionProperties>(sectPr, "lnNumType", after.LineNumbers is { } n ? LineNumberElement(n) : null);
        }

        if (!Equals(before.Columns, after.Columns))
        {
            Set<W.SectionProperties>(sectPr, "cols", after.Columns is { } columns ? ColumnsElement(columns) : null);
        }

        if (before.VerticalAlignment != after.VerticalAlignment)
        {
            var place = after.VerticalAlignment switch { PageAlignment.Center => "center", PageAlignment.Justify => "both", PageAlignment.Bottom => "bottom", _ => null };
            Set<W.SectionProperties>(sectPr, "vAlign", place is null ? null : new XElement(Ns + "vAlign", new XAttribute(Ns + "val", place)));
        }

        if (before.Numbering != after.Numbering)
        {
            // Lo que el modelo no conoce del original (un formato raro) se conserva si no se cambió.
            var (was, now) = (before.Numbering, after.Numbering);
            var numbering = sectPr.Element(Ns + "pgNumType") ?? new XElement(Ns + "pgNumType");
            if (was.Format != now.Format)
            {
                numbering.SetAttributeValue(Ns + "fmt", now.Format == NumberFormat.Arabic ? null : NumberingWriter.Format(now.Format));
            }

            numbering.SetAttributeValue(Ns + "start", now.Start?.ToString(CultureInfo.InvariantCulture));
            numbering.SetAttributeValue(Ns + "chapStyle", now.ChapterLevel?.ToString(CultureInfo.InvariantCulture));
            numbering.SetAttributeValue(Ns + "chapSep", now.ChapterLevel is null ? null : now.Separator switch
            {
                ChapterSeparator.Period => "period",
                ChapterSeparator.Colon => "colon",
                ChapterSeparator.EmDash => "emDash",
                ChapterSeparator.EnDash => "enDash",
                _ => null,
            });
            Set<W.SectionProperties>(sectPr, "pgNumType", numbering.HasAttributes ? new XElement(numbering) : null);
        }

        Notes("footnotePr", before.Footnotes, after.Footnotes);
        Notes("endnotePr", before.Endnotes, after.Endnotes);

        return sectPr;

        // Se dicen los tres: lo que falte lo pondrían los ajustes del documento. La posición de las notas se conserva.
        void Notes(string name, NoteNumbering was, NoteNumbering now)
        {
            if (was == now)
            {
                return;
            }

            var own = sectPr.Element(Ns + name) is { } old ? new XElement(old) : new XElement(Ns + name);
            var format = was.Format == now.Format ? own.Element(Ns + "numFmt") : null; // Uno que el modelo no conoce se queda.
            own.Elements().Where(e => e.Name.LocalName is "numFmt" or "numStart" or "numRestart").Remove();
            own.Add(format ?? Val("numFmt", NumberingWriter.Format(now.Format)));
            own.Add(Val("numStart", now.Start.ToString(CultureInfo.InvariantCulture)));
            own.Add(Val("numRestart", now.Restart switch { NoteRestart.EachSection => "eachSect", NoteRestart.EachPage => "eachPage", _ => "continuous" }));
            Set<W.SectionProperties>(sectPr, name, own);
        }
    }

    private static XElement ColumnsElement(TextColumns columns)
    {
        var element = new XElement(Ns + "cols", new XAttribute(Ns + "space", Measures.ToTwips(columns.Spacing)));
        if (columns.Widths.IsEmpty)
        {
            element.SetAttributeValue(Ns + "num", columns.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (columns.Separator)
        {
            element.SetAttributeValue(Ns + "sep", "1");
        }

        if (!columns.Widths.IsEmpty)
        {
            element.SetAttributeValue(Ns + "num", columns.Widths.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            element.SetAttributeValue(Ns + "equalWidth", "0");
            foreach (var (width, space) in columns.Widths)
            {
                element.Add(new XElement(Ns + "col", new XAttribute(Ns + "w", Measures.ToTwips(width)), new XAttribute(Ns + "space", Measures.ToTwips(space))));
            }
        }

        return element;
    }

    private static XElement LineNumberElement(LineNumbering numbering)
    {
        var element = new XElement(Ns + "lnNumType", new XAttribute(Ns + "countBy", numbering.CountBy.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (numbering.Start != 1)
        {
            element.SetAttributeValue(Ns + "start", (numbering.Start - 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (numbering.Distance is { } distance)
        {
            element.SetAttributeValue(Ns + "distance", Measures.ToTwips(distance));
        }

        if (numbering.Restart != LineNumberRestart.NewPage)
        {
            element.SetAttributeValue(Ns + "restart", numbering.Restart == LineNumberRestart.NewSection ? "newSection" : "continuous");
        }

        return element;
    }

    private static void SetTwips(XElement element, string attribute, Length before, Length after)
    {
        if (before != after)
        {
            element.SetAttributeValue(Ns + attribute, Measures.ToTwips(after));
        }
    }

    /// <summary>Cambia solo los lados de un conjunto de bordes que difieren entre <paramref name="before"/> y <paramref name="after"/>.</summary>
    /// <param name="paragraph">Bordes de párrafo: el de entre párrafos es <c>w:between</c> y llevan su separación del texto.</param>
    private static void ApplyBorders<TProperties, TBorders>(XElement properties, string name, BorderSet before, BorderSet after, bool paragraph = false)
        where TProperties : OpenXmlCompositeElement, new()
        where TBorders : OpenXmlCompositeElement, new()
    {
        if (before == after)
        {
            return;
        }

        var borders = properties.Element(Ns + name);
        if (borders is null)
        {
            borders = new XElement(Ns + name);
            Set<TProperties>(properties, name, borders);
        }

        Side<TBorders>(borders, ["top"], before.Top, after.Top, paragraph ? 1 : 0);
        Side<TBorders>(borders, ["left", "start"], before.Left, after.Left, paragraph ? 4 : 0);
        Side<TBorders>(borders, ["bottom"], before.Bottom, after.Bottom, paragraph ? 1 : 0);
        Side<TBorders>(borders, ["right", "end"], before.Right, after.Right, paragraph ? 4 : 0);
        Side<TBorders>(borders, [paragraph ? "between" : "insideH"], before.InsideHorizontal, after.InsideHorizontal, paragraph ? 1 : 0);
        if (!paragraph)
        {
            Side<TBorders>(borders, ["insideV"], before.InsideVertical, after.InsideVertical, 0);
        }
        if (!borders.HasElements)
        {
            borders.Remove();
        }
    }

    /// <param name="space">Separación del texto, en puntos (<c>w:space</c>).</param>
    private static void Side<TBorders>(XElement borders, string[] names, Border? before, Border? after, int space)
        where TBorders : OpenXmlCompositeElement, new()
    {
        if (before == after)
        {
            return;
        }

        var existing = borders.Elements().FirstOrDefault(e => e.Name.Namespace == Ns && names.Contains(e.Name.LocalName));
        var localName = existing?.Name.LocalName ?? names[0];
        existing?.Remove();
        if (after is { } border)
        {
            Set<TBorders>(borders, localName, new XElement(Ns + localName,
                new XAttribute(Ns + "val", Measures.BorderValue(border.Style)),
                new XAttribute(Ns + "sz", ((int)Math.Round(border.WidthPoints * 8)).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute(Ns + "space", (border.Space ?? space).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute(Ns + "color", border.Color ?? "auto")));
        }
    }

    private static XElement Val(string localName, string value) => new(Ns + localName, new XAttribute(Ns + "val", value));

    /// <summary>Quita el hijo <paramref name="localName"/> y, si hay valor, lo inserta en el orden del esquema de <typeparamref name="T"/>.</summary>
    private static void Set<T>(XElement parent, string localName, XElement? value)
        where T : OpenXmlCompositeElement, new() => SchemaOrder.Set<T>(parent, Ns + localName, value);

    /// <summary>
    /// Edita un fragmento de propiedades. Se interpreta dentro de un contenedor con los espacios de nombres
    /// en ámbito, para que al serializarlo conserve los mismos prefijos sin redeclararlos.
    /// </summary>
    private string EditProperties(Range range, Namespaces? scope, Func<XElement, XElement> edit)
    {
        var text = scope is null ? _source.Slice(range).ToString() : scope.Inject(_source.Slice(range));
        var wrapper = XElement.Parse($"<x{_source.RootNamespaces}>{text}</x>", LoadOptions.PreserveWhitespace);
        var element = (XElement)wrapper.FirstNode!;
        var edited = edit(element);
        if (scope is not null)
        {
            // Las declaraciones añadidas para interpretarlo sobran: ya están en ámbito en el documento.
            edited.Attributes().Where(a => a.IsNamespaceDeclaration && !_source.Slice(range).Contains(a.ToString(), StringComparison.Ordinal)).Remove();
        }

        return Unwrap(wrapper);
    }

    /// <summary>El <c>w:sectPr</c> original de una sección, como elemento suelto para copiarlo en otro párrafo.</summary>
    private XElement SectionElement(int key)
    {
        var fragment = _source.Fragments[key];
        var range = fragment.Properties!.Value;
        var text = fragment.Scope is null ? _source.Slice(range).ToString() : fragment.Scope.Inject(_source.Slice(range));
        var element = (XElement)XElement.Parse($"<x{_source.RootNamespaces}>{text}</x>", LoadOptions.PreserveWhitespace).FirstNode!;
        element.Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
        element.Remove();
        return element;
    }

    private void WriteIfNotEmpty(XElement element)
    {
        if (element.HasElements)
        {
            _out.Write(Serialize(element));
        }
    }

    /// <summary>Serializa un elemento nuevo con los prefijos del documento.</summary>
    private string Serialize(XElement element)
    {
        var wrapper = XElement.Parse($"<x{_source.RootNamespaces}/>");
        wrapper.Add(element);
        return Unwrap(wrapper);
    }

    private static string Unwrap(XElement wrapper)
    {
        var text = wrapper.ToString(SaveOptions.DisableFormatting);
        var start = text.IndexOf('>', StringComparison.Ordinal) + 1;
        return text[start..text.LastIndexOf("</x>", StringComparison.Ordinal)];
    }

    private string Tag(string localName) => _source.W.Length == 0 ? localName : $"{_source.W}:{localName}";

    /// <summary>
    /// <c>w:br</c> con tipo. Los atributos no heredan el espacio de nombres por defecto, así que si la parte usa
    /// <c>w</c> sin prefijo se declara uno local.
    /// </summary>
    private string Break(string type) => _source.W.Length == 0
        ? $"<br xmlns:w=\"{WordNames.Main}\" w:type=\"{type}\"/>"
        : $"<{Tag("br")} {_source.W}:type=\"{type}\"/>";

    private Fragment FragmentOf(Origin origin) => _source.Fragments[origin.Key];

    /// <summary>Fragmento original de un nodo y si ya se escribió antes (entonces se escribe como copia).</summary>
    private (Fragment? Fragment, bool Copy) Claim(Node node) =>
        node.Origin is { } origin ? (FragmentOf(origin), !_written.Add(origin.Key)) : (null, false);

    /// <summary>Un elemento conservado que aparece por segunda vez (copiado y pegado) se repite sin lo previo a él.</summary>
    private void WriteCopy(Node node, string what)
    {
        if (node.Origin is not { } origin)
        {
            throw new InvalidOperationException($"El {what} no viene de este archivo.");
        }

        var fragment = FragmentOf(origin);
        Write(fragment.Open.Start..fragment.Whole.End);
    }

    private void Write(Range range) => _out.Write(_source.Slice(range));

    /// <summary>Escribe <paramref name="span"/> sustituyendo los subrangos indicados (ordenados y sin solaparse).</summary>
    private void WriteSpan(Range span, params (Range Range, string Text)[] replacements)
    {
        var length = _source.Xml.Length;
        var position = span.Start.GetOffset(length);
        foreach (var (range, text) in replacements.OrderBy(r => r.Range.Start.GetOffset(length)))
        {
            Write(position..range.Start.GetOffset(length));
            _out.Write(text);
            position = range.End.GetOffset(length);
        }

        Write(position..span.End.GetOffset(length));
    }
}
