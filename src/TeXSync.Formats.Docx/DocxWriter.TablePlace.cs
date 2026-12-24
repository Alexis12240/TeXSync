using System.Xml.Linq;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>El sitio de una tabla que no viene de Word: cómo se alinea en la página, su sangría y el aire de sus celdas.</summary>
internal sealed partial class DocxWriter
{
    private static void ApplyPlace(XElement properties, Table table)
    {
        XElement Twips(string name, Length length) => new(Ns + name, new XAttribute(Ns + "w", Measures.ToTwips(length)), new XAttribute(Ns + "type", "dxa"));
        if (table.Alignment is ParagraphAlignment.Center or ParagraphAlignment.Right)
        {
            Set<W.TableProperties>(properties, "jc", Val("jc", table.Alignment == ParagraphAlignment.Center ? "center" : "right"));
        }
        else if (table.Indent != Length.Zero)
        {
            Set<W.TableProperties>(properties, "tblInd", Twips("tblInd", table.Indent));
        }

        var margins = new[] { ("top", table.Margins.Top), ("left", table.Margins.Left), ("bottom", table.Margins.Bottom), ("right", table.Margins.Right) };
        if (margins.Any(m => m.Item2 is not null))
        {
            Set<W.TableProperties>(properties, "tblCellMar", new XElement(Ns + "tblCellMar", margins.Where(m => m.Item2 is not null).Select(m => Twips(m.Item1, m.Item2!.Value))));
        }
    }
}
