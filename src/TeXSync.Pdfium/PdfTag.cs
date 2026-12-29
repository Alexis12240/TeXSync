using System.Runtime.InteropServices;
using System.Text;

namespace TeXSync.Pdfium;

/// <summary>
/// Una etiqueta de la estructura del PDF: qué es un trozo de la página para el programa que lo hizo. La llevan los que exporta
/// Word o LibreOffice y los de LaTeX etiquetado; muchos no llevan ninguna, y las de otros no son de fiar.
/// </summary>
/// <param name="type">Su clase entre las del formato (<c>P</c>, <c>H1</c>, <c>TD</c>), aunque el archivo le dé otro nombre.</param>
/// <param name="name">El nombre que le da el archivo.</param>
public sealed class PdfTag(string type, string name, PdfTag? parent)
{
    private readonly List<PdfTag?> _children = [];

    public string Type { get; } = type;

    public string Name { get; } = name;

    public PdfTag? Parent { get; } = parent;

    /// <summary>Las que tiene dentro, en orden; <c>null</c> en una sin nada en esta página, como una celda vacía.</summary>
    public IReadOnlyList<PdfTag?> Children => _children;

    /// <summary>El texto que sustituye a lo que se ve o, si no lo tiene, el que lo describe.</summary>
    public string? Text { get; private set; }

    /// <summary>La fórmula en MathML, que guarda Word.</summary>
    public string? MathMl { get; private set; }

    /// <summary>Las columnas y las filas que ocupa una celda.</summary>
    public (int Columns, int Rows) Span { get; private set; } = (1, 1);

    /// <summary>Ella misma y las que la contienen, de dentro afuera.</summary>
    public IEnumerable<PdfTag> Up
    {
        get
        {
            for (var tag = this; tag is not null; tag = tag.Parent)
            {
                yield return tag;
            }
        }
    }

    /// <summary>La etiqueta de cada trozo marcado de una página, por su número; vacío si no tiene.</summary>
    internal static unsafe Dictionary<int, PdfTag> Read(nint page)
    {
        const int most = 50_000, deepest = 64; // Un archivo dañado puede dar vueltas.
        var found = new Dictionary<int, PdfTag>();
        var tree = Native.FPDF_StructTree_GetForPage(page);
        if (tree == 0)
        {
            return found;
        }

        var count = 0;
        try
        {
            for (var i = 0; i < Native.FPDF_StructTree_CountChildren(tree); i++)
            {
                Add(Native.FPDF_StructTree_GetChildAtIndex(tree, i), null, 0);
            }
        }
        finally
        {
            Native.FPDF_StructTree_Close(tree);
        }

        return found;

        PdfTag? Add(nint element, PdfTag? parent, int depth)
        {
            if (element == 0 || depth > deepest || ++count > most)
            {
                return null;
            }

            string Word(Func<nint, nint, CULong, CULong> read) => Native.Text((buffer, length) => read(element, (nint)buffer, length), Encoding.Unicode);
            var type = Word((e, b, l) => Native.FPDF_StructElement_GetType(e, (byte*)b, l));
            var name = Word((e, b, l) => Native.FPDF_StructElement_GetRawType(e, (byte*)b, l));
            var tag = new PdfTag(type, name.Length > 0 ? name : type, parent);
            if (type is "Formula" or "Span" or "Figure")
            {
                var text = Word((e, b, l) => Native.FPDF_StructElement_GetActualText(e, (byte*)b, l));
                text = text.Length > 0 ? text : Word((e, b, l) => Native.FPDF_StructElement_GetAltText(e, (byte*)b, l));
                tag.Text = text.Length > 0 ? text : null;
            }

            if (type is "Formula" or "TD" or "TH")
            {
                Describe(tag, element);
            }

            for (var i = 0; i < Native.FPDF_StructElement_CountChildren(element); i++)
            {
                if (Native.FPDF_StructElement_GetChildMarkedContentID(element, i) is >= 0 and var mark)
                {
                    found.TryAdd(mark, tag);
                }
                else
                {
                    tag._children.Add(Add(Native.FPDF_StructElement_GetChildAtIndex(element, i), tag, depth + 1));
                }
            }

            return tag;
        }

        static void Describe(PdfTag tag, nint element)
        {
            for (var i = 0; i < Native.FPDF_StructElement_GetAttributeCount(element); i++)
            {
                var attribute = Native.FPDF_StructElement_GetAttributeAtIndex(element, i);
                int Number(string key)
                {
                    float value;
                    return Native.FPDF_StructElement_Attr_GetValue(attribute, key) is not 0 and var own && Native.FPDF_StructElement_Attr_GetNumberValue(own, &value) != 0 ? (int)Math.Clamp(value, 1, 1000) : 1;
                }

                if (tag.Type == "Formula")
                {
                    tag.MathMl ??= Native.FPDF_StructElement_Attr_GetValue(attribute, "MSFT_MathML") is not 0 and var math ? Text(math) : null;
                }
                else
                {
                    tag.Span = (Math.Max(tag.Span.Columns, Number("ColSpan")), Math.Max(tag.Span.Rows, Number("RowSpan")));
                }
            }
        }

        static string? Text(nint value)
        {
            CULong size;
            if (Native.FPDF_StructElement_Attr_GetStringValue(value, null, new CULong(0), &size) == 0 || size.Value is 0 or > 1 << 24)
            {
                return null;
            }

            var bytes = new byte[(int)size.Value];
            fixed (byte* first = bytes)
            {
                return Native.FPDF_StructElement_Attr_GetStringValue(value, first, size, &size) == 0 ? null : Encoding.Unicode.GetString(bytes).TrimEnd('\0');
            }
        }
    }
}
