using System.IO.Compression;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Editar el texto de un SmartArt, como en su panel de texto de Word: cambia en sus datos y en su dibujo.</summary>
public sealed class DiagramTextTests
{
    public DiagramTextTests() => Headless.Start();

    private const string Dgm = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    private const string Dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private static string Point(string id, string text) =>
        $"<dgm:pt modelId=\"{id}\"><dgm:prSet phldrT=\"[Texto]\"/><dgm:spPr/><dgm:t><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang=\"es-ES\"/><a:t>{text}</a:t></a:r></a:p></dgm:t></dgm:pt>";

    private static string Presentation(string id, string of) =>
        $"<dgm:pt modelId=\"{id}\" type=\"pres\"><dgm:prSet presAssocID=\"{of}\" presName=\"node\"/><dgm:spPr/></dgm:pt>";

    private static string PresOf(string id, string source, string shape, int order) =>
        $"<dgm:cxn modelId=\"{id}\" type=\"presOf\" srcId=\"{source}\" destId=\"{shape}\" srcOrd=\"{order}\" destOrd=\"0\"/>";

    private static string Shape(string id, int x, params string[] paragraphs) =>
        $"<dsp:sp modelId=\"{id}\"><dsp:nvSpPr><dsp:cNvPr id=\"0\" name=\"\"/><dsp:cNvSpPr/></dsp:nvSpPr><dsp:spPr><a:xfrm><a:off x=\"{x}\" y=\"0\"/><a:ext cx=\"1000000\" cy=\"600000\"/></a:xfrm>" +
        "<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val=\"4472C4\"/></a:solidFill></dsp:spPr>" +
        "<dsp:txBody><a:bodyPr/><a:lstStyle/>" + string.Concat(paragraphs.Select(p => $"<a:p><a:r><a:rPr lang=\"es-ES\" sz=\"1800\"/><a:t>{p}</a:t></a:r></a:p>")) + "</dsp:txBody></dsp:sp>";

    /// <summary>
    /// Un documento con un SmartArt de cuatro formas: dos con el texto de un elemento cada una, una con el de dos
    /// elementos y una cuyo texto no sale de ningún elemento (no se puede cambiar).
    /// </summary>
    private static byte[] WithDiagram()
    {
        var blank = Save(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun("Antes")])] });
        var data =
            $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><dgm:dataModel xmlns:dgm=\"{Dgm}\" xmlns:a=\"{A}\"><dgm:ptLst>" +
            "<dgm:pt modelId=\"{0}\" type=\"doc\"><dgm:prSet/><dgm:spPr/><dgm:t><a:bodyPr/><a:lstStyle/><a:p><a:endParaRPr lang=\"es-ES\"/></a:p></dgm:t></dgm:pt>" +
            Point("{1}", "Uno") + Point("{2}", "Dos") + Point("{3}", "Tres a") + Point("{4}", "Tres b") +
            Presentation("{P1}", "{1}") + Presentation("{P2}", "{2}") + Presentation("{P3}", "{3}") + Presentation("{P4}", "{0}") +
            "</dgm:ptLst><dgm:cxnLst>" +
            PresOf("{C1}", "{1}", "{P1}", 0) + PresOf("{C2}", "{2}", "{P2}", 0) + PresOf("{C4}", "{4}", "{P3}", 1) + PresOf("{C3}", "{3}", "{P3}", 0) +
            $"</dgm:cxnLst><dgm:bg/><dgm:whole/><dgm:extLst><a:ext uri=\"http://schemas.microsoft.com/office/drawing/2008/diagram\"><dsp:dataModelExt xmlns:dsp=\"{Dsp}\" relId=\"rIdDr\" minVer=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\"/></a:ext></dgm:extLst></dgm:dataModel>";
        var drawing =
            $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><dsp:drawing xmlns:dgm=\"{Dgm}\" xmlns:dsp=\"{Dsp}\" xmlns:a=\"{A}\"><dsp:spTree><dsp:nvGrpSpPr><dsp:cNvPr id=\"0\" name=\"\"/><dsp:cNvGrpSpPr/></dsp:nvGrpSpPr><dsp:grpSpPr/>" +
            Shape("{P1}", 0, "Uno") + Shape("{P2}", 1100000, "Dos") + Shape("{P3}", 2200000, "Tres a", "Tres b") + Shape("{P4}", 3300000, "Fijo") +
            "</dsp:spTree></dsp:drawing>";
        var inline =
            "<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\"><wp:extent cx=\"4400000\" cy=\"600000\"/><wp:docPr id=\"7\" name=\"Diagrama 7\"/><wp:cNvGraphicFramePr/>" +
            $"<a:graphic xmlns:a=\"{A}\"><a:graphicData uri=\"{Dgm}\"><dgm:relIds xmlns:dgm=\"{Dgm}\" xmlns:r=\"{R}\" r:dm=\"rIdDm\" r:lo=\"rIdLo\" r:qs=\"rIdQs\" r:cs=\"rIdCs\"/></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";

        var document = DocumentXml(blank);
        var paragraphEnd = document.IndexOf("</w:p>", StringComparison.Ordinal);
        var package = WithDocumentXml(blank, document.Insert(paragraphEnd, inline));
        using var output = new MemoryStream();
        output.Write(package);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            void Put(string name, string text)
            {
                zip.GetEntry(name)?.Delete();
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }

            string Read(string name)
            {
                using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
                return reader.ReadToEnd();
            }

            Put("word/diagrams/data1.xml", data);
            Put("word/diagrams/drawing1.xml", drawing);
            Put("word/diagrams/layout1.xml", $"<dgm:layoutDef xmlns:dgm=\"{Dgm}\" uniqueId=\"urn:microsoft.com/office/officeart/2005/8/layout/default\"/>");
            Put("word/diagrams/quickStyle1.xml", $"<dgm:styleDef xmlns:dgm=\"{Dgm}\" uniqueId=\"urn:microsoft.com/office/officeart/2005/8/quickstyle/simple1\"/>");
            Put("word/diagrams/colors1.xml", $"<dgm:colorsDef xmlns:dgm=\"{Dgm}\" uniqueId=\"urn:microsoft.com/office/officeart/2005/8/colors/accent1_2\"/>");
            var rels = Read("word/_rels/document.xml.rels");
            const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            Put("word/_rels/document.xml.rels", rels.Replace("</Relationships>",
                $"<Relationship Id=\"rIdDm\" Type=\"{Office}/diagramData\" Target=\"diagrams/data1.xml\"/>" +
                $"<Relationship Id=\"rIdLo\" Type=\"{Office}/diagramLayout\" Target=\"diagrams/layout1.xml\"/>" +
                $"<Relationship Id=\"rIdQs\" Type=\"{Office}/diagramQuickStyle\" Target=\"diagrams/quickStyle1.xml\"/>" +
                $"<Relationship Id=\"rIdCs\" Type=\"{Office}/diagramColors\" Target=\"diagrams/colors1.xml\"/>" +
                "<Relationship Id=\"rIdDr\" Type=\"http://schemas.microsoft.com/office/2007/relationships/diagramDrawing\" Target=\"diagrams/drawing1.xml\"/></Relationships>", StringComparison.Ordinal));
            var types = Read("[Content_Types].xml");
            Put("[Content_Types].xml", types.Replace("</Types>",
                "<Override PartName=\"/word/diagrams/data1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.diagramData+xml\"/>" +
                "<Override PartName=\"/word/diagrams/layout1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.diagramLayout+xml\"/>" +
                "<Override PartName=\"/word/diagrams/quickStyle1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.diagramStyle+xml\"/>" +
                "<Override PartName=\"/word/diagrams/colors1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.diagramColors+xml\"/>" +
                "<Override PartName=\"/word/diagrams/drawing1.xml\" ContentType=\"application/vnd.ms-office.drawingml.diagramDrawing+xml\"/></Types>", StringComparison.Ordinal));
        }

        return output.ToArray();
    }

    private static string Part(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static Shape OnlyDiagram(Document document) =>
        document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().Single(s => !s.Diagram.IsEmpty);

    [Fact]
    public void The_text_of_a_smartart_is_changed_in_its_data_and_its_drawing()
    {
        var package = WithDiagram();
        var loaded = Load(package);
        var diagram = OnlyDiagram(loaded);
        Assert.Equal(["Uno", "Dos", "Tres a", "Tres b"], diagram.DiagramText);
        Assert.True(diagram.Diagram[3].TextLocked);

        var editor = new DocumentEditor(loaded);
        var box = editor.Pages[0].Items.OfType<ShapePrimitive>().Single().Box;
        editor.Press(0, box.Center, extend: false);
        editor.Release();
        Assert.Equal(diagram.DiagramText, editor.CurrentDiagramText);
        editor.SetDiagramText(["Uno!", "Dos", "Tres A", "Tres b"]);

        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        var data = Part(saved, "word/diagrams/data1.xml");
        var drawing = Part(saved, "word/diagrams/drawing1.xml");
        Assert.Contains(">Uno!<", data, StringComparison.Ordinal);
        Assert.Contains(">Tres A<", data, StringComparison.Ordinal);
        Assert.DoesNotContain(">Tres a<", data, StringComparison.Ordinal);
        Assert.Contains(">Uno!<", drawing, StringComparison.Ordinal);
        Assert.Contains(">Tres A<", drawing, StringComparison.Ordinal);
        Assert.Contains(">Fijo<", drawing, StringComparison.Ordinal);
        Assert.Contains("sz=\"1800\"", drawing, StringComparison.Ordinal);

        var reloaded = OnlyDiagram(Load(saved));
        Assert.Equal(["Uno!", "Dos", "Tres A", "Tres b"], reloaded.DiagramText);
        Assert.Equal(saved, Save(Load(saved)));
        Assert.Equal(Part(package, "word/diagrams/layout1.xml"), Part(saved, "word/diagrams/layout1.xml"));
    }
}
