using System.Xml.Linq;
using TeXSync.Formats.Docx;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Tests;

public sealed class SchemaOrderTests
{
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace W14 = "http://schemas.microsoft.com/office/word/2010/wordml";

    private static string Names(XElement parent) => string.Join(",", parent.Elements().Select(e => e.Name.LocalName));

    [Fact]
    public void Inserts_run_properties_in_schema_order()
    {
        var rPr = new XElement(Ns + "rPr", new XElement(Ns + "rFonts"), new XElement(Ns + "color"), new XElement(Ns + "sz"), new XElement(W14 + "ligatures"));

        SchemaOrder.Set<W.RunProperties>(rPr, Ns + "b", new XElement(Ns + "b"));
        SchemaOrder.Set<W.RunProperties>(rPr, Ns + "u", new XElement(Ns + "u"));
        SchemaOrder.Set<W.RunProperties>(rPr, Ns + "rStyle", new XElement(Ns + "rStyle"));

        Assert.Equal("rStyle,rFonts,b,color,sz,u,ligatures", Names(rPr));
    }

    [Fact]
    public void Replaces_and_removes_an_existing_child()
    {
        var pPr = new XElement(Ns + "pPr", new XElement(Ns + "pStyle"), new XElement(Ns + "jc", new XAttribute(Ns + "val", "left")));

        SchemaOrder.Set<W.ParagraphProperties>(pPr, Ns + "jc", new XElement(Ns + "jc", new XAttribute(Ns + "val", "center")));
        SchemaOrder.Set<W.ParagraphProperties>(pPr, Ns + "spacing", new XElement(Ns + "spacing"));
        SchemaOrder.Set<W.ParagraphProperties>(pPr, Ns + "pStyle", null);

        Assert.Equal("spacing,jc", Names(pPr));
        Assert.Equal("center", pPr.Element(Ns + "jc")!.Attribute(Ns + "val")!.Value);
    }

    [Fact]
    public void Unknown_children_keep_their_place_and_do_not_block()
    {
        var sectPr = new XElement(Ns + "sectPr", new XElement(Ns + "pgSz"), new XElement("{urn:otro}cosa"), new XElement(Ns + "docGrid"));

        SchemaOrder.Set<W.SectionProperties>(sectPr, Ns + "pgMar", new XElement(Ns + "pgMar"));
        SchemaOrder.Set<W.SectionProperties>(sectPr, Ns + "titlePg", new XElement(Ns + "titlePg"));

        Assert.Equal("pgSz,cosa,pgMar,titlePg,docGrid", Names(sectPr));
        Assert.Equal([0, -1], SchemaOrder.Ranks<W.SectionProperties>([Ns + "pgSz", "{urn:otro}cosa"]));
    }

    [Fact]
    public void Orders_settings_and_cell_borders()
    {
        var settings = new XElement(Ns + "settings", new XElement(Ns + "zoom"), new XElement(Ns + "defaultTabStop"), new XElement(Ns + "characterSpacingControl"), new XElement(Ns + "compat"));

        SchemaOrder.Set<W.Settings>(settings, Ns + "evenAndOddHeaders", new XElement(Ns + "evenAndOddHeaders"));
        SchemaOrder.Set<W.Settings>(settings, Ns + "autoHyphenation", new XElement(Ns + "autoHyphenation"));

        Assert.Equal("zoom,defaultTabStop,autoHyphenation,evenAndOddHeaders,characterSpacingControl,compat", Names(settings));
        Assert.Equal([1, 0, 2], SchemaOrder.Ranks<W.TableCellBorders>([Ns + "bottom", Ns + "top", Ns + "insideH"]));
    }
}
