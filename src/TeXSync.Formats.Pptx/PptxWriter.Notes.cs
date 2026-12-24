using System.Globalization;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

// Las notas del orador: cada diapositiva tiene las suyas en una página aparte, que cuelga del patrón de notas.
internal sealed partial class PptxWriter
{
    private const string NotesType = "application/vnd.openxmlformats-officedocument.presentationml.notesSlide+xml";
    private const string NotesMasterType = "application/vnd.openxmlformats-officedocument.presentationml.notesMaster+xml";
    private const string ThemeType = "application/vnd.openxmlformats-officedocument.theme+xml";

    /// <summary>Tipos de contenido de las partes de notas añadidas.</summary>
    private readonly StringBuilder _notesTypes = new();

    /// <summary>La relación de la presentación con el patrón de notas, si hubo que añadirlo.</summary>
    private string? _notesMaster;

    /// <summary>El patrón de notas del archivo o el añadido.</summary>
    private string? _master;

    /// <summary>Guarda las notas de una diapositiva: en su página si ya la tiene, o en una nueva.</summary>
    private void WriteNotes(NotesPart? original, Paragraph anchor, string slide, NewParts parts)
    {
        var text = anchor.Notes ?? string.Empty;
        if (text == (original?.Text ?? string.Empty))
        {
            return;
        }

        if (original is not null)
        {
            _changed[original.Name] = original.With(text);
            return;
        }

        var page = AddNotesPart("notesSlides/notesSlide", NotesType, Encoding.UTF8.GetBytes(NotesPages.Page(text)), ("notesMaster", NotesMaster()), ("slide", slide));
        parts.Relate(OfficeNames.Relationships + "/notesSlide", page);
    }

    private string NotesMaster()
    {
        if (_master is not null)
        {
            return _master;
        }

        var index = PackageIndex.ForPart(_input, _source.Part);
        if (index.PartOfType("/notesMaster") is { } own && _entries.Contains(own))
        {
            return _master = own;
        }

        // Cada patrón necesita un tema propio: una copia del de las diapositivas.
        var design = PackageIndex.ForPart(_input, index.PartOfType("/slideMaster") ?? throw new InvalidDataException("La presentación no tiene patrón de diapositivas."));
        var original = design.PartOfType("/theme") ?? throw new InvalidDataException("El patrón de diapositivas no tiene tema.");
        var theme = AddNotesPart("theme/theme", ThemeType, PackageIndex.ReadBytes(_input, PackageIndex.Entry(_input, original)!),
            [.. PackageIndex.ForPart(_input, original).Relationships.Select(r => (r.Id, r.Type, r.Target))]);
        var size = XmlSpans.Load(PackageIndex.ReadText(_input, PackageIndex.Entry(_input, _source.Part)!)).Element(P + "notesSz");
        var page = (Measures.Integer((string?)size?.Attribute("cx")) ?? 6_858_000, Measures.Integer((string?)size?.Attribute("cy")) ?? 9_144_000);
        _master = AddNotesPart("notesMasters/notesMaster", NotesMasterType, Encoding.UTF8.GetBytes(NotesPages.Master(page, _source.Size.Width.Emu / (double)_source.Size.Height.Emu)), ("theme", theme));
        _notesMaster = _parts[0].Relate(OfficeNames.Relationships + "/notesMaster", _master);
        return _master;
    }

    private string AddNotesPart(string stem, string contentType, byte[] content, params (string Type, string Target)[] relations) =>
        AddNotesPart(stem, contentType, content, [.. relations.Select((r, i) => (string.Create(CultureInfo.InvariantCulture, $"rId{i + 1}"), $"{OfficeNames.Relationships}/{r.Type}", r.Target))]);

    /// <summary>Añade una parte con el primer número libre y sus relaciones.</summary>
    private string AddNotesPart(string stem, string contentType, byte[] content, IReadOnlyList<(string Id, string Type, string Target)> relations)
    {
        var folder = _source.Part[..(_source.Part.LastIndexOf('/') + 1)];
        var number = 1;
        while (!_entries.Add(string.Create(CultureInfo.InvariantCulture, $"{folder}{stem}{number}.xml")))
        {
            number++;
        }

        var name = string.Create(CultureInfo.InvariantCulture, $"{folder}{stem}{number}.xml");
        _added[name] = content;
        _notesTypes.Append(CultureInfo.InvariantCulture, $"<Override PartName=\"/{Escape.Attribute(name)}\" ContentType=\"{contentType}\"/>");
        if (relations.Count > 0)
        {
            var links = string.Concat(relations.Select(r => $"<Relationship Id=\"{Escape.Attribute(r.Id)}\" Type=\"{Escape.Attribute(r.Type)}\" Target=\"/{Escape.Attribute(r.Target)}\"/>"));
            _added[$"{name[..name.LastIndexOf('/')]}/_rels/{Path.GetFileName(name)}.rels"] =
                Bytes($"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n<Relationships xmlns=\"{Packaging}\">{links}</Relationships>", bom: false);
        }

        return name;
    }
}
