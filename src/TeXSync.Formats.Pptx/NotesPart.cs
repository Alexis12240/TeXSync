using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace TeXSync.Formats.Pptx;

/// <summary>La página de notas de una diapositiva del archivo (<c>ppt/notesSlides/notesSlide1.xml</c>).</summary>
internal sealed class NotesPart
{
    private static readonly XNamespace P = PptxNames.Main;
    private static readonly XNamespace A = OfficeNames.Drawing;

    private readonly string _xml;
    private readonly bool _bom;
    private readonly XElement _root;

    /// <summary>El cuadro con el texto; las demás formas son la miniatura, la fecha y el número.</summary>
    private readonly XElement? _body;

    private NotesPart(string name, byte[] bytes)
    {
        Name = name;
        _bom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        _xml = Encoding.UTF8.GetString(bytes, _bom ? 3 : 0, bytes.Length - (_bom ? 3 : 0));
        _root = XmlSpans.LoadWithSpans(_xml);
        _body = _root.Descendants(P + "sp").FirstOrDefault(s => (string?)PptxNames.Placeholder(s)?.Attribute("type") == "body")?.Element(P + "txBody");
        Text = string.Join('\n', Paragraphs.Select(TextOf));
    }

    public string Name { get; }

    /// <summary>Su texto, con un párrafo por línea.</summary>
    public string Text { get; }

    private IEnumerable<XElement> Paragraphs => _body?.Elements(A + "p") ?? [];

    public static NotesPart? Read(ZipArchive zip, string name) =>
        PackageIndex.Entry(zip, name) is { } entry ? new NotesPart(name, PackageIndex.ReadBytes(zip, entry)) : null;

    private static string TextOf(XElement paragraph) => string.Concat(paragraph.Elements().Select(e =>
        e.Name == A + "br" ? "\n" : e.Name == A + "r" || e.Name == A + "fld" ? (string?)e.Element(A + "t") : null));

    /// <summary>La parte con otro texto. Los párrafos del principio y del final que no cambian se quedan como estaban, con su formato.</summary>
    public byte[] With(string text)
    {
        var edits = new TextEdits(_xml);
        if (_body is null)
        {
            var tree = _root.Element(P + "cSld")!.Element(P + "spTree")!;
            var last = _root.Descendants().Where(e => e.Name.LocalName == "cNvPr").Max(e => (int?)e.Attribute("id")) ?? 1;
            var at = tree.Element(P + "extLst") is { } extensions ? XmlSpans.Of(extensions).Start : XmlSpans.Of(tree).CloseStart;
            edits.Replace(at, at, Fragments.Declare(NotesPages.Body(last + 1, text, null), tree));
        }
        else
        {
            var paragraphs = Paragraphs.ToList();
            var (first, end) = (0, paragraphs.Count);
            var rest = text;
            while (first < end - 1 && rest.StartsWith(TextOf(paragraphs[first]) + "\n", StringComparison.Ordinal))
            {
                rest = rest[(TextOf(paragraphs[first++]).Length + 1)..];
            }

            while (end - 1 > first && rest.EndsWith("\n" + TextOf(paragraphs[end - 1]), StringComparison.Ordinal))
            {
                rest = rest[..^(TextOf(paragraphs[--end]).Length + 1)];
            }

            // Lo nuevo sigue con la letra y el párrafo de lo que sustituye.
            var model = paragraphs.ElementAtOrDefault(first);
            string Kept(XElement? element, string name) => element is null ? string.Empty : Fragments.Write(new XElement(A + name, element.Attributes().Where(a => !a.IsNamespaceDeclaration), element.Nodes()), _body);
            var format = Kept(model?.Element(A + "pPr"), "pPr");
            var letter = Kept(model?.Element(A + "r")?.Element(A + "rPr") ?? model?.Element(A + "endParaRPr"), "rPr");
            var written = string.Concat(rest.Split('\n').Select(l => Fragments.Declare(NotesPages.Paragraph(l, format, letter), _body)));
            if (model is null)
            {
                edits.Replace(XmlSpans.Of(_body).CloseStart, XmlSpans.Of(_body).CloseStart, written);
            }
            else
            {
                edits.Replace(XmlSpans.Of(model).Start, XmlSpans.Of(paragraphs[end - 1]).End, written);
            }
        }

        var bytes = Encoding.UTF8.GetBytes(edits.Apply(0, _xml.Length));
        return _bom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes;
    }
}
