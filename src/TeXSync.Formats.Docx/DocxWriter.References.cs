using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

// Lo que se cita y se calcula, cuando es nuevo: marcadores, vínculos, campos de varios párrafos (el índice), notas y
// números de ecuación. Lo que ya estaba en el archivo se copia como cualquier otro nodo.
internal sealed partial class DocxWriter
{
    /// <summary>Lo común al cuerpo, los encabezados y las notas de un documento.</summary>
    private Shared _shared = null!;

    /// <summary>Identificador de cada marcador nuevo abierto, por nombre.</summary>
    private readonly Dictionary<string, long> _openMarks = new(StringComparer.Ordinal);

    /// <summary>Primer y último párrafo de cada índice nuevo.</summary>
    private readonly Dictionary<Block, (bool First, bool Last, bool Control)> _contents = new(ReferenceEqualityComparer.Instance);

    /// <summary>Nombres de marcador y notas nuevas, que son únicos en todo el documento.</summary>
    private sealed class Shared
    {
        /// <summary>Algún vínculo nuevo usa el estilo de carácter Hyperlink, que styles.xml tiene que tener.</summary>
        public bool LinkStyleUsed { get; set; }

        private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
        private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);

        public Shared(DocxSource source, ZipArchive input)
        {
            // Los marcadores que ya hay se quedan con su nombre.
            foreach (Match match in Regex.Matches(source.Xml, "bookmarkStart\\b[^>]*?:name=\"([^\"]*)\"", RegexOptions.CultureInvariant))
            {
                var name = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
                _used.Add(name);
                _names[name] = name;
            }

            var index = PackageIndex.Read(input);
            for (var kind = 0; kind < 2; kind++)
            {
                Parts[kind] = index.PartOfType("/" + Kinds[kind] + "s") is { } part && PackageIndex.Entry(input, part) is { } entry ? (entry.FullName, PackageIndex.ReadText(input, entry)) : null;
                NextNote[kind] = Parts[kind] is { } notes
                    ? Regex.Matches(notes.Xml, "note\\b[^>]*?:id=\"(-?\\d+)\"", RegexOptions.CultureInvariant).Select(m => long.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture)).Append(0).Max() + 1
                    : 1;
            }
        }

        /// <summary>Notas nuevas, al pie y al final.</summary>
        public List<(long Id, Note Note)>[] Notes { get; } = [[], []];

        /// <summary>Notas del archivo cuyo texto se editó: se reescriben en su sitio, con su identificador.</summary>
        public List<(string Id, Note Note)>[] Edited { get; } = [[], []];

        /// <summary>Partes de notas que ya tiene el paquete.</summary>
        public (string Part, string Xml)?[] Parts { get; } = new (string, string)?[2];

        public long[] NextNote { get; } = [1, 1];

        /// <summary>
        /// Nombre de Word para un marcador: empieza por letra o guion bajo, solo tiene letras, cifras y guiones bajos y no
        /// pasa de 40 caracteres.
        /// </summary>
        public string MarkName(string name)
        {
            if (_names.TryGetValue(name, out var known))
            {
                return known;
            }

            var clean = string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
            clean = clean.Length > 0 && (char.IsLetter(clean[0]) || clean[0] == '_') ? clean : "m" + clean;
            clean = clean[..Math.Min(40, clean.Length)];
            var unique = clean;
            for (var n = 2; !_used.Add(unique); n++)
            {
                var suffix = "_" + n.ToString(CultureInfo.InvariantCulture);
                unique = clean[..Math.Min(40 - suffix.Length, clean.Length)] + suffix;
            }

            return _names[name] = unique;
        }
    }

    private static readonly string[] Kinds = ["footnote", "endnote"];

    private long NextId()
    {
        FreshIds(string.Empty);
        return (++_nextId)!.Value;
    }

    /// <summary>La instrucción de un campo con el nombre que tiene aquí su marcador.</summary>
    private string Instruction(string field) =>
        FieldCode.Parse(field) is { Name: "REF" or "PAGEREF", Argument: { Length: > 0 } mark } code && _shared.MarkName(mark) is var name && name != mark
            && field.IndexOf(mark, code.Name.Length, StringComparison.Ordinal) is > 0 and var at
            ? field[..at] + name + field[(at + mark.Length)..]
            : field;

    private void WriteBookmark(Bookmark bookmark)
    {
        if (bookmark.Origin is not null)
        {
            return; // Al partir un párrafo no se repite: un nombre solo marca un sitio.
        }

        if (!bookmark.IsEnd)
        {
            var id = _openMarks[bookmark.Name] = NextId();
            _out.Write(MarkStart(id, bookmark.Name));
        }
        else if (_openMarks.Remove(bookmark.Name, out var id))
        {
            _out.Write(MarkEnd(id));
        }
    }

    private string MarkStart(long id, string name) =>
        string.Create(CultureInfo.InvariantCulture, $"<{Tag("bookmarkStart")} {Tag("id")}=\"{id}\" {Tag("name")}=\"{Escape.Attribute(_shared.MarkName(name))}\"/>");

    private string MarkEnd(long id) => string.Create(CultureInfo.InvariantCulture, $"<{Tag("bookmarkEnd")} {Tag("id")}=\"{id}\"/>");

    /// <summary>Estilo de carácter de los vínculos de Word.</summary>
    private const string LinkStyle = "Hyperlink";

    /// <summary>El estilo Hyperlink tal como lo añade Word a un documento que no lo tiene.</summary>
    private const string LinkStyleXml =
        "<w:style w:type=\"character\" w:styleId=\"Hyperlink\"><w:name w:val=\"Hyperlink\"/><w:basedOn w:val=\"DefaultParagraphFont\"/>"
        + "<w:uiPriority w:val=\"99\"/><w:unhideWhenUsed/><w:rPr><w:color w:val=\"0563C1\" w:themeColor=\"hyperlink\"/><w:u w:val=\"single\"/></w:rPr></w:style>";

    /// <summary>Pone el estilo Hyperlink, el primero de las propiedades de carácter según el esquema.</summary>
    private static XElement WithLinkStyle(XElement properties, bool add)
    {
        if (add && properties.Element(Ns + "rStyle") is null)
        {
            properties.AddFirst(new XElement(Ns + "rStyle", new XAttribute(Ns + "val", LinkStyle)));
        }

        return properties;
    }

    /// <summary>
    /// <c>styles.xml</c> con el estilo Hyperlink, si no lo tenía. Sin el estilo base, el vínculo se basa en el de
    /// párrafo por defecto igual: Word lo admite.
    /// </summary>
    private static string AddLinkStyle(string styles)
    {
        // El estilo va escrito con el prefijo w: habitual; con otro, se deja como estaba.
        if (!styles.Contains("xmlns:w=\"" + WordNames.Main + "\"", StringComparison.Ordinal)
            || styles.Contains("w:styleId=\"Hyperlink\"", StringComparison.Ordinal) || styles.LastIndexOf("</w:styles>", StringComparison.Ordinal) is not (>= 0 and var end))
        {
            return styles;
        }

        return styles.Insert(end, LinkStyleXml);
    }

    /// <summary>Verdadero si el vínculo de la cadena es nuevo: no viene del archivo.</summary>
    private static bool NewLink(Wrapper? wrapper)
    {
        for (; wrapper is not null; wrapper = wrapper.Outer)
        {
            if (wrapper.Kind == Wrapper.Link)
            {
                return wrapper.Origin is null;
            }
        }

        return false;
    }

    /// <summary>Apertura de un vínculo nuevo; <c>null</c> si no se sabe a dónde lleva.</summary>
    private string? LinkOpen(Wrapper wrapper)
    {
        if (wrapper is not { Kind: Wrapper.Link, Target: { Length: > 0 } target })
        {
            return null;
        }

        return target[0] == '#'
            ? $"<{Tag("hyperlink")} {Tag("anchor")}=\"{Escape.Attribute(_shared.MarkName(target[1..]))}\" {Tag("history")}=\"1\">"
            : $"<{Tag("hyperlink")} xmlns:r=\"{WordNames.Relationships}\" r:id=\"{_media.LinkFor(target)}\" {Tag("history")}=\"1\">";
    }

    // ---------------------------------------------------------------- Índice

    /// <summary>
    /// Busca los índices nuevos: los párrafos seguidos con la misma instrucción son el resultado de un solo campo, que se
    /// abre en el primero y se cierra en el último.
    /// </summary>
    private void FindContents(IReadOnlyList<Block> blocks)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is not Paragraph { Origin: null, Field: { } field } || FieldCode.Parse(field) is not { Name: FieldCode.Contents } code)
            {
                continue;
            }

            var end = i;
            while (end + 1 < blocks.Count && blocks[end + 1] is Paragraph { Origin: null } next && next.Field == field)
            {
                end++;
            }

            // El general va en el control «Tabla de contenido», con su título, para actualizarlo como en Word.
            var control = code.Value('c') is null;
            var first = blocks[i] is Paragraph { StyleId: Fields.ContentsHeading } && end > i ? i + 1 : i;
            for (var b = i; b <= end; b++)
            {
                _contents[blocks[b]] = (b == first, b == end, control);
            }

            _controls.Add(control ? blocks[i] : blocks[end]);
            i = end;
        }
    }

    /// <summary>Bloque con el que empieza cada control de índice.</summary>
    private readonly HashSet<Block> _controls = new(ReferenceEqualityComparer.Instance);

    private void OpenContents(Block block)
    {
        if (_contents.TryGetValue(block, out var place) && place.Control && _controls.Contains(block))
        {
            _out.Write($"<{Tag("sdt")}><{Tag("sdtPr")}><{Tag("docPartObj")}><{Tag("docPartGallery")} {Tag("val")}=\"Table of Contents\"/><{Tag("docPartUnique")}/></{Tag("docPartObj")}></{Tag("sdtPr")}><{Tag("sdtContent")}>");
        }
    }

    private void CloseContents(Block block)
    {
        if (_contents.TryGetValue(block, out var place) && place is { Control: true, Last: true })
        {
            _out.Write($"</{Tag("sdtContent")}></{Tag("sdt")}>");
        }
    }

    private void WriteFieldStart(Paragraph paragraph)
    {
        if (_contents.TryGetValue(paragraph, out var place) && place.First)
        {
            // Sin maquetar aún no hay números de página: Word los calcula al abrir.
            var dirty = paragraph.Inlines.LastOrDefault() is { Field: not null } page && page.PlainText.Length == 0 ? $" {Tag("dirty")}=\"true\"" : string.Empty;
            _out.Write($"<{Tag("r")}><{Tag("fldChar")} {Tag("fldCharType")}=\"begin\"{dirty}/></{Tag("r")}><{Tag("r")}><{Tag("instrText")} xml:space=\"preserve\"> {Escape.Text(paragraph.Field!)} </{Tag("instrText")}></{Tag("r")}><{Tag("r")}><{Tag("fldChar")} {Tag("fldCharType")}=\"separate\"/></{Tag("r")}>");
        }
    }

    private void WriteFieldEnd(Paragraph paragraph)
    {
        if (_contents.TryGetValue(paragraph, out var place) && place.Last)
        {
            _out.Write($"<{Tag("r")}><{Tag("fldChar")} {Tag("fldCharType")}=\"end\"/></{Tag("r")}>");
        }
    }

    // ---------------------------------------------------------------- Ecuaciones numeradas

    /// <summary>
    /// Ecuación nueva o editada. Las numeradas van en la matriz de ecuación que hace Word al escribir <c>#(1)</c>: el
    /// número queda a la derecha y es un campo que se puede citar.
    /// </summary>
    private void WriteEquation(Equation equation)
    {
        if (equation.Numbers.IsEmpty || !equation.Display)
        {
            _out.Write(LatexToOmml.Convert(equation.Latex, equation.Display));
            return;
        }

        _out.Write(LatexToOmml.Convert(equation.Latex, [.. equation.Numbers.Select(n => n is null ? null : NumberXml(n))]));
    }

    private string NumberXml(EquationNumber number)
    {
        const string W = $" xmlns:w=\"{WordNames.Main}\" xmlns:m=\"{OmmlToLatex.MathNamespace}\"";
        static string Text(string text) => $"<m:r{W}><m:rPr><m:sty m:val=\"p\"/></m:rPr><w:rPr><w:rFonts w:ascii=\"Cambria Math\" w:hAnsi=\"Cambria Math\"/></w:rPr><m:t>{Escape.Text(text)}</m:t></m:r>";
        static string Char(string type) => $"<m:r{W}><w:rPr><w:rFonts w:ascii=\"Cambria Math\" w:hAnsi=\"Cambria Math\"/></w:rPr><w:fldChar w:fldCharType=\"{type}\"/></m:r>";
        static string Field(string instruction, string result) =>
            Char("begin") + $"<m:r{W}><w:rPr><w:rFonts w:ascii=\"Cambria Math\" w:hAnsi=\"Cambria Math\"/></w:rPr><w:instrText xml:space=\"preserve\"> {instruction} </w:instrText></m:r>" + Char("separate") + Text(result) + Char("end");
        string Start(long id, string name) => string.Create(CultureInfo.InvariantCulture, $"<w:bookmarkStart{W} w:id=\"{id}\" w:name=\"{Escape.Attribute(_shared.MarkName(name))}\"/>");
        static string End(long id) => string.Create(CultureInfo.InvariantCulture, $"<w:bookmarkEnd{W} w:id=\"{id}\"/>");

        var body = number.Text;
        if (number.Automatic)
        {
            var count = number.Letter.Length > 0 && body.EndsWith(number.Letter, StringComparison.Ordinal) ? body[..^1] : body;
            var dot = number.Within > 0 ? count.LastIndexOf('.') : -1;
            var within = number.Within.ToString(CultureInfo.InvariantCulture);
            body = (dot > 0 ? Field($"STYLEREF {within} \\s", count[..dot]) + Text(".") : string.Empty)
                + Field($"SEQ {EquationSequence} {(number.Part > 1 ? "\\c" : "\\* ARABIC")}{(dot > 0 ? $" \\s {within}" : string.Empty)}", count[(dot + 1)..]);
            if (number.Group is { } group)
            {
                var id = NextId();
                body = Start(id, group) + body + End(id);
            }

            body += number.Letter.Length > 0 ? Text(number.Letter) : string.Empty;
        }
        else
        {
            body = Text(body);
        }

        if (number.Label is { } label)
        {
            var id = NextId();
            body = Start(id, label) + body + End(id);
        }

        return body;
    }

    /// <summary>Nombre con el que Word numera las ecuaciones.</summary>
    private const string EquationSequence = "Ecuación";

    // ---------------------------------------------------------------- Notas

    /// <summary>La llamada de una nota nueva. Su texto se escribe después, en la parte de notas.</summary>
    private void WriteNote(Note note)
    {
        var kind = note.AtEnd ? 1 : 0;
        var id = _shared.NextNote[kind]++;
        _shared.Notes[kind].Add((id, note));
        var name = note.AtEnd ? "endnoteReference" : "footnoteReference";
        var custom = note.Mark is { } mark ? $" {Tag("customMarkFollows")}=\"1\"" : string.Empty;
        _out.Write(string.Create(CultureInfo.InvariantCulture, $"<{Tag("r")}>{Raised()}<{Tag(name)}{custom} {Tag("id")}=\"{id}\"/>"));
        if (note.Mark is { } text)
        {
            WriteRunText(text, deleted: false);
        }

        _out.Write($"</{Tag("r")}>");
    }

    /// <summary>
    /// La llamada de una nota del archivo cuyo texto cambió: se copia tal cual, con su identificador, y el texto se
    /// reescribe después en su sitio de la parte de notas.
    /// </summary>
    private void WriteEditedNote(Note note, Origin origin)
    {
        var fragment = FragmentOf(origin);
        var call = _source.Slice(fragment.Whole).ToString();
        Write(fragment.Whole);
        if (NoteId().Match(call) is { Success: true } id)
        {
            _shared.Edited[note.AtEnd ? 1 : 0].Add((id.Groups[1].Value, note));
        }
    }

    [GeneratedRegex("(?:footnote|endnote)Reference\\b[^>]*?\\bid=\"(-?\\d+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex NoteId();

    private string Raised() => $"<{Tag("rPr")}><{Tag("vertAlign")} {Tag("val")}=\"superscript\"/></{Tag("rPr")}>";

    /// <summary>Escribe las notas nuevas: en la parte de notas que ya hay o en una nueva. Devuelve las partes reescritas.</summary>
    private static List<(string Part, string Xml, NewParts Media)> WriteNotes(Document document, DocxSource source, ZipArchive input, NewParts main, HashSet<string> entries, Shared shared, ref long drawingIds)
    {
        var written = new List<(string, string, NewParts)>();
        for (var kind = 0; kind < 2; kind++)
        {
            var notes = shared.Notes[kind];
            var edited = shared.Edited[kind];
            if (notes.Count == 0 && edited.Count == 0)
            {
                continue;
            }

            var name = Kinds[kind];
            var existing = shared.Parts[kind];
            var part = existing?.Part ?? main.AddPart($"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{name}s", name + "s.xml",
                $"application/vnd.openxmlformats-officedocument.wordprocessingml.{name}s+xml", []).Part;
            var media = NewParts.Read(input, part, entries);
            var current = existing?.Xml;
            foreach (var (id, note) in edited)
            {
                current = current is null ? null : Rewrite(current, id, note, ref drawingIds);
            }

            using var text = new StringWriter(CultureInfo.InvariantCulture);
            // Las notas no tienen origen aquí: se escriben con una instantánea vacía, de prefijo w.
            var writer = new DocxWriter(DocxReader.NewStorySource(source.Package, part, footer: false), text) { _media = media, _resources = document.Resources, _shared = shared, _nextDrawingId = drawingIds, _nextId = 0 };
            foreach (var (id, note) in notes)
            {
                text.Write(string.Create(CultureInfo.InvariantCulture, $"<w:{name} xmlns:w=\"{WordNames.Main}\" w:id=\"{id}\">"));
                writer._noteMark = writer.NoteMark(note, name);
                var blocks = note.Blocks.IsEmpty || note.Blocks[0] is not Paragraph ? note.Blocks.Insert(0, new Paragraph("FootnoteText", [])) : note.Blocks;
                writer.WriteGrouped(blocks, 0, blocks.Length, null, writer.WriteBlock);
                text.Write($"</w:{name}>");
            }

            drawingIds = writer._nextDrawingId ?? drawingIds;
            string xml;
            if (current is not null)
            {
                xml = current;
                xml = xml.Insert(xml.LastIndexOf("</", StringComparison.Ordinal), text.ToString());
            }
            else
            {
                // Word separa las notas del texto con estas dos líneas, que son notas con identificador propio.
                xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n<w:{name}s xmlns:w=\"{WordNames.Main}\">"
                    + $"<w:{name} w:type=\"separator\" w:id=\"-1\"><w:p><w:pPr><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/></w:pPr><w:r><w:separator/></w:r></w:p></w:{name}>"
                    + $"<w:{name} w:type=\"continuationSeparator\" w:id=\"0\"><w:p><w:pPr><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/></w:pPr><w:r><w:continuationSeparator/></w:r></w:p></w:{name}>"
                    + text + $"</w:{name}s>";
                main.SetContent(part, new UTF8Encoding(false).GetBytes(xml));
            }

            written.Add((part, xml, media));

            // Una nota editada se escribe con la instantánea de su parte: lo que no cambió de su texto sale igual.
            string Rewrite(string notesXml, string id, Note note, ref long ids)
            {
                using var one = new StringWriter(CultureInfo.InvariantCulture);
                var own = new DocxWriter((DocxSource)note.Source!, one) { _media = media, _resources = document.Resources, _shared = shared, _nextDrawingId = ids };
                one.Write($"<w:{name} xmlns:w=\"{WordNames.Main}\" w:id=\"{id}\">");
                if (note.Blocks.FirstOrDefault() is not { IsUnchanged: true })
                {
                    // Si el primer párrafo se copia entero, ya lleva su número.
                    own._noteMark = own.NoteMark(note, name);
                }

                var blocks = note.Blocks.IsEmpty || note.Blocks[0] is not Paragraph ? note.Blocks.Insert(0, new Paragraph("FootnoteText", [])) : note.Blocks;
                own.WriteGrouped(blocks, 0, blocks.Length, null, own.WriteBlock);
                one.Write($"</w:{name}>");
                ids = own._nextDrawingId ?? ids;
                var old = Regex.Match(notesXml, $"<(?<p>\\w+:|){name}\\b[^>]*?\\bid=\"{Regex.Escape(id)}\"[^>]*>.*?</\\k<p>{name}>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
                return old.Success ? notesXml.Remove(old.Index, old.Length).Insert(old.Index, one.ToString()) : notesXml;
            }
        }

        return written;
    }

    /// <summary>Número de la nota al principio de su texto: el campo de Word o la marca puesta a mano.</summary>
    private string NoteMark(Note note, string name) =>
        note.Mark is { } mark ? $"<w:r>{Raised()}<w:t>{Escape.Text(mark)}</w:t></w:r>" : $"<w:r>{Raised()}<w:{name}Ref/></w:r>";

    /// <summary>Marca que falta por escribir al principio de la nota: va en su primer párrafo.</summary>
    private string? _noteMark;

    private void WriteNoteMark()
    {
        if (_noteMark is not null)
        {
            _out.Write(_noteMark);
            _out.Write($"<{Tag("r")}><{Tag("t")} xml:space=\"preserve\"> </{Tag("t")}></{Tag("r")}>");
            _noteMark = null;
        }
    }
}
