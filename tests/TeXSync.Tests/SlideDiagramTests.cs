using System.IO.Compression;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>SmartArt en una diapositiva: con su dibujo guardado y sin él, compuesto con las reglas de su diseño.</summary>
public sealed class SlideDiagramTests
{
    private const string Dgm = "xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"";
    private const string Relationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/diagram";

    public SlideDiagramTests() => Headless.Start();

    /// <summary>Una presentación con un SmartArt de 300 por 200 puntos en la esquina de su diapositiva.</summary>
    private static byte[] Presentation(string data, string layout, string? drawing = null)
    {
        const string look = """
            <dgm:styleLbl name="node1"><dgm:fillClrLst><a:srgbClr val="FF0000"/><a:srgbClr val="00FF00"/></dgm:fillClrLst><dgm:linClrLst meth="repeat"><a:srgbClr val="FFFFFF"/></dgm:linClrLst></dgm:styleLbl>
            """;
        const string style = """
            <dgm:styleLbl name="node1"><dgm:style><a:lnRef idx="2"><a:scrgbClr r="0" g="0" b="0"/></a:lnRef><a:fillRef idx="1"><a:scrgbClr r="0" g="0" b="0"/></a:fillRef><a:effectRef idx="0"><a:scrgbClr r="0" g="0" b="0"/></a:effectRef><a:fontRef idx="minor"><a:srgbClr val="123456"/></a:fontRef></dgm:style></dgm:styleLbl>
            """;
        var package = new MemoryStream();
        PptxFile.Save(PptxFile.New("es-ES"), package);
        using (var zip = new ZipArchive(package, ZipArchiveMode.Update, leaveOpen: true))
        {
            OfficeFileTests.Change(zip, "ppt/slides/slide1.xml", x => x.Replace("</p:spTree>", """
                <p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id="80" name="Diagrama"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x="0" y="0"/><a:ext cx="3810000" cy="2540000"/></p:xfrm><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/diagram"><dgm:relIds xmlns:dgm="http://schemas.openxmlformats.org/drawingml/2006/diagram" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" r:dm="rIdD" r:lo="rIdL" r:qs="rIdQ" r:cs="rIdC"/></a:graphicData></a:graphic></p:graphicFrame></p:spTree>
                """, StringComparison.Ordinal));
            OfficeFileTests.Change(zip, "ppt/slides/_rels/slide1.xml.rels", x => x.Replace("</Relationships>",
                $"<Relationship Id=\"rIdD\" Type=\"{Relationship}Data\" Target=\"../diagrams/data1.xml\"/><Relationship Id=\"rIdL\" Type=\"{Relationship}Layout\" Target=\"../diagrams/layout1.xml\"/>"
                + $"<Relationship Id=\"rIdQ\" Type=\"{Relationship}QuickStyle\" Target=\"../diagrams/quickStyle1.xml\"/><Relationship Id=\"rIdC\" Type=\"{Relationship}Colors\" Target=\"../diagrams/colors1.xml\"/>"
                + "<Relationship Id=\"rIdX\" Type=\"http://schemas.microsoft.com/office/2007/relationships/diagramDrawing\" Target=\"../diagrams/drawing1.xml\"/></Relationships>", StringComparison.Ordinal));
            Add("data1", $"<dgm:dataModel {Dgm}>{data}</dgm:dataModel>");
            Add("layout1", $"<dgm:layoutDef {Dgm}>{layout}</dgm:layoutDef>");
            Add("colors1", $"<dgm:colorsDef {Dgm}>{look}</dgm:colorsDef>");
            Add("quickStyle1", $"<dgm:styleDef {Dgm}>{style}</dgm:styleDef>");
            if (drawing is not null)
            {
                Add("drawing1", drawing);
            }

            void Add(string name, string xml)
            {
                using var part = new StreamWriter(zip.CreateEntry($"ppt/diagrams/{name}.xml").Open());
                part.Write(xml);
            }
        }

        return package.ToArray();
    }

    private static Shape[] Read(byte[] package) =>
        [.. PptxFile.Load(new MemoryStream(package)).ObjectsOf(0).Select(o => o.Shape).Single(s => !s.Diagram.IsEmpty).Diagram];

    /// <summary>Datos con estos textos, uno por nodo, y el árbol de lo que se ve de cada uno.</summary>
    private static string Data(string[] texts, Func<int, (string Name, string? Parent)[]> shown)
    {
        var (points, links) = ("<dgm:pt modelId=\"doc\" type=\"doc\"><dgm:prSet/></dgm:pt><dgm:pt modelId=\"root\" type=\"pres\"><dgm:prSet presAssocID=\"doc\" presName=\"root\" presStyleCnt=\"0\"/></dgm:pt>", string.Empty);
        for (var i = 0; i < texts.Length; i++)
        {
            points += $"<dgm:pt modelId=\"n{i}\"><dgm:prSet/><dgm:t><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang=\"es-ES\"/><a:t>{texts[i]}</a:t></a:r></a:p></dgm:t></dgm:pt>";
            links += $"<dgm:cxn modelId=\"c{i}\" srcId=\"doc\" destId=\"n{i}\" srcOrd=\"{i}\" destOrd=\"0\"/>";
            foreach (var (name, parent) in shown(i))
            {
                points += $"<dgm:pt modelId=\"{name}{i}\" type=\"pres\"><dgm:prSet presAssocID=\"n{i}\" presName=\"{name}\" presStyleLbl=\"node1\" presStyleIdx=\"{i}\" presStyleCnt=\"{texts.Length}\"/></dgm:pt>";
                links += $"<dgm:cxn modelId=\"p{name}{i}\" type=\"presParOf\" srcId=\"{parent ?? "root"}\" destId=\"{name}{i}\" srcOrd=\"{(i * 2) + (name == "node" ? 0 : 1)}\" destOrd=\"0\"/>";
            }
        }

        return $"<dgm:ptLst>{points}</dgm:ptLst><dgm:cxnLst>{links}</dgm:cxnLst>";
    }

    [Fact]
    public void A_cycle_without_a_drawing_fills_its_frame_with_nodes_and_arrows()
    {
        const string layout = """
            <dgm:layoutNode name="root"><dgm:choose name="a"><dgm:if name="b" axis="ch" ptType="node" func="cnt" op="gt" val="2"><dgm:alg type="cycle"><dgm:param type="stAng" val="0"/><dgm:param type="spanAng" val="360"/></dgm:alg></dgm:if><dgm:else name="c"><dgm:alg type="tx"/></dgm:else></dgm:choose>
            <dgm:constrLst><dgm:constr type="w" for="ch" forName="node" refType="w"/><dgm:constr type="w" for="ch" forName="link" refType="w" refFor="ch" refForName="node" fact="0.25"/><dgm:constr type="sibSp" refType="w" refFor="ch" refForName="node" fact="0.5"/></dgm:constrLst>
            <dgm:layoutNode name="node"><dgm:alg type="tx"/><dgm:shape type="ellipse"><dgm:adjLst/></dgm:shape><dgm:ruleLst><dgm:rule type="primFontSz" val="36"/></dgm:ruleLst></dgm:layoutNode>
            <dgm:layoutNode name="link"><dgm:alg type="conn"/><dgm:shape type="conn"><dgm:adjLst/></dgm:shape></dgm:layoutNode></dgm:layoutNode>
            """;
        var shapes = Read(Presentation(Data(["Uno", "Dos", "Tres", "Cuatro"], _ => [("node", null), ("link", null)]), layout));

        Assert.Equal(8, shapes.Length);
        var nodes = shapes.Where(s => s.Geometry == ShapeGeometry.Ellipse).ToArray();
        var side = 200 / (1 + (1.5 / Math.Sin(Math.PI / 4)));
        Assert.All(nodes, n => Assert.Equal(side, n.Width.Points, 0.1));
        Assert.Equal((150, 0), (Math.Round(nodes[0].X.Points + (side / 2), 1), Math.Round(nodes[0].Y.Points, 1)));
        Assert.Equal(200, nodes[2].Y.Points + side, 0.1);

        // Los colores van de uno a otro por el tono: del rojo al verde se pasa por naranja y lima.
        Assert.Equal(["FF0000", "FFAA00", "AAFF00", "00FF00"], nodes.Select(n => n.Fill));
        Assert.Equal("Tres", nodes[2].Blocks.Single().PlainText);
        var arrow = shapes.First(s => s.Geometry == ShapeGeometry.RightArrow);
        Assert.Equal(45, arrow.Rotation, 0.1);
        Assert.Equal(side * 0.3375, arrow.Height.Points, 0.1);
    }

    [Fact]
    public void A_row_without_a_drawing_shrinks_to_its_frame_and_its_text_fits_whole()
    {
        const string layout = """
            <dgm:layoutNode name="root"><dgm:alg type="lin"/>
            <dgm:constrLst><dgm:constr type="w" for="ch" forName="node" refType="w"/><dgm:constr type="h" for="ch" forName="node" refType="w" refFor="ch" refForName="node" fact="0.5"/></dgm:constrLst>
            <dgm:layoutNode name="node"><dgm:alg type="tx"/><dgm:shape type="rect"><dgm:adjLst/></dgm:shape><dgm:ruleLst><dgm:rule type="primFontSz" val="36"/></dgm:ruleLst></dgm:layoutNode></dgm:layoutNode>
            """;
        var package = Presentation(Data(["Sí", "Extraordinario"], _ => [("node", null)]), layout);
        var shapes = Read(package);
        Assert.Equal([(0, 150), (150, 150)], shapes.Select(s => (Math.Round(s.X.Points), Math.Round(s.Width.Points))));

        // El tamaño es el mismo en las dos: el mayor con el que «Extraordinario» cabe en una línea.
        var pages = PageLayout.Paginate(PptxFile.Load(new MemoryStream(package)));
        var texts = Texts(pages[0]);
        Assert.Equal(2, texts.Count);
        Assert.Equal(texts[0].Line.Height, texts[1].Line.Height, 0.01);
        Assert.InRange(texts[1].Line.Width, 100, 150 / 0.75);
    }

    [Fact]
    public void A_design_that_is_not_understood_is_kept_without_drawing_it()
    {
        var package = Presentation(Data(["Uno"], _ => [("node", null)]), "<dgm:layoutNode name=\"root\"><dgm:alg type=\"hierRoot\"/><dgm:layoutNode name=\"node\"/></dgm:layoutNode>");
        var document = PptxFile.Load(new MemoryStream(package));
        Assert.All(document.ObjectsOf(0), o => Assert.Empty(o.Shape.Diagram));
        using var saved = new MemoryStream();
        PptxFile.Save(document, saved);
        Assert.Equal(package, saved.ToArray());
    }

    [Fact]
    public void The_saved_drawing_keeps_bullets_spacing_and_the_box_of_turned_text()
    {
        const string drawing = """
            <dsp:drawing xmlns:dsp="http://schemas.microsoft.com/office/drawing/2008/diagram" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><dsp:spTree><dsp:sp modelId="1"><dsp:spPr><a:xfrm rot="5400000"><a:off x="1270000" y="-635000"/><a:ext cx="1270000" cy="2540000"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></dsp:spPr>
            <dsp:style><a:lnRef idx="0"><a:scrgbClr r="0" g="0" b="0"/></a:lnRef><a:fillRef idx="0"><a:scrgbClr r="0" g="0" b="0"/></a:fillRef><a:effectRef idx="0"><a:scrgbClr r="0" g="0" b="0"/></a:effectRef><a:fontRef idx="minor"><a:srgbClr val="123456"/></a:fontRef></dsp:style>
            <dsp:txBody><a:bodyPr lIns="254000" tIns="127000" rIns="381000" bIns="63500" anchor="ctr"/><a:lstStyle/><a:p><a:pPr marL="228600" lvl="1" indent="-228600" algn="l"><a:lnSpc><a:spcPct val="90000"/></a:lnSpc><a:buChar char="•o"/></a:pPr><a:r><a:rPr lang="es-ES" sz="2000"/><a:t>Hola</a:t></a:r></a:p></dsp:txBody><dsp:txXfrm rot="-5400000"><a:off x="635000" y="0"/><a:ext cx="2540000" cy="1143000"/></dsp:txXfrm></dsp:sp></dsp:spTree></dsp:drawing>
            """;
        const string data = "<dgm:ptLst/><dgm:extLst><a:ext uri=\"http://schemas.microsoft.com/office/drawing/2008/diagram\"><dsp:dataModelExt xmlns:dsp=\"http://schemas.microsoft.com/office/drawing/2008/diagram\" relId=\"rIdX\" minVer=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\"/></a:ext></dgm:extLst>";
        var package = Presentation(data, string.Empty, drawing);
        var shape = Assert.Single(Read(package));
        var document = PptxFile.Load(new MemoryStream(package));
        var paragraph = Assert.IsType<Paragraph>(Assert.Single(shape.Blocks));
        var style = document.Styles.Resolve(paragraph);

        var item = Assert.NotNull(document.Styles.ListOf(paragraph));
        Assert.Equal("•", document.Styles.Lists[item.List].Level(item.Level)!.Text); // De una viñeta de varias letras, PowerPoint pone la primera.
        Assert.Equal(0.9, style.LineSpacing, 0.001);
        Assert.Equal("123456", style.Color);

        // El texto queda derecho, a 20 puntos del borde izquierdo de su caja, a 10 del de arriba y a 30 del derecho.
        Assert.NotEmpty(Texts(PageLayout.Paginate(document)[0]));
        Assert.Equal(-90, shape.TextAngle);
        Assert.Equal((20, 10, 30, 15), (shape.PaddingBottom.Points, shape.PaddingLeft.Points, shape.PaddingTop.Points, shape.PaddingRight.Points));
    }

    /// <summary>Las líneas de texto de los SmartArt de una página.</summary>
    private static List<TextPrimitive> Texts(LaidOutPage page) => [.. page.Items.SelectMany(Flatten).OfType<PicturePrimitive>().SelectMany(p => p.Items).SelectMany(Flatten).OfType<TextPrimitive>()];

    private static IEnumerable<Primitive> Flatten(Primitive item) => item switch
    {
        ShapePrimitive shape => shape.Items.SelectMany(Flatten),
        _ => [item],
    };
}
