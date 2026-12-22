using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Conversaciones de comentarios de Word (2013 en adelante): <c>commentsExtended.xml</c> dice, por el
/// <c>w14:paraId</c> del último párrafo de cada comentario, a cuál responde y si está resuelto.
/// </summary>
internal static partial class CommentThreads
{
    public const string RelationshipType = "http://schemas.microsoft.com/office/2011/relationships/commentsExtended";

    public const string ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.commentsExtended+xml";

    public const string W15 = "http://schemas.microsoft.com/office/word/2012/wordml";

    public const string W14 = "http://schemas.microsoft.com/office/word/2010/wordml";

    /// <summary>Por identificador de comentario: el del comentario al que responde y si está resuelto.</summary>
    public static Dictionary<string, (string? Parent, bool Done)> Read(ZipArchive zip, PackageIndex index)
    {
        var threads = new Dictionary<string, (string? Parent, bool Done)>(StringComparer.Ordinal);
        if (index.PartOfType("/comments") is not { } commentsPart || PackageIndex.Entry(zip, commentsPart) is not { } comments
            || index.PartOfType("/commentsExtended") is not { } extendedPart || PackageIndex.Entry(zip, extendedPart) is not { } extended)
        {
            return threads;
        }

        var byParagraph = LastParagraphs(PackageIndex.ReadText(zip, comments)).ToDictionary(p => p.ParaId, p => p.Id, StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var entry in XDocument.Parse(PackageIndex.ReadText(zip, extended)).Descendants(XName.Get("commentEx", W15)))
            {
                if ((string?)entry.Attribute(XName.Get("paraId", W15)) is { } paraId && byParagraph.TryGetValue(paraId, out var id))
                {
                    var parent = (string?)entry.Attribute(XName.Get("paraIdParent", W15)) is { } p && byParagraph.TryGetValue(p, out var parentId) ? parentId : null;
                    threads[id] = (parent, (string?)entry.Attribute(XName.Get("done", W15)) is "1" or "true");
                }
            }
        }
        catch (System.Xml.XmlException)
        {
            // Una parte ilegible deja los comentarios sueltos y sin resolver; se guarda intacta si no se tocan.
        }

        return threads;
    }

    /// <summary>El <c>w14:paraId</c> del último párrafo de cada comentario de <c>comments.xml</c>.</summary>
    public static IEnumerable<(string Id, string ParaId)> LastParagraphs(string commentsXml)
    {
        foreach (Match comment in CommentElement().Matches(commentsXml))
        {
            var ids = ParaId().Matches(comment.Value);
            if (ids.Count > 0)
            {
                yield return (comment.Groups["id"].Value, ids[^1].Groups[1].Value);
            }
        }
    }

    /// <summary>
    /// Escribe las conversaciones tras reescribir <c>comments.xml</c>: da un <c>w14:paraId</c> al último párrafo de cada
    /// comentario que no lo tenga y devuelve la parte <c>commentsExtended.xml</c> con quién responde a quién y qué está
    /// resuelto. Las entradas de comentarios que el modelo no ve (los de encabezados) se quedan como estaban. Devuelve
    /// <c>null</c> si no hay nada que escribir: ni conversaciones ni la parte.
    /// </summary>
    /// <param name="comments">Cada comentario del modelo con su identificador en el archivo y el del que responde.</param>
    public static string? Write(IReadOnlyList<(string Id, string? Parent, bool Done)> comments, ref string commentsXml, string? existing, string mainXml)
    {
        if (existing is null && !comments.Any(c => c.Parent is not null || c.Done))
        {
            return null;
        }

        var used = ParaIdValue().Matches(mainXml + commentsXml).Select(m => m.Groups[1].Value.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        var next = 0x1A2B0000;
        commentsXml = CommentElement().Replace(commentsXml, comment =>
        {
            if (ParaId().IsMatch(comment.Value))
            {
                return comment.Value;
            }

            var last = LastParagraph().Matches(comment.Value);
            if (last.Count == 0)
            {
                return comment.Value;
            }

            string id;
            do
            {
                id = (next++).ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
            }
            while (!used.Add(id));

            var at = last[^1].Index + last[^1].Length;
            return comment.Value.Insert(at, $" xmlns:w14=\"{W14}\" w14:paraId=\"{id}\" w14:textId=\"77777777\"");
        });

        var paragraphs = LastParagraphs(commentsXml).ToDictionary(p => p.Id, p => p.ParaId, StringComparer.Ordinal);
        XNamespace w15 = W15;
        var kept = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        XElement root;
        try
        {
            root = existing is null ? new XElement(w15 + "commentsEx", new XAttribute(XNamespace.Xmlns + "w15", W15)) : XDocument.Parse(existing).Root!;
            foreach (var entry in root.Elements(w15 + "commentEx"))
            {
                if ((string?)entry.Attribute(w15 + "paraId") is { } paraId)
                {
                    kept[paraId] = entry;
                }
            }
        }
        catch (System.Xml.XmlException)
        {
            root = new XElement(w15 + "commentsEx", new XAttribute(XNamespace.Xmlns + "w15", W15));
        }

        var modeled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<XElement>();
        foreach (var (id, parent, done) in comments)
        {
            if (!paragraphs.TryGetValue(id, out var paraId))
            {
                continue;
            }

            modeled.Add(paraId);
            var entry = new XElement(w15 + "commentEx", new XAttribute(w15 + "paraId", paraId));
            if (parent is not null && paragraphs.TryGetValue(parent, out var parentParaId))
            {
                entry.Add(new XAttribute(w15 + "paraIdParent", parentParaId));
            }

            entry.Add(new XAttribute(w15 + "done", done ? "1" : "0"));
            entries.Add(entry);
        }

        // Los de fuera del cuerpo siguen si su comentario sigue.
        var stillThere = paragraphs.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        entries.AddRange(kept.Where(k => !modeled.Contains(k.Key) && stillThere.Contains(k.Key)).Select(k => k.Value));
        root.Elements(w15 + "commentEx").Remove();
        root.Add(entries);
        return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" + root.ToString(SaveOptions.DisableFormatting);
    }

    [GeneratedRegex("\\bparaId=\"([0-9A-Fa-f]{8})\"", RegexOptions.CultureInvariant)]
    private static partial Regex ParaIdValue();

    [GeneratedRegex("<(?:\\w+:)?p(?=[\\s/>])", RegexOptions.CultureInvariant)]
    private static partial Regex LastParagraph();

    [GeneratedRegex("<(?<p>\\w+:|)comment\\b[^>]*?\\bw?:?id=\"(?<id>-?\\d+)\"[^>]*>.*?</\\k<p>comment>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    public static partial Regex CommentElement();

    [GeneratedRegex("<(?:\\w+:)?p\\b[^>]*?\\b\\w+:paraId=\"([0-9A-Fa-f]{8})\"", RegexOptions.CultureInvariant)]
    private static partial Regex ParaId();
}
