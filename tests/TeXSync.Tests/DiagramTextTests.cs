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

    /// <summary>Un SmartArt nuevo de la clase dada con estos textos, todos de nivel 0 (los que sobran se quitan).</summary>
    private static Shape NewSmartArt(SmartArtKind kind, string[] texts)
    {
        var shape = DocxFile.NewSmartArt(kind);
        return shape.WithDiagramLines([.. texts.Select((t, i) => new DiagramLine(i < shape.DiagramOutline.Length ? i : null, 0, t))]);
    }

    [Fact]
    public void A_new_smartart_is_a_list_of_blocks_that_word_can_open_and_change()
    {
        string[] texts = ["Primero", "Segundo", "Tercero"];
        var shape = NewSmartArt(SmartArtKind.List, texts);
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
        second.InsertShape(NewSmartArt(SmartArtKind.List, more));
        var both = Save(second.Whole);
        Assert.Empty(SchemaErrorList(both));
        AssertConsistent(both, more, number: "1");
    }

    [Theory]
    [InlineData(SmartArtKind.List, "layout/default")]
    [InlineData(SmartArtKind.Process, "layout/process1")]
    [InlineData(SmartArtKind.Cycle, "layout/cycle2")]
    [InlineData(SmartArtKind.Hierarchy, "layout/hierarchy1")]
    [InlineData(SmartArtKind.OrganizationChart, "layout/orgChart1")]
    public void Every_kind_of_new_smartart_is_saved_with_its_word_parts_and_read_back(SmartArtKind kind, string layout)
    {
        var shape = DocxFile.NewSmartArt(kind);
        var lines = shape.DiagramLines;
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.StartsWith("Elemento ", l.Text, StringComparison.Ordinal));
        Assert.All(shape.Diagram.Where(s => !s.TextLocked), s => Assert.NotNull(s.Fill ?? s.Line));
        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX"));
        editor.InsertShape(shape);

        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        Assert.Contains(layout, Part(saved, "word/diagrams/layout.xml"), StringComparison.Ordinal);
        AssertTree(saved, string.Empty, lines);
        var reloaded = Selected(Load(saved));
        Assert.Equal(lines, reloaded.CurrentDiagramLines!.Value);
        Assert.Equal(saved, Save(Load(saved)));
    }

    [Fact]
    public void Items_of_a_hierarchy_are_added_removed_and_moved_between_levels()
    {
        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX"));
        editor.InsertShape(DocxFile.NewSmartArt(SmartArtKind.Hierarchy));
        var saved = Save(editor.Whole);
        var reloaded = Selected(Load(saved));
        Assert.Equal([0, 1, 2, 2, 1, 2], reloaded.CurrentDiagramLines!.Value.Select(l => l.Level));
        Assert.Equal(2, reloaded.CurrentDiagramDepth);

        // Fuera el cuarto; el segundo de abajo sube un nivel; uno nuevo bajo el último; otra rama nueva arriba.
        DiagramLine[] lines =
        [
            new(0, 0, "Dirección"),
            new(1, 1, "Ventas"),
            new(2, 2, "Norte"),
            new(4, 1, "Compras"),
            new(5, 1, "Calidad"),
            new(null, 2, "Laboratorio"),
            new(null, 1, "Sistemas"),
        ];
        reloaded.SetDiagramLines(lines);
        var expected = lines.Select((l, i) => new DiagramLine(i, l.Level, l.Text)).ToArray();
        Assert.Equal(expected, reloaded.CurrentDiagramLines!.Value);

        // En el dibujo del modelo, cada nivel en su fila, dentro del marco y sin taparse.
        var diagram = OnlyDiagram(reloaded.Whole);
        var nodes = diagram.Diagram.Where(s => s.Blocks.OfType<Paragraph>().Any()).ToList();
        Assert.Equal(7, nodes.Count);
        Assert.All(diagram.Diagram, s =>
        {
            Assert.InRange(s.X.Emu, -1, diagram.Width.Emu - s.Width.Emu + 1);
            Assert.InRange(s.Y.Emu, -1, diagram.Height.Emu - s.Height.Emu + 1);
        });
        var rows = nodes.Select(s => (s.DiagramItem!.Value, s.Y.Emu)).ToDictionary(p => p.Item1, p => p.Item2);
        Assert.True(rows[0] < rows[1] && rows[1] < rows[2] && rows[1] == rows[3] && rows[3] == rows[4] && rows[2] == rows[5]);

        var changed = Save(reloaded.Whole);
        Assert.Empty(SchemaErrorList(changed));
        AssertTree(changed, string.Empty, expected);
        var again = Selected(Load(changed));
        Assert.Equal(expected, again.CurrentDiagramLines!.Value);
        Assert.Equal(changed, Save(Load(changed)));
    }

    [Fact]
    public void An_organization_chart_grows_new_levels_and_keeps_its_assistant_apart()
    {
        var shape = DocxFile.NewSmartArt(SmartArtKind.OrganizationChart);
        Assert.Equal([0, 1, 1, 1, 1], shape.DiagramLines.Select(l => l.Level));
        var lines = shape.DiagramLines.ToList();
        lines.AddRange([new(null, 2, "Equipo A"), new(null, 2, "Equipo B"), new(null, 1, "Área nueva")]);
        var changed = shape.WithDiagramLines(lines);
        var expected = lines.Select((l, i) => new DiagramLine(i, l.Level, l.Text)).ToArray();
        Assert.Equal(expected, changed.DiagramLines);

        // El asistente sigue entre la fila de arriba y la de los demás; los nuevos van debajo de su elemento.
        double Top(int item) => changed.Diagram.Single(s => s.DiagramItem == item && s.Blocks.OfType<Paragraph>().Any()).Y.Emu;
        Assert.True(Top(0) < Top(1) && Top(1) < Top(2) && Top(2) == Top(7) && Top(4) < Top(5) && Top(5) == Top(6));
        Assert.All(changed.Diagram, s => Assert.InRange(s.X.Emu, -1, changed.Width.Emu - s.Width.Emu + 1));

        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX"));
        editor.InsertShape(changed);
        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        Assert.Contains("type=\"asst\"", Part(saved, "word/diagrams/data.xml"), StringComparison.Ordinal);
        var reloaded = Selected(Load(saved));
        Assert.Equal(expected.Select(l => (l.Level, l.Text)), reloaded.CurrentDiagramLines!.Value.Select(l => (l.Level, l.Text)));
    }

    [Fact]
    public void A_cycle_keeps_its_arrows_around_the_circle()
    {
        var shape = NewSmartArt(SmartArtKind.Cycle, ["Uno", "Dos", "Tres", "Cuatro", "Cinco", "Seis", "Siete"]);
        var nodes = shape.Diagram.Where(s => s.Blocks.OfType<Paragraph>().Any()).ToList();
        var arrows = shape.Diagram.Where(s => !s.Blocks.OfType<Paragraph>().Any()).ToList();
        Assert.Equal(7, nodes.Count);
        Assert.Equal(7, arrows.Count);
        Assert.Equal(7, arrows.Select(a => Math.Round(a.Rotation)).Distinct().Count());

        // Todos a la misma distancia del centro.
        var centers = nodes.Select(s => (X: s.X.Emu + (s.Width.Emu / 2.0), Y: s.Y.Emu + (s.Height.Emu / 2.0))).ToList();
        var (mx, my) = (centers.Average(c => c.X), centers.Average(c => c.Y));
        var radii = centers.Select(c => Math.Sqrt(((c.X - mx) * (c.X - mx)) + ((c.Y - my) * (c.Y - my)))).ToList();
        Assert.True(radii.Max() - radii.Min() < radii.Average() / 20);

        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX"));
        editor.InsertShape(shape);
        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        AssertTree(saved, string.Empty, [.. Enumerable.Range(0, 7).Select(i => new DiagramLine(i, 0, nodes[i].Blocks.OfType<Paragraph>().Single().PlainText))]);
        Assert.Equal(7, System.Text.RegularExpressions.Regex.Count(Part(saved, "word/diagrams/drawing.xml"), "rightArrow"));
    }

    /// <summary>
    /// Lo que Word necesita en los datos de un esquema: cada elemento cuelga del de encima en su orden, con su texto, su
    /// presentación ligada a él y sus formas en el dibujo; todas las conexiones van entre puntos que existen.
    /// </summary>
    private static void AssertTree(byte[] saved, string number, IReadOnlyList<DiagramLine> lines)
    {
        System.Xml.Linq.XNamespace dgm = Dgm, dsp = Dsp, a = A;
        var data = Xml(saved, $"word/diagrams/data{number}.xml");
        var points = data.Descendants(dgm + "pt").ToList();
        var byId = points.ToDictionary(p => (string)p.Attribute("modelId")!);
        Assert.Equal(points.Count, byId.Count);
        var cxns = data.Descendants(dgm + "cxn").ToList();
        Assert.All(cxns, c =>
        {
            Assert.Contains((string)c.Attribute("srcId")!, byId.Keys);
            Assert.Contains((string)c.Attribute("destId")!, byId.Keys);
        });
        var document = points.Single(p => (string?)p.Attribute("type") == "doc");
        var links = cxns.Where(c => (string?)c.Attribute("type") is null or "parOf").ToList();
        var outline = new List<(int Level, string Text)>();
        void Visit(string id, int level)
        {
            var children = links.Where(c => (string?)c.Attribute("srcId") == id).OrderBy(c => (int)c.Attribute("srcOrd")!).ToList();
            Assert.Equal(Enumerable.Range(0, children.Count), children.Select(c => (int)c.Attribute("srcOrd")!));
            foreach (var c in children)
            {
                var point = byId[(string)c.Attribute("destId")!];
                outline.Add((level, string.Concat(point.Descendants(a + "t").Select(t => t.Value))));
                foreach (var name in new[] { "parTransId", "sibTransId" })
                {
                    Assert.Equal((string?)c.Attribute("modelId"), (string?)byId[(string)c.Attribute(name)!].Attribute("cxnId"));
                }

                Assert.Contains(cxns, p => (string?)p.Attribute("type") == "presOf" && (string?)p.Attribute("srcId") == (string?)point.Attribute("modelId"));
                Visit((string)point.Attribute("modelId")!, level + 1);
            }
        }

        Visit((string)document.Attribute("modelId")!, 0);
        Assert.Equal(lines.Select(l => (l.Level, l.Text)), outline);
        foreach (var p in points.Where(p => (string?)p.Attribute("type") == "pres"))
        {
            Assert.Contains((string)p.Element(dgm + "prSet")!.Attribute("presAssocID")!, byId.Keys);
        }

        // Cada punto de presentación (salvo los del documento) cuelga de otro.
        var parented = cxns.Where(c => (string?)c.Attribute("type") == "presParOf").Select(c => (string)c.Attribute("destId")!).ToHashSet();
        Assert.All(points.Where(p => (string?)p.Attribute("type") == "pres" && (string?)p.Element(dgm + "prSet")!.Attribute("presAssocID") != (string?)document.Attribute("modelId")),
            p => Assert.Contains((string)p.Attribute("modelId")!, parented));

        var drawing = Xml(saved, $"word/diagrams/drawing{number}.xml");
        var shapes = drawing.Descendants(dsp + "sp").ToList();
        Assert.All(shapes, sp => Assert.Equal("pres", (string?)byId[(string)sp.Attribute("modelId")!].Attribute("type")));
        Assert.Equal(lines.Select(l => l.Text).Order(), shapes.Select(sp => string.Concat(sp.Descendants(a + "t").Select(t => t.Value))).Where(t => t.Length > 0).Order());
    }
}
