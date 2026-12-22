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

    /// <summary>Una lista de bloques (la de Word por defecto) con Uno a Cinco, hecha y guardada en Word.</summary>
    private static byte[] FromWord()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(folder.FullName, "tests", "smartart")))
        {
            folder = folder.Parent!;
        }

        return File.ReadAllBytes(Path.Combine(folder.FullName, "tests", "smartart", "lista-de-word.docx"));
    }

    private static DocumentEditor Selected(Document document)
    {
        var editor = new DocumentEditor(document);
        var box = editor.Pages[0].Items.OfType<ShapePrimitive>().First(s => s.Box.Width > 100).Box;
        editor.Press(0, box.Center, extend: false);
        editor.Release();
        return editor;
    }

    private static System.Xml.Linq.XElement Xml(byte[] package, string name) => System.Xml.Linq.XElement.Parse(Part(package, name));

    /// <summary>Lo que Word necesita en los datos: un punto y una conexión por elemento y sus presentaciones bien contadas.</summary>
    /// <param name="saved">El documento guardado.</param>
    /// <param name="texts">Los textos de los elementos, en su orden.</param>
    /// <param name="number">El número de sus partes: «1» las de Word y nada las de un SmartArt nuevo.</param>
    /// <param name="spacers">
    /// Si entre cada dos elementos va su separador (el <c>sibTrans</c> de la lista). Al crecer desde un solo elemento no
    /// hay ninguno que copiar: Word los pone al abrirlo.
    /// </param>
    private static void AssertConsistent(byte[] saved, string[] texts, bool spacers = true, string number = "1")
    {
        System.Xml.Linq.XNamespace dgm = Dgm, dsp = Dsp, a = A;
        var data = Xml(saved, $"word/diagrams/data{number}.xml");
        var points = data.Descendants(dgm + "pt").ToList();
        var ids = points.Select(p => (string)p.Attribute("modelId")!).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        var document = points.Single(p => (string?)p.Attribute("type") == "doc");
        var children = data.Descendants(dgm + "cxn").Where(c => c.Attribute("type") is null).OrderBy(c => (int)c.Attribute("srcOrd")!).ToList();
        Assert.All(children, c => Assert.Equal((string?)document.Attribute("modelId"), (string?)c.Attribute("srcId")));
        Assert.Equal(Enumerable.Range(0, texts.Length).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)), children.Select(c => (string)c.Attribute("srcOrd")!));
        var nodes = children.Select(c => points.Single(p => (string?)p.Attribute("modelId") == (string?)c.Attribute("destId"))).ToList();
        Assert.Equal(texts, nodes.Select(p => string.Concat(p.Descendants(a + "t").Select(t => t.Value))));
        foreach (var c in data.Descendants(dgm + "cxn"))
        {
            Assert.Contains((string)c.Attribute("srcId")!, ids);
            Assert.Contains((string)c.Attribute("destId")!, ids);
            foreach (var name in new[] { "parTransId", "sibTransId" })
            {
                if ((string?)c.Attribute(name) is { } trans)
                {
                    Assert.Equal((string?)c.Attribute("modelId"), (string?)points.Single(p => (string?)p.Attribute("modelId") == trans).Attribute("cxnId"));
                }
            }
        }

        var presented = points.Where(p => (string?)p.Element(dgm + "prSet")?.Attribute("presName") == "node").ToList();
        Assert.Equal(texts.Length, presented.Count);
        Assert.All(presented, p => Assert.Equal(texts.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), (string?)p.Element(dgm + "prSet")!.Attribute("presStyleCnt")));
        Assert.Equal(spacers ? texts.Length - 1 : 0, points.Count(p => (string?)p.Element(dgm + "prSet")?.Attribute("presName") == "sibTrans"));
        var order = data.Descendants(dgm + "cxn").Where(c => (string?)c.Attribute("type") == "presParOf").OrderBy(c => (int)c.Attribute("srcOrd")!)
            .Select(c => (string?)points.Single(p => (string?)p.Attribute("modelId") == (string?)c.Attribute("destId")).Element(dgm + "prSet")!.Attribute("presName")).ToList();
        Assert.Equal(spacers ? Enumerable.Range(0, (2 * texts.Length) - 1).Select(i => i % 2 == 0 ? "node" : "sibTrans") : texts.Select(_ => "node"), order);

        var drawing = Xml(saved, $"word/diagrams/drawing{number}.xml");
        var shapes = drawing.Descendants(dsp + "sp").ToList();
        Assert.Equal(texts, shapes.Select(sp => string.Concat(sp.Descendants(a + "t").Select(t => t.Value))));
        Assert.All(shapes, sp => Assert.Contains((string)sp.Attribute("modelId")!, presented.Select(p => (string)p.Attribute("modelId")!)));
    }

    [Fact]
    public void The_text_of_a_smartart_made_in_word_is_read_and_changed()
    {
        var package = FromWord();
        var editor = Selected(Load(package));
        Assert.Equal(["Uno", "Dos", "Tres", "Cuatro", "Cinco"], editor.CurrentDiagramText);
        Assert.True(editor.CanChangeDiagramItems);
        editor.SetDiagramText(["Uno", "Dos con más texto", "Tres", "Cuatro", "Cinco"]);

        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        AssertConsistent(saved, ["Uno", "Dos con más texto", "Tres", "Cuatro", "Cinco"]);
        Assert.Equal(Part(package, "word/diagrams/layout1.xml"), Part(saved, "word/diagrams/layout1.xml"));
        Assert.Equal(saved, Save(Load(saved)));
    }

    [Fact]
    public void An_item_added_to_a_smartart_made_in_word_copies_the_last_one()
    {
        var package = FromWord();
        var editor = Selected(Load(package));
        string[] texts = ["Uno", "Dos", "Tres", "Cuatro", "Cinco", "Seis", "Siete"];
        editor.SetDiagramText(texts);
        Assert.Equal(texts, editor.CurrentDiagramText);

        var diagram = OnlyDiagram(editor.Whole);
        Assert.Equal(7, diagram.Diagram.Length);
        Assert.All(diagram.Diagram, s =>
        {
            Assert.InRange(s.X.Emu, 0, diagram.Width.Emu - s.Width.Emu);
            Assert.InRange(s.Y.Emu, 0, diagram.Height.Emu - s.Height.Emu);
        });

        // Las formas no se tapan unas a otras y son todas del mismo tamaño, algo menores que antes para caber.
        var boxes = diagram.Diagram.Select(s => (s.X.Emu, s.Y.Emu, s.Width.Emu, s.Height.Emu)).ToList();
        Assert.Single(boxes.Select(b => (b.Item3, b.Item4)).Distinct());
        Assert.True(boxes[0].Item3 < OnlyDiagram(Load(package)).Diagram[0].Width.Emu);
        for (var i = 0; i < boxes.Count; i++)
        {
            for (var j = i + 1; j < boxes.Count; j++)
            {
                Assert.False(boxes[i].Item1 < boxes[j].Item1 + boxes[j].Item3 && boxes[j].Item1 < boxes[i].Item1 + boxes[i].Item3
                    && boxes[i].Item2 < boxes[j].Item2 + boxes[j].Item4 && boxes[j].Item2 < boxes[i].Item2 + boxes[i].Item4);
            }
        }

        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        AssertConsistent(saved, texts);
        var reloaded = Selected(Load(saved));
        Assert.Equal(texts, reloaded.CurrentDiagramText);
        Assert.True(reloaded.CanChangeDiagramItems);
        Assert.Equal(saved, Save(Load(saved)));
    }

    [Fact]
    public void Items_removed_from_a_smartart_take_everything_of_theirs_with_them()
    {
        var editor = Selected(Load(FromWord()));
        editor.SetDiagramText(["Uno", string.Empty, "Tres", "Cuatro final"]);
        Assert.Equal(["Uno", "Tres", "Cuatro final"], editor.CurrentDiagramText);

        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        AssertConsistent(saved, ["Uno", "Tres", "Cuatro final"]);
        Assert.DoesNotContain(">Dos<", Part(saved, "word/diagrams/data1.xml"), StringComparison.Ordinal);
        Assert.DoesNotContain(">Cinco<", Part(saved, "word/diagrams/drawing1.xml"), StringComparison.Ordinal);

        var again = Selected(Load(saved));
        again.SetDiagramText(["Solo"]);
        var single = Save(again.Whole);
        Assert.Empty(SchemaErrorList(single));
        AssertConsistent(single, ["Solo"]);
        var grown = Selected(Load(single));
        grown.SetDiagramText(["Solo", "Otro", "Y otro"]);
        AssertConsistent(Save(grown.Whole), ["Solo", "Otro", "Y otro"], spacers: false);
    }

    [Fact]
    public void A_smartart_whose_shapes_are_not_one_per_item_only_changes_its_text()
    {
        var editor = Selected(Load(WithDiagram()));
        Assert.False(editor.CanChangeDiagramItems);
        editor.SetDiagramText(["Uno", "Dos"]);
        Assert.Equal(["Uno", "Dos", "Tres a", "Tres b"], editor.CurrentDiagramText);
        editor.SetDiagramText(["Uno", "", "Tres a", "Tres b"]);
        Assert.Equal(["Uno", "", "Tres a", "Tres b"], editor.CurrentDiagramText);
    }

    [Fact]
    public void A_new_smartart_is_a_list_of_blocks_that_word_can_open_and_change()
    {
        string[] texts = ["Primero", "Segundo", "Tercero"];
        var shape = Editing.NewSmartArt(texts);
        Assert.Equal(texts, shape.DiagramText);
        Assert.True(shape.CanChangeDiagramItems);
        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX"));
        editor.InsertShape(shape);

        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        AssertConsistent(saved, texts, number: string.Empty);
        Assert.Contains("layout/default", Part(saved, "word/diagrams/layout.xml"), StringComparison.Ordinal);
        Assert.Contains("diagramDrawing", Part(saved, "word/_rels/document.xml.rels"), StringComparison.Ordinal);
        Assert.Contains("diagramColors+xml", Part(saved, "[Content_Types].xml"), StringComparison.Ordinal);

        // Abierto de nuevo es un SmartArt como los de Word: se le añaden elementos y se guarda igual.
        var reloaded = Selected(Load(saved));
        Assert.Equal(texts, reloaded.CurrentDiagramText);
        Assert.True(reloaded.CanChangeDiagramItems);
        Assert.Equal(saved, Save(Load(saved)));
        string[] more = ["Primero", "Segundo", "Tercero", "Cuarto", "Quinto", "Sexto", "Séptimo"];
        reloaded.SetDiagramText(more);
        var grown = Save(reloaded.Whole);
        Assert.Empty(SchemaErrorList(grown));
        AssertConsistent(grown, more, number: string.Empty);

        // Con más elementos que la lista de Word desde el principio, y dos en el mismo documento.
        var second = new DocumentEditor(Load(grown));
        second.InsertShape(Editing.NewSmartArt(more));
        var both = Save(second.Whole);
        Assert.Empty(SchemaErrorList(both));
        AssertConsistent(both, more, number: "1");
    }
}
