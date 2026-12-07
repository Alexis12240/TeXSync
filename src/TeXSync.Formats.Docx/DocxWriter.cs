using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Escribe un documento sobre el paquete del que vino. Cada nodo sin cambios se copia byte a byte
/// desde el XML original; solo los nodos editados se generan, conservando sus atributos y propiedades.
/// El resto de partes del paquete (estilos, imágenes, encabezados...) se copian sin tocar.
/// </summary>
internal sealed class DocxWriter
{
    private readonly DocxSource _source;
    private readonly TextWriter _out;

    private DocxWriter(DocxSource source, TextWriter output)
    {
        _source = source;
        _out = output;
    }

    public static void Export(Document document, Stream output)
    {
        if (document.Source is not DocxSource source)
        {
            throw new NotSupportedException("Crear un .docx desde cero llega con las vistas bidireccionales; este documento no viene de un .docx.");
        }

        if (IsUntouched(document, source))
        {
            output.Write(source.Package);
            return;
        }

        using var input = new ZipArchive(new MemoryStream(source.Package, writable: false), ZipArchiveMode.Read);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var entry in input.Entries)
        {
            var copy = zip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            copy.LastWriteTime = entry.LastWriteTime;
            using var target = copy.Open();
            if (entry.FullName == source.DocumentPartName)
            {
                using var writer = new StreamWriter(target, new UTF8Encoding(source.HadBom), bufferSize: 1 << 16);
                new DocxWriter(source, writer).WriteDocument(document);
            }
            else
            {
                using var stream = entry.Open();
                stream.CopyTo(target);
            }
        }
    }

    private static bool IsUntouched(Document document, DocxSource source)
    {
        if (document.Blocks.Length != source.BlockKeys.Count)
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

    private void WriteDocument(Document document)
    {
        Write(_source.Head);
        foreach (var block in document.Blocks)
        {
            WriteBlock(block);
        }

        Write(_source.Tail);
    }

    private void WriteBlock(Block block)
    {
        if (block.IsUnchanged)
        {
            Write(FragmentOf(block.Origin!).Whole);
            return;
        }

        switch (block)
        {
            case Paragraph paragraph:
                WriteParagraph(paragraph);
                break;
            case PreservedBlock preserved:
                throw new InvalidOperationException($"El bloque conservado '{preserved.Kind}' no viene de este archivo.");
            default:
                throw new NotSupportedException($"Tipo de bloque desconocido: {block.GetType().Name}.");
        }
    }

    private void WriteParagraph(Paragraph paragraph)
    {
        var w = _source.W;
        var fragment = paragraph.Origin is { } origin ? FragmentOf(origin) : null;
        var selfClosing = WriteOpenTag(fragment, "p");

        if (fragment?.Properties is { } properties)
        {
            if (paragraph.StyleId == fragment.StyleId)
            {
                Write(properties);
            }
            else
            {
                _out.Write(EditProperties(properties, element => SetParagraphStyle(element, paragraph.StyleId)));
            }
        }
        else if (paragraph.StyleId is { } style)
        {
            _out.Write($"<{w}:pPr><{w}:pStyle {w}:val=\"{Escape.Attribute(style)}\"/></{w}:pPr>");
        }

        foreach (var inline in paragraph.Inlines)
        {
            WriteInline(inline);
        }

        if (fragment is null || selfClosing)
        {
            _out.Write($"</{w}:p>");
        }
        else
        {
            Write(fragment.Close);
        }
    }

    private void WriteInline(Inline inline)
    {
        if (inline.IsUnchanged)
        {
            Write(FragmentOf(inline.Origin!).Whole);
            return;
        }

        switch (inline)
        {
            case TextRun run:
                WriteRun(run);
                break;
            case PreservedInline preserved:
                throw new InvalidOperationException($"El elemento conservado '{preserved.Kind}' no viene de este archivo.");
            default:
                throw new NotSupportedException($"Tipo en línea desconocido: {inline.GetType().Name}.");
        }
    }

    private void WriteRun(TextRun run)
    {
        var w = _source.W;
        var fragment = run.Origin is { } origin ? FragmentOf(origin) : null;
        WriteOpenTag(fragment, "r");

        if (fragment?.Properties is { } properties)
        {
            if (run.Format == fragment.Format)
            {
                Write(properties);
            }
            else
            {
                _out.Write(EditProperties(properties, element => ApplyFormat(element, fragment.Format, run.Format)));
            }
        }
        else if (run.Format != default)
        {
            _out.Write($"<{w}:rPr>");
            if (run.Format.Bold)
            {
                _out.Write($"<{w}:b/>");
            }

            if (run.Format.Italic)
            {
                _out.Write($"<{w}:i/>");
            }

            if (run.Format.Underline)
            {
                _out.Write($"<{w}:u {w}:val=\"single\"/>");
            }

            _out.Write($"</{w}:rPr>");
        }

        WriteRunText(run.Text);
        _out.Write($"</{w}:r>");
    }

    /// <summary>Escribe el texto; tabuladores y saltos de línea son elementos propios en WordprocessingML.</summary>
    private void WriteRunText(string text)
    {
        var w = _source.W;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not ('\t' or '\n'))
            {
                continue;
            }

            if (i > start)
            {
                var piece = text[start..i];
                var preserve = char.IsWhiteSpace(piece[0]) || char.IsWhiteSpace(piece[^1]) ? " xml:space=\"preserve\"" : string.Empty;
                _out.Write($"<{w}:t{preserve}>{Escape.Text(piece)}</{w}:t>");
            }

            if (i < text.Length)
            {
                _out.Write(text[i] == '\t' ? $"<{w}:tab/>" : $"<{w}:br/>");
            }

            start = i + 1;
        }
    }

    /// <summary>Escribe la etiqueta de apertura original (con rsid y demás) o una nueva. Devuelve si era autocerrada.</summary>
    private bool WriteOpenTag(Fragment? fragment, string localName)
    {
        if (fragment is null)
        {
            _out.Write($"<{_source.W}:{localName}>");
            return false;
        }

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

    private static void SetParagraphStyle(XElement properties, string? styleId)
    {
        XNamespace ns = WordNames.Main;
        var current = properties.Element(ns + "pStyle");
        if (styleId is null)
        {
            current?.Remove();
        }
        else if (current is not null)
        {
            current.SetAttributeValue(ns + "val", styleId);
        }
        else
        {
            properties.AddFirst(new XElement(ns + "pStyle", new XAttribute(ns + "val", styleId)));
        }
    }

    private static void ApplyFormat(XElement properties, RunFormat before, RunFormat after)
    {
        if (before.Bold != after.Bold)
        {
            SetToggle(properties, "b", after.Bold ? null : "skip");
        }

        if (before.Italic != after.Italic)
        {
            SetToggle(properties, "i", after.Italic ? null : "skip");
        }

        if (before.Underline != after.Underline)
        {
            SetToggle(properties, "u", after.Underline ? "single" : "skip");
        }
    }

    /// <summary>Activa (con el valor dado) o quita una propiedad de <c>w:rPr</c> respetando el orden del esquema.</summary>
    private static void SetToggle(XElement properties, string localName, string? value)
    {
        XNamespace ns = WordNames.Main;
        properties.Element(ns + localName)?.Remove();
        if (value == "skip")
        {
            return;
        }

        var element = new XElement(ns + localName);
        if (value is not null)
        {
            element.SetAttributeValue(ns + "val", value);
        }

        var order = Array.IndexOf(WordNames.RunPropertyOrder, localName);
        var next = properties.Elements().FirstOrDefault(e =>
            e.Name.Namespace == ns && Array.IndexOf(WordNames.RunPropertyOrder, e.Name.LocalName) > order);
        if (next is null)
        {
            properties.Add(element);
        }
        else
        {
            next.AddBeforeSelf(element);
        }
    }

    /// <summary>
    /// Edita un fragmento de propiedades. Se interpreta dentro de un contenedor con los espacios de nombres
    /// de la raíz original, para que al serializarlo conserve los mismos prefijos sin redeclararlos.
    /// </summary>
    private string EditProperties(Range range, Action<XElement> edit)
    {
        var wrapper = XElement.Parse($"<x{_source.RootNamespaces}>{_source.Slice(range)}</x>", LoadOptions.PreserveWhitespace);
        edit((XElement)wrapper.FirstNode!);
        var text = wrapper.ToString(SaveOptions.DisableFormatting);
        var start = text.IndexOf('>', StringComparison.Ordinal) + 1;
        return text[start..text.LastIndexOf("</x>", StringComparison.Ordinal)];
    }

    private Fragment FragmentOf(Origin origin) => _source.Fragments[origin.Key];

    private void Write(Range range) => _out.Write(_source.Slice(range));
}
