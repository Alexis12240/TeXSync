using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Encabezados y pies: cada uno es una parte aparte (<c>header*.xml</c>, <c>footer*.xml</c>) con sus relaciones.
/// Los editados se reescriben con su instantánea, igual que el cuerpo (lo que no cambió, byte a byte); los nuevos
/// se crean como partes nuevas y su sección los referencia.
/// </summary>
internal sealed partial class DocxWriter
{
    private static readonly XNamespace R = OfficeNames.Relationships;

    /// <summary>Relación de cada encabezado o pie nuevo desde la parte principal, por identidad.</summary>
    private Dictionary<HeaderFooter, string> _storyIds = [];

    /// <summary>Escribe un encabezado o pie completo sobre su instantánea: cabecera, bloques y cola.</summary>
    private void WriteStory(HeaderFooter story)
    {
        Write(_source.Head);
        if (story.Blocks.IsEmpty)
        {
            // w:hdr y w:ftr necesitan al menos un párrafo.
            _out.Write($"<{Tag("p")}/>");
        }
        else
        {
            WriteGrouped(story.Blocks, 0, story.Blocks.Length, null, WriteBlock);
        }

        Write(_source.Tail);
    }

    /// <summary>
    /// Referencias de la sección a sus encabezados y pies, y Primera página diferente. Solo cambian las que ya no citan
    /// el suyo: una sección vinculada a la anterior se queda sin ella, y un encabezado ilegible sigue en su sitio.
    /// </summary>
    private void HeaderReferences(XElement sectPr, HeaderSet headers)
    {
        foreach (var slot in Enum.GetValues<HeaderSlot>())
        {
            var name = Ns + (IsFooter(slot) ? "footerReference" : "headerReference");
            var type = slot switch
            {
                HeaderSlot.FirstHeader or HeaderSlot.FirstFooter => "first",
                HeaderSlot.EvenHeader or HeaderSlot.EvenFooter => "even",
                _ => "default",
            };
            var current = sectPr.Elements(name).Where(e => (e.Attribute(Ns + "type")?.Value ?? "default") == type).ToList();
            var part = current.Select(e => e.Attribute(R + "id")?.Value).OfType<string>().Select(id => _source.StoryParts.GetValueOrDefault(id)).FirstOrDefault(p => p is not null);
            if (headers[slot] is not { } story)
            {
                if (part is not null)
                {
                    current.Remove();
                }

                continue;
            }

            var wanted = _storyIds.GetValueOrDefault(story);
            if (wanted is null && story.Source is DocxSource own && own.DocumentPartName != part)
            {
                wanted = _source.StoryParts.FirstOrDefault(p => p.Value == own.DocumentPartName).Key;
            }

            if (wanted is not null)
            {
                current.Remove();
                sectPr.AddFirst(new XElement(name, new XAttribute(Ns + "type", type), new XAttribute(R + "id", wanted)));
            }
        }

        var titlePage = sectPr.Element(Ns + "titlePg") is { } on && on.Attribute(Ns + "val")?.Value is not ("0" or "false" or "off");
        if (titlePage != headers.TitlePage)
        {
            Set<W.SectionProperties>(sectPr, "titlePg", headers.TitlePage ? new XElement(Ns + "titlePg") : null);
        }
    }

    private static bool IsFooter(HeaderSlot slot) => slot is HeaderSlot.Footer or HeaderSlot.FirstFooter or HeaderSlot.EvenFooter;

    /// <summary>Encabezados y pies que hay que escribir al guardar: los editados y los nuevos.</summary>
    private sealed class Stories
    {
        private readonly List<(HeaderFooter Story, DocxSource Source, string Part, NewParts Media, bool Created)> _changed = [];
        private NewParts _main = null!;

        /// <summary>Relación de cada encabezado o pie nuevo desde la parte principal.</summary>
        public Dictionary<HeaderFooter, string> Ids { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Busca los encabezados y pies editados o nuevos de todas las secciones; a los nuevos les reserva su parte y su
        /// relación, que la sección necesita antes de escribirse.
        /// </summary>
        public static Stories Prepare(Document document, DocxSource source, ZipArchive input, NewParts main, HashSet<string> entries)
        {
            var stories = new Stories { _main = main };
            var seen = new HashSet<HeaderFooter>(ReferenceEqualityComparer.Instance);
            var parts = new HashSet<DocxSource>(ReferenceEqualityComparer.Instance);
            foreach (var (_, headers) in document.SectionHeaders())
            {
                foreach (var slot in Enum.GetValues<HeaderSlot>())
                {
                    if (headers[slot] is not { } story || !seen.Add(story))
                    {
                        continue;
                    }

                    var footer = IsFooter(slot);
                    (string Id, string Part) New() => main.AddPart(
                        footer ? WordNames.FooterRelationship : WordNames.HeaderRelationship,
                        footer ? "footer.xml" : "header.xml",
                        footer ? WordNames.FooterContentType : WordNames.HeaderContentType,
                        []);
                    if (story.Source is DocxSource original)
                    {
                        if (!parts.Add(original))
                        {
                            // Copia de otro (al desvincular una sección): su parte es nueva, con las relaciones del original.
                            var (id, part) = New();
                            stories.Ids[story] = id;
                            stories._changed.Add((story, original, part, NewParts.Copy(input, original.DocumentPartName, part, entries), true));
                        }
                        else if (!Untouched(story, original))
                        {
                            stories._changed.Add((story, original, original.DocumentPartName, NewParts.Read(input, original.DocumentPartName, entries), false));
                        }
                    }
                    else if (story.Source is null)
                    {
                        var (id, part) = New();
                        stories.Ids[story] = id;
                        stories._changed.Add((story, DocxReader.NewStorySource(source.Package, part, footer), part, NewParts.Read(input, part, entries), true));
                    }
                }
            }

            return stories;
        }

        /// <summary>
        /// Escribe cada encabezado o pie pendiente; los identificadores de dibujo siguen desde <paramref name="drawingIds"/>
        /// para no repetir los del cuerpo. Devuelve las partes existentes reescritas y las partes de cada uno.
        /// </summary>
        public List<(string Part, string Xml, NewParts Media)> Write(Document document, long drawingIds, Shared shared)
        {
            var written = new List<(string Part, string Xml, NewParts Media)>();
            foreach (var (story, source, part, media, created) in _changed)
            {
                using var text = new StringWriter(new StringBuilder(source.Xml.Length + 256), CultureInfo.InvariantCulture);
                var writer = new DocxWriter(source, text) { _media = media, _resources = document.Resources, _shared = shared };
                writer._nextDrawingId = Math.Max(drawingIds, writer.DocPrIds().DefaultIfEmpty(0).Max());
                writer.WriteStory(story);
                drawingIds = writer._nextDrawingId.Value;
                var xml = Namespaces.Hoist(DocxRepair.Text(part, text.ToString()));
                if (created)
                {
                    _main.SetContent(part, new UTF8Encoding(false).GetBytes(xml));
                }

                written.Add((part, xml, media));
            }

            return written;
        }

        /// <summary>Hay algún encabezado o pie editado o nuevo.</summary>
        public static bool AnyChanged(Document document) =>
            document.SectionHeaders().Any(s => Enum.GetValues<HeaderSlot>().Any(slot =>
                s.Headers[slot] is { } story && (story.Source is DocxSource source ? !Untouched(story, source) : story.Source is null)));

        private static bool Untouched(HeaderFooter story, DocxSource source)
        {
            if (story.Blocks.Length != source.BlockKeys.Count)
            {
                return false;
            }

            for (var i = 0; i < story.Blocks.Length; i++)
            {
                if (!story.Blocks[i].IsUnchanged || story.Blocks[i].Origin!.Key != source.BlockKeys[i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
