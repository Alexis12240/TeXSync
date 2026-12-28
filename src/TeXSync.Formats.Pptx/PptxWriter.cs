using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <summary>
/// Guarda una presentación abierta de un <c>.pptx</c>. Las partes que no cambian se copian byte a byte: solo se reescriben
/// las diapositivas editadas, y la lista de diapositivas si se añadió, quitó o movió alguna.
/// </summary>
internal sealed partial class PptxWriter
{
    private static readonly XNamespace P = PptxNames.Main;
    private static readonly XNamespace R = OfficeNames.Relationships;
    private static readonly XNamespace P14 = "http://schemas.microsoft.com/office/powerpoint/2010/main";
    private static readonly XNamespace Packaging = "http://schemas.openxmlformats.org/package/2006/relationships";

    private const string SlideRelationship = OfficeNames.Relationships + "/slide";
    private const string SlideType = "application/vnd.openxmlformats-officedocument.presentationml.slide+xml";

    private readonly Document _document;
    private readonly PptxSource _source;
    private readonly ZipArchive _input;
    private readonly HashSet<string> _entries;

    /// <summary>Partes del archivo con otro contenido.</summary>
    private readonly Dictionary<string, byte[]> _changed = new(StringComparer.Ordinal);

    /// <summary>Partes que no estaban.</summary>
    private readonly Dictionary<string, byte[]> _added = new(StringComparer.Ordinal);

    private readonly List<NewParts> _parts = [];

    private PptxWriter(Document document, PptxSource source, ZipArchive input)
    {
        (_document, _source, _input) = (document, source, input);
        _entries = new HashSet<string>(input.Entries.Select(e => e.FullName), StringComparer.Ordinal);
    }

    public static void Export(Document document, PptxSource source, Stream output)
    {
        using var input = new ZipArchive(new MemoryStream(source.Package, writable: false), ZipArchiveMode.Read);
        new PptxWriter(document, source, input).Write(output);
    }

    private void Write(Stream output)
    {
        var main = NewParts.Read(_input, _source.Part, _entries);
        _parts.Add(main);
        var restyled = _document.Styles == _source.Sheet ? [] : _source.Styles.Keys
            .Where(id => _document.Styles.Resolve(id) != _source.Sheet!.Resolve(id)).ToHashSet(StringComparer.Ordinal);

        // Cada diapositiva, con la relación de la presentación hacia ella.
        var index = PackageIndex.ForPart(_input, _source.Part);
        var order = new List<string>();
        var kept = new HashSet<SlidePart>();
        foreach (var (anchor, page) in _document.SlidesOf())
        {
            var part = anchor.Origin is null ? null : _source.Find(anchor) is { } node && node.Element == node.Part.Root ? node.Part : null;
            order.Add(part is not null && kept.Add(part)
                ? Existing(part, anchor, page, index, restyled)
                : Added(part, anchor, page, main, restyled));
        }

        var removed = _source.Slides.Where(s => !kept.Contains(s)).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        WritePresentation(index, order);
        if (_changed.Count == 0 && _added.Count == 0 && _parts.All(p => p.IsEmpty))
        {
            output.Write(_source.Package);
            return;
        }

        Save(output, removed);
    }

    /// <summary>La diapositiva oculta o visible, en su atributo; si ya está así, sin tocarla.</summary>
    private static string Shown(string xml, PageSetup page)
    {
        var root = XmlSpans.LoadWithSpans(xml);
        var hidden = page.Slide?.Hidden == true;
        if ((string?)root.Attribute("show") is "0" or "false" == hidden)
        {
            return xml;
        }

        var start = XmlSpans.Of(root).Start;
        var tag = xml[start..(xml.IndexOf('>', start) + 1)];
        var without = ShowAttribute().Replace(tag, string.Empty);
        return xml[..start] + (hidden ? without.Insert(TagName().Match(without).Length, " show=\"0\"") : without) + xml[(start + tag.Length)..];
    }

    [GeneratedRegex("\\sshow\\s*=\\s*(\"[^\"]*\"|'[^']*')")]
    private static partial Regex ShowAttribute();

    [GeneratedRegex("^<[^\\s/>]+")]
    private static partial Regex TagName();

    private string Existing(SlidePart part, Paragraph anchor, PageSetup page, PackageIndex index, HashSet<string> restyled)
    {
        var parts = NewParts.Read(_input, part.Name, _entries);
        var writer = new SlideWriter(_document, _source, _input, parts, part, copy: false, restyled);
        var xml = Shown(writer.Write(anchor), page);
        if (xml != part.Xml)
        {
            _changed[part.Name] = Bytes(xml, part.HadBom);
        }

        foreach (var (chart, edited) in writer.Charts)
        {
            foreach (var (name, content) in Charts.Edit(_input, chart, edited))
            {
                _changed[name] = content;
            }
        }

        WriteNotes(part.Notes, anchor, part.Name, parts);
        _parts.Add(parts);
        return index.Relationships.First(r => r.Target == part.Name && r.Type.EndsWith("/slide", StringComparison.Ordinal)).Id;
    }

    /// <summary>
    /// Una diapositiva nueva o la copia de otra, que comparte sus imágenes y su maqueta. Sus notas van en una página
    /// propia, y los comentarios no se copian: son de la original.
    /// </summary>
    private string Added(SlidePart? original, Paragraph anchor, PageSetup page, NewParts main, HashSet<string> restyled)
    {
        var (id, name) = main.AddPart(SlideRelationship, "slides/slide.xml", SlideType, [], []);
        var parts = NewParts.Read(_input, original?.Name ?? name, _entries);
        var relations = original is null ? null : PackageIndex.Entry(_input, parts.RelationshipsPart) is { } entry ? XElement.Parse(PackageIndex.ReadText(_input, entry)) : null;
        if (original is null)
        {
            var layout = page.Slide?.Layout is { } own && _entries.Contains(own) ? own : _document.SlideLayouts.FirstOrDefault()?.Id;
            if (layout is not null)
            {
                parts.Relate(OfficeNames.Relationships + "/slideLayout", layout);
            }
        }

        relations?.Elements().Where(r => ((string?)r.Attribute("Type"))?.EndsWith("/notesSlide", StringComparison.Ordinal) == true
            || ((string?)r.Attribute("Type"))?.EndsWith("/comments", StringComparison.Ordinal) == true).Remove();
        WriteNotes(null, anchor, name, parts);
        var writer = new SlideWriter(_document, _source, _input, parts, original, copy: original is not null, restyled)
        {
            Background = original is null && page.Slide is { Background: { } backdrop } sheet && backdrop != _document.SlideLayouts.FirstOrDefault(l => l.Id == sheet.Layout)?.Sheet.Background ? backdrop : null,
        };
        main.SetContent(name, Bytes(Shown(writer.Write(anchor), page), bom: false));
        _added[$"{Path.GetDirectoryName(name)!.Replace('\\', '/')}/_rels/{Path.GetFileName(name)}.rels"] =
            Bytes(parts.Relationships(relations is null ? null : "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" + relations.ToString(SaveOptions.DisableFormatting)), bom: false);
        _pages.Add(parts);
        return id;
    }

    /// <summary>Partes nuevas de las diapositivas añadidas: sus relaciones ya están escritas.</summary>
    private readonly List<NewParts> _pages = [];

    /// <summary>La lista de diapositivas, sus secciones y su tamaño.</summary>
    private void WritePresentation(PackageIndex index, List<string> order)
    {
        var entry = PackageIndex.Entry(_input, _source.Part)!;
        var xml = PackageIndex.ReadText(_input, entry);
        var root = XmlSpans.LoadWithSpans(xml);
        var edits = new TextEdits(xml);

        if (_notesMaster is { } notes)
        {
            var after = XmlSpans.Of(root.Element(P + "sldMasterIdLst")!).End;
            edits.Replace(after, after, Fragments.Declare($"<p:notesMasterIdLst><p:notesMasterId r:id=\"{notes}\"/></p:notesMasterIdLst>", root));
        }

        var list = root.Element(P + "sldIdLst");
        var ids = (list?.Elements(P + "sldId") ?? []).ToDictionary(e => (string?)e.Attribute(R + "id") ?? string.Empty, e => e, StringComparer.Ordinal);
        if (!order.SequenceEqual(ids.Where(i => index.Target(i.Key) is not null).Select(i => i.Key)) && order.Count > 0)
        {
            var next = Math.Max(255, ids.Values.Select(e => Measures.Integer((string?)e.Attribute("id")) ?? 0).DefaultIfEmpty(255).Max());
            var numbers = new Dictionary<string, string>(StringComparer.Ordinal);
            var text = new StringBuilder("<p:sldIdLst>");
            foreach (var id in order)
            {
                if (ids.TryGetValue(id, out var known))
                {
                    var span = XmlSpans.Of(known);
                    text.Append(xml, span.Start, span.End - span.Start);
                    numbers[id] = (string?)known.Attribute("id") ?? string.Empty;
                }
                else
                {
                    numbers[id] = (++next).ToString(CultureInfo.InvariantCulture);
                    text.Append(CultureInfo.InvariantCulture, $"<p:sldId id=\"{next}\" r:id=\"{id}\"/>");
                }
            }

            text.Append("</p:sldIdLst>");
            if (list is not null)
            {
                edits.Replace(list, Fragments.Declare(text.ToString(), root));
            }
            else
            {
                var before = root.Elements().Last(e => e.Name.LocalName is "sldMasterIdLst" or "notesMasterIdLst" or "handoutMasterIdLst");
                edits.Replace(XmlSpans.Of(before).End, XmlSpans.Of(before).End, Fragments.Declare(text.ToString(), root));
            }

            if (root.Descendants(P14 + "sectionLst").FirstOrDefault() is { } sections)
            {
                edits.Replace(sections, Sections(sections, [.. order.Select(id => numbers[id])]));
            }

            // Las presentaciones personalizadas, sin las diapositivas quitadas.
            foreach (var show in root.Descendants(P + "custShow").Descendants(P + "sld").Where(s => !order.Contains((string?)s.Attribute(R + "id") ?? string.Empty)))
            {
                edits.Replace(show, string.Empty);
            }
        }

        var page = _document.SlidesOf().Select(s => s.Page).FirstOrDefault(p => (p.Width, p.Height) != _source.Size);
        if (page is not null && root.Element(P + "sldSz") is { } size)
        {
            // PowerPoint admite de 1 a 56 pulgadas.
            static long Side(Length length) => Math.Clamp(length.Emu, 914_400, 51_206_400);
            edits.Replace(size, Fragments.Declare(string.Create(CultureInfo.InvariantCulture, $"<p:sldSz cx=\"{Side(page.Width)}\" cy=\"{Side(page.Height)}\"/>"), root));
        }

        var written = edits.Apply(0, xml.Length);
        if (written != xml)
        {
            var original = PackageIndex.ReadBytes(_input, entry);
            _changed[entry.FullName] = Bytes(written, original.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]));
        }
    }

    /// <summary>
    /// Las secciones con el nuevo orden: cada diapositiva sigue en la suya, y una nueva o movida entra en la de la que la
    /// precede. PowerPoint exige que las secciones, seguidas, den el orden de la presentación.
    /// </summary>
    private static string Sections(XElement original, List<string> order)
    {
        var copy = Fragments.Copy(original);
        var sections = copy.Elements(P14 + "section").ToList();
        var owner = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var s = 0; s < sections.Count; s++)
        {
            foreach (var slide in sections[s].Descendants(P14 + "sldId"))
            {
                owner.TryAdd((string?)slide.Attribute("id") ?? string.Empty, s);
            }

            if (sections[s].Element(P14 + "sldIdLst") is { } list)
            {
                list.RemoveNodes();
            }
            else
            {
                sections[s].AddFirst(new XElement(P14 + "sldIdLst"));
            }
        }

        var current = 0;
        foreach (var id in order)
        {
            current = Math.Max(current, owner.GetValueOrDefault(id, current));
            sections.ElementAtOrDefault(current)?.Element(P14 + "sldIdLst")!.Add(new XElement(P14 + "sldId", new XAttribute("id", id)));
        }

        return Fragments.Write(copy, original.Parent!);
    }

    private void Save(Stream output, HashSet<string> removed)
    {
        var pending = _parts.Where(p => !p.IsEmpty).ToList();
        var dropped = removed.Count == 0 ? [] : Unreachable(removed);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var entry in _input.Entries)
        {
            if (dropped.Contains(entry.FullName))
            {
                continue;
            }

            var copy = zip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            copy.LastWriteTime = entry.LastWriteTime;
            using var target = copy.Open();
            var relationships = pending.FirstOrDefault(p => entry.FullName.Equals(p.RelationshipsPart, StringComparison.OrdinalIgnoreCase));
            if (_changed.TryGetValue(entry.FullName, out var content))
            {
                target.Write(content);
            }
            else if (entry.FullName == "[Content_Types].xml")
            {
                var types = _parts.Concat(_pages).Aggregate(PackageIndex.ReadText(_input, entry), (text, p) => p.ContentTypes(text));
                types = types.Insert(types.LastIndexOf("</", StringComparison.Ordinal), _notesTypes.ToString());
                target.Write(Bytes(dropped.Count == 0 ? types : Overrides().Replace(types, m => dropped.Contains(Uri.UnescapeDataString(m.Groups[1].Value)) ? string.Empty : m.Value), bom: false));
            }
            else if (entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) && (relationships is not null || removed.Count > 0))
            {
                var text = PackageIndex.ReadText(_input, entry);
                var cleaned = removed.Count == 0 ? text : WithoutRemoved(entry.FullName, text, removed);
                if (relationships is null && cleaned == text)
                {
                    target.Write(PackageIndex.ReadBytes(_input, entry));
                    continue;
                }

                if (relationships is not null)
                {
                    pending.Remove(relationships);
                    cleaned = relationships.Relationships(cleaned);
                }

                target.Write(Bytes(cleaned, bom: false));
            }
            else
            {
                target.Write(PackageIndex.ReadBytes(_input, entry));
            }
        }

        foreach (var parts in pending)
        {
            Add(parts.RelationshipsPart, Bytes(parts.Relationships(null), bom: false));
        }

        foreach (var (name, content) in _added)
        {
            Add(name, content);
        }

        foreach (var parts in _parts.Concat(_pages))
        {
            parts.WriteParts(zip);
        }

        void Add(string name, byte[] content)
        {
            using var target = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
            target.Write(content);
        }
    }

    [GeneratedRegex("<Override\\b[^>]*?PartName=\"/([^\"]+)\"[^>]*?/>")]
    private static partial Regex Overrides();

    /// <summary>
    /// Las relaciones de una parte sin las diapositivas quitadas. Un vínculo de otra diapositiva hacia una de ellas pasa a
    /// apuntar a la propia: PowerPoint no abre un archivo con una relación a una parte que no está.
    /// </summary>
    private string WithoutRemoved(string relationships, string text, HashSet<string> removed)
    {
        var folder = relationships[..relationships.LastIndexOf("_rels/", StringComparison.Ordinal)];
        var owner = folder + Path.GetFileNameWithoutExtension(relationships);
        var root = XElement.Parse(text);
        var changed = false;
        foreach (var relation in root.Elements(Packaging + "Relationship").Where(r => (string?)r.Attribute("TargetMode") != "External").ToList())
        {
            var target = Uri.UnescapeDataString(new Uri(new Uri("http://package/" + folder), (string?)relation.Attribute("Target") ?? string.Empty).AbsolutePath.TrimStart('/'));
            if (!removed.Contains(target))
            {
                continue;
            }

            changed = true;
            if (owner == _source.Part)
            {
                relation.Remove();
            }
            else
            {
                relation.SetAttributeValue("Target", "/" + owner);
            }
        }

        return changed ? "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" + root.ToString(SaveOptions.DisableFormatting) : text;
    }

    /// <summary>Las partes que solo se usaban en las diapositivas quitadas: ellas, sus notas, sus gráficos...</summary>
    private HashSet<string> Unreachable(HashSet<string> removed)
    {
        var graph = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string> Next(string part)
        {
            if (!graph.TryGetValue(part, out var next))
            {
                graph[part] = next = [.. PackageIndex.ForPart(_input, part).Relationships.Select(r => r.Target)];
            }

            return next;
        }

        HashSet<string> Reach(Func<string, bool> allowed)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>([string.Empty, .. _parts.Concat(_pages).SelectMany(p => p.Related)]);
            while (queue.TryDequeue(out var part))
            {
                foreach (var next in Next(part).Append(part).Where(n => n.Length > 0 && allowed(n) && _entries.Contains(n) && !seen.Contains(n)))
                {
                    seen.Add(next);
                    queue.Enqueue(next);
                }
            }

            return seen;
        }

        var gone = Reach(_ => true);
        gone.ExceptWith(Reach(n => !removed.Contains(n)));
        gone.UnionWith([.. gone.Select(n => $"{Path.GetDirectoryName(n)!.Replace('\\', '/')}/_rels/{Path.GetFileName(n)}.rels")]);
        return gone;
    }

    private static byte[] Bytes(string text, bool bom) => bom ? [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)] : Encoding.UTF8.GetBytes(text);
}
