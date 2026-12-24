using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Fidelity;

/// <summary>
/// Genera documentos de Word con el SDK oficial de OpenXML. Sirven de corpus reproducible:
/// uno reúne construcciones difíciles y otro mide documentos largos.
/// </summary>
public static class CorpusGenerator
{
    private static readonly string[] Words =
    [
        "control", "sistema", "respuesta", "motor", "señal", "modelo", "planta", "error", "ganancia", "tiempo",
        "frecuencia", "estabilidad", "lazo", "cerrado", "abierto", "integral", "derivativo", "proporcional",
        "sensor", "actuador", "muestreo", "filtro", "ruido", "datos", "análisis", "resultado", "prueba",
    ];

    /// <summary>Documento con construcciones difíciles: hipervínculos, notas, comentarios, cambios controlados, ecuaciones, tablas, imágenes y campos.</summary>
    public static byte[] Features()
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            AddStyles(main);
            var link = main.AddHyperlinkRelationship(new Uri("https://example.org/texsync"), true);
            var footnotes = main.AddNewPart<FootnotesPart>();
            footnotes.Footnotes = new Footnotes(
                new Footnote(new Paragraph(new Run(new Text("Separador")))) { Type = FootnoteEndnoteValues.Separator, Id = -1 },
                new Footnote(new Paragraph(new Run(new Text("Nota al pie de prueba.")))) { Id = 1 });
            var comments = main.AddNewPart<WordprocessingCommentsPart>();
            comments.Comments = new Comments(
                new Comment(new Paragraph(new Run(new Text("Revisar esta frase.")))) { Id = "0", Author = "TeXSync", Initials = "TS" });
            var image = main.AddImagePart(ImagePartType.Png);
            using (var png = new MemoryStream(TinyPng))
            {
                image.FeedData(png);
            }

            var imageId = main.GetIdOfPart(image);
            var header = main.AddNewPart<HeaderPart>();
            header.Header = new Header(new Paragraph(new Run(new Text("Encabezado TeXSync"))));
            var headerId = main.GetIdOfPart(header);

            var body = new Body(
                new Paragraph(
                    new ParagraphProperties(new ParagraphStyleId { Val = "Title" }),
                    new Run(new Text("Control PID en motor DC"))) { RsidParagraphAddition = "00A1B2C3", RsidRunAdditionDefault = "00A1B2C3" },
                new Paragraph(
                    new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }),
                    new Run(new Text("Introducción"))),
                new Paragraph(
                    new Run(new Text("Texto normal, ") { Space = SpaceProcessingModeValues.Preserve }),
                    new Run(new RunProperties(new Bold()), new Text("negritas")),
                    new Run(new Text(", ") { Space = SpaceProcessingModeValues.Preserve }),
                    new Run(new RunProperties(new Italic(), new Color { Val = "1F4E79" }), new Text("cursiva con color")),
                    new Run(new Text(" y ") { Space = SpaceProcessingModeValues.Preserve }),
                    new Run(new RunProperties(new Underline { Val = UnderlineValues.Single }), new Text("subrayado")),
                    new Run(new Text(". Escapes: <a & b> \"c\".") { Space = SpaceProcessingModeValues.Preserve })),
                new Paragraph(
                    new BookmarkStart { Id = "1", Name = "marcador" },
                    new Run(new Text("Con marcador, ") { Space = SpaceProcessingModeValues.Preserve }),
                    new BookmarkEnd { Id = "1" },
                    new Hyperlink(new Run(new RunProperties(new RunStyle { Val = "Hyperlink" }), new Text("un enlace"))) { Id = link.Id },
                    new Run(new Text(", una nota") { Space = SpaceProcessingModeValues.Preserve }),
                    new Run(new RunProperties(new VerticalTextAlignment { Val = VerticalPositionValues.Superscript }), new FootnoteReference { Id = 1 }),
                    new Run(new Text(" y un tabulador:") { Space = SpaceProcessingModeValues.Preserve }, new TabChar(), new Text("fin"))),
                new Paragraph(
                    new CommentRangeStart { Id = "0" },
                    new Run(new Text("Frase comentada.")),
                    new CommentRangeEnd { Id = "0" },
                    new Run(new CommentReference { Id = "0" }),
                    new InsertedRun(new Run(new Text(" Texto insertado."))) { Id = "10", Author = "TeXSync", Date = new DateTime(2026, 1, 1) },
                    new DeletedRun(new Run(new DeletedText(" Texto borrado."))) { Id = "11", Author = "TeXSync", Date = new DateTime(2026, 1, 1) }),
                Raw("<w:p xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\">" +
                    "<w:r><w:t xml:space=\"preserve\">Ecuación: </w:t></w:r>" +
                    "<m:oMath><m:r><m:t>u(t)=</m:t></m:r><m:sSub><m:e><m:r><m:t>K</m:t></m:r></m:e><m:sub><m:r><m:t>p</m:t></m:r></m:sub></m:sSub><m:r><m:t>e(t)</m:t></m:r></m:oMath></w:p>"),
                Raw("<w:p xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:r><w:t xml:space=\"preserve\">Página </w:t></w:r>" +
                    "<w:fldSimple w:instr=\" PAGE \"><w:r><w:t>1</w:t></w:r></w:fldSimple></w:p>"),
                new Paragraph(new Run(new Drawing(Picture(imageId)))),
                Table(3, 3),
                new Paragraph(new Run(new Text("Línea uno")), new Run(new Break(), new Text("Línea dos"))),
                MergedTable(),
                new Paragraph(
                    new ParagraphProperties(new Justification { Val = JustificationValues.Center }),
                    new Run(new Text("Imagen flotante:") { Space = SpaceProcessingModeValues.Preserve }),
                    new Run(new Drawing(FloatingPicture(imageId)))),
                new Paragraph(),
                new SectionProperties(
                    new HeaderReference { Type = HeaderFooterValues.Default, Id = headerId },
                    new PageSize { Width = 12240, Height = 15840 },
                    new PageMargin { Top = 1440, Right = 1440, Bottom = 1440, Left = 1440, Header = 720, Footer = 720, Gutter = 0 }));
            main.Document = new Document(body);
        }

        return stream.ToArray();
    }

    /// <summary>Documento largo de unas <paramref name="pages"/> páginas (≈ 450 palabras por página).</summary>
    /// <summary>Controles de contenido (w:sdt) alrededor de un párrafo, de una fila y de una celda.</summary>
    public static byte[] Controls()
    {
        const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        static string Sdt(int id, string content) =>
            $"<w:sdt><w:sdtPr><w:alias w:val=\"c{id}\"/><w:id w:val=\"{id}\"/></w:sdtPr><w:sdtContent>{content}</w:sdtContent></w:sdt>";
        static string Cell(string text) =>
            $"<w:tc><w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:tc>";

        var xml =
            $"<w:document xmlns:w=\"{W}\"><w:body>" +
            "<w:p><w:r><w:t>Antes de los controles.</w:t></w:r></w:p>" +
            Sdt(101, "<w:p><w:r><w:t>Párrafo en un control.</w:t></w:r></w:p><w:p><w:r><w:t>Segundo párrafo del control.</w:t></w:r></w:p>") +
            "<w:tbl><w:tblPr><w:tblW w:w=\"4000\" w:type=\"dxa\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/></w:tblGrid>" +
            "<w:tr>" + Cell("a1") + Sdt(102, Cell("b1")) + "</w:tr>" +
            Sdt(103, "<w:tr>" + Cell("a2") + Cell("b2") + "</w:tr>") +
            "</w:tbl>" +
            "<w:p><w:r><w:t>Después.</w:t></w:r></w:p>" +
            "<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>" +
            "</w:body></w:document>";

        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            AddStyles(main);
            main.Document = new Document(xml);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Dos secciones: la primera vertical con encabezado (número de página con un campo complejo y total con uno
    /// simple) y pie; la segunda horizontal, que los hereda.
    /// </summary>
    public static byte[] Sections()
    {
        const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            AddStyles(main);
            var header = main.AddNewPart<HeaderPart>();
            header.Header = new Header(
                $"<w:hdr xmlns:w=\"{W}\"><w:p><w:r><w:t xml:space=\"preserve\">Página </w:t></w:r>" +
                "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText xml:space=\"preserve\"> PAGE </w:instrText></w:r>" +
                "<w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:t>1</w:t></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r>" +
                "<w:r><w:t xml:space=\"preserve\"> de </w:t></w:r><w:fldSimple w:instr=\" NUMPAGES \"><w:r><w:t>1</w:t></w:r></w:fldSimple></w:p></w:hdr>");
            var footer = main.AddNewPart<FooterPart>();
            footer.Footer = new Footer($"<w:ftr xmlns:w=\"{W}\"><w:p><w:r><w:t>Pie de página</w:t></w:r></w:p></w:ftr>");

            var xml =
                $"<w:document xmlns:w=\"{W}\" xmlns:r=\"{R}\"><w:body>" +
                "<w:p><w:r><w:t>Primera sección, vertical.</w:t></w:r></w:p>" +
                "<w:p><w:pPr><w:sectPr>" +
                $"<w:headerReference w:type=\"default\" r:id=\"{main.GetIdOfPart(header)}\"/>" +
                $"<w:footerReference w:type=\"default\" r:id=\"{main.GetIdOfPart(footer)}\"/>" +
                "<w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/>" +
                "</w:sectPr></w:pPr><w:r><w:t>Fin de la primera sección.</w:t></w:r></w:p>" +
                "<w:p><w:r><w:t>Segunda sección, horizontal.</w:t></w:r></w:p>" +
                "<w:sectPr><w:pgSz w:w=\"15840\" w:h=\"12240\" w:orient=\"landscape\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>" +
                "</w:body></w:document>";
            main.Document = new Document(xml);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Ecuaciones de Word (OMML) como las guarda Word: en línea dentro del texto y de bloque, con fracciones,
    /// índices, raíces, sumas, integrales, límites, matrices, casos, acentos y llaves (ADR-0024).
    /// </summary>
    public static byte[] Equations()
    {
        const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string M = "http://schemas.openxmlformats.org/officeDocument/2006/math";
        const string Font = "<w:rPr><w:rFonts w:ascii=\"Cambria Math\" w:hAnsi=\"Cambria Math\"/></w:rPr>";
        static string R(string text, string? style = null) =>
            $"<m:r>{(style is null ? string.Empty : $"<m:rPr><m:sty m:val=\"{style}\"/></m:rPr>")}{Font}<m:t>{text}</m:t></m:r>";
        static string Ctrl() => $"<m:ctrlPr>{Font}</m:ctrlPr>";
        static string Sub(string e, string sub) => $"<m:sSub><m:sSubPr>{Ctrl()}</m:sSubPr><m:e>{e}</m:e><m:sub>{sub}</m:sub></m:sSub>";
        static string Sup(string e, string sup) => $"<m:sSup><m:sSupPr>{Ctrl()}</m:sSupPr><m:e>{e}</m:e><m:sup>{sup}</m:sup></m:sSup>";
        static string Frac(string num, string den) => $"<m:f><m:fPr>{Ctrl()}</m:fPr><m:num>{num}</m:num><m:den>{den}</m:den></m:f>";
        static string Para(string text) => $"<w:p><w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";
        static string Display(string math) => $"<w:p><m:oMathPara><m:oMathParaPr><m:jc m:val=\"center\"/></m:oMathParaPr><m:oMath>{math}</m:oMath></m:oMathPara></w:p>";

        var quadratic = R("x=") + Frac(R("-b±") + $"<m:rad><m:radPr><m:degHide m:val=\"1\"/>{Ctrl()}</m:radPr><m:deg/><m:e>{Sup(R("b"), R("2"))}{R("-4ac")}</m:e></m:rad>", R("2a"));
        var pid = R("u") + "<m:d><m:dPr>" + Ctrl() + "</m:dPr><m:e>" + R("k") + "</m:e></m:d>" + R("=") + Sub(R("K"), R("p")) +
            "<m:d><m:dPr><m:begChr m:val=\"[\"/><m:endChr m:val=\"]\"/>" + Ctrl() + "</m:dPr><m:e>" + R("e(k)+") + Frac(R("T"), Sub(R("T"), R("i"))) +
            $"<m:nary><m:naryPr><m:chr m:val=\"∑\"/><m:limLoc m:val=\"undOvr\"/>{Ctrl()}</m:naryPr><m:sub>{R("j=0")}</m:sub><m:sup>{R("k")}</m:sup><m:e>{R("e(j)")}</m:e></m:nary>" +
            R("+") + Frac(Sub(R("T"), R("d")), R("T")) + R("Δe(k)") + "</m:e></m:d>";
        var integral = $"<m:nary><m:naryPr>{Ctrl()}</m:naryPr><m:sub>{R("0")}</m:sub><m:sup>{R("∞")}</m:sup><m:e>{Sup(R("e"), R("-") + Sup(R("x"), R("2")))}{R("dx")}</m:e></m:nary>" +
            R("=") + Frac($"<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>{R("π")}</m:e></m:rad>", R("2"));
        var matrix = R("A=") + "<m:d><m:dPr><m:begChr m:val=\"[\"/><m:endChr m:val=\"]\"/></m:dPr><m:e><m:m><m:mPr><m:mcs><m:mc><m:mcPr><m:count m:val=\"2\"/><m:mcJc m:val=\"center\"/></m:mcPr></m:mc></m:mcs></m:mPr>" +
            $"<m:mr><m:e>{Sub(R("a"), R("11"))}</m:e><m:e>{Sub(R("a"), R("12"))}</m:e></m:mr><m:mr><m:e>{Sub(R("a"), R("21"))}</m:e><m:e>{Sub(R("a"), R("22"))}</m:e></m:mr></m:m></m:e></m:d>";
        var cases = R("f") + "<m:d><m:e>" + R("x") + "</m:e></m:d>" + R("=") + "<m:d><m:dPr><m:begChr m:val=\"{\"/><m:endChr m:val=\"\"/></m:dPr><m:e><m:eqArr>" +
            $"<m:e>{Sup(R("x"), R("2"))}{R("&amp;")}{R("si x≥0", "p")}</m:e><m:e>{R("-x&amp;")}{R("si x&lt;0", "p")}</m:e></m:eqArr></m:e></m:d>";
        var limit = "<m:func><m:funcPr>" + Ctrl() + "</m:funcPr><m:fName><m:limLow><m:e>" + R("lim", "p") + "</m:e><m:lim>" + R("x→0") + "</m:lim></m:limLow></m:fName><m:e>" +
            Frac($"<m:func><m:fName>{R("sin", "p")}</m:fName><m:e>{R("x")}</m:e></m:func>", R("x")) + "</m:e></m:func>" + R("=1");
        var accents = $"<m:acc><m:accPr><m:chr m:val=\"⃗\"/></m:accPr><m:e>{R("v")}</m:e></m:acc>" + R("+") +
            $"<m:acc><m:e>{R("x")}</m:e></m:acc>" + R("+") + $"<m:bar><m:barPr><m:pos m:val=\"top\"/></m:barPr><m:e>{R("z")}</m:e></m:bar>" + R("+") +
            $"<m:limLow><m:e><m:groupChr><m:e>{R("a+b+c")}</m:e></m:groupChr></m:e><m:lim>{R("n")}</m:lim></m:limLow>";

        var xml =
            $"<w:document xmlns:w=\"{W}\" xmlns:m=\"{M}\"><w:body>" +
            Para("Ecuaciones de Word para comprobar la traducción a LaTeX y su dibujo.") +
            $"<w:p><w:r><w:t xml:space=\"preserve\">La ley de control es </w:t></w:r><m:oMath>{R("u(t)=")}{Sub(R("K"), R("p"))}{R("e(t)")}</m:oMath>" +
            $"<w:r><w:t xml:space=\"preserve\"> y la planta de primer orden es </w:t></w:r><m:oMath>{R("G(s)=")}{Frac(R("K"), R("τs+1"))}</m:oMath><w:r><w:t>.</w:t></w:r></w:p>" +
            Display(quadratic) + Display(pid) + Display(integral) + Display(matrix) + Display(cases) + Display(limit) + Display(accents) +
            Para("Fin de las ecuaciones.") +
            "<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>" +
            "</w:body></w:document>";

        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            AddStyles(main);
            main.Document = new Document(xml);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Listas como las guarda Word (<c>numbering.xml</c>): viñetas de Symbol, Courier New y Wingdings, numeración
    /// de varios niveles, una lista que se reinicia con <c>w:startOverride</c> y tabulaciones con relleno.
    /// </summary>
    public static byte[] Lists()
    {
        const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        static string Level(int ilvl, string format, string text, string? font = null) =>
            $"<w:lvl w:ilvl=\"{ilvl}\"><w:start w:val=\"1\"/><w:numFmt w:val=\"{format}\"/><w:lvlText w:val=\"{text}\"/><w:lvlJc w:val=\"left\"/>" +
            $"<w:pPr><w:ind w:left=\"{720 * (ilvl + 1)}\" w:hanging=\"360\"/></w:pPr>" +
            (font is null ? string.Empty : $"<w:rPr><w:rFonts w:ascii=\"{font}\" w:hAnsi=\"{font}\" w:hint=\"default\"/></w:rPr>") + "</w:lvl>";
        static string Item(int num, int ilvl, string text) =>
            $"<w:p><w:pPr><w:pStyle w:val=\"ListParagraph\"/><w:numPr><w:ilvl w:val=\"{ilvl}\"/><w:numId w:val=\"{num}\"/></w:numPr></w:pPr><w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";
        static string Para(string text) => $"<w:p><w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";

        var numbering =
            $"<w:numbering xmlns:w=\"{W}\">" +
            "<w:abstractNum w:abstractNumId=\"0\"><w:multiLevelType w:val=\"hybridMultilevel\"/>" +
            Level(0, "bullet", "", "Symbol") + Level(1, "bullet", "o", "Courier New") + Level(2, "bullet", "", "Wingdings") + "</w:abstractNum>" +
            "<w:abstractNum w:abstractNumId=\"1\"><w:multiLevelType w:val=\"multilevel\"/>" +
            Level(0, "decimal", "%1.") + Level(1, "lowerLetter", "%2)") + Level(2, "lowerRoman", "%3.") + "</w:abstractNum>" +
            "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>" +
            "<w:num w:numId=\"2\"><w:abstractNumId w:val=\"1\"/></w:num>" +
            "<w:num w:numId=\"3\"><w:abstractNumId w:val=\"1\"/><w:lvlOverride w:ilvl=\"0\"><w:startOverride w:val=\"1\"/></w:lvlOverride></w:num>" +
            "</w:numbering>";
        var xml =
            $"<w:document xmlns:w=\"{W}\"><w:body>" +
            Para("Componentes del sistema:") +
            Item(1, 0, "Motor de corriente continua") + Item(1, 1, "Escobillas") + Item(1, 2, "Carbón") + Item(1, 0, "Sensor de velocidad") +
            Para("Procedimiento:") +
            Item(2, 0, "Medir la respuesta al escalón") + Item(2, 1, "Con carga") + Item(2, 1, "Sin carga") + Item(2, 0, "Ajustar las ganancias") +
            Para("Se sigue numerando tras un párrafo normal:") + Item(2, 0, "Validar en lazo cerrado") +
            Para("Una lista nueva empieza otra vez en 1:") + Item(3, 0, "Primer paso") + Item(3, 2, "Detalle") + Item(3, 0, "Segundo paso") +
            "<w:p><w:pPr><w:tabs><w:tab w:val=\"right\" w:leader=\"dot\" w:pos=\"9350\"/></w:tabs></w:pPr><w:r><w:t>Resultados</w:t></w:r><w:r><w:tab/></w:r><w:r><w:t>12</w:t></w:r></w:p>" +
            "<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>" +
            "</w:body></w:document>";

        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            AddStyles(main);
            main.AddNewPart<NumberingDefinitionsPart>().Numbering = new Numbering(numbering);
            main.Document = new Document(xml);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Formas de dibujo flotantes y en línea: un cuadro de texto, una elipse con texto en medio, una flecha con
    /// colores del estilo de la forma, un conector con punta y un grupo de dos rectángulos.
    /// </summary>
    public static byte[] Shapes()
    {
        const string Ns =
            "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\" " +
            "xmlns:wpg=\"http://schemas.microsoft.com/office/word/2010/wordprocessingGroup\" " +
            "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" " +
            "xmlns:v=\"urn:schemas-microsoft-com:vml\"";
        static string Text(string text) => $"<wps:txbx><w:txbxContent><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:txbxContent></wps:txbx>";
        static string Shape(string geometry, string properties, string? text, string body = "<wps:bodyPr/>", string style = "") =>
            "<wps:wsp><wps:cNvSpPr/><wps:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></a:xfrm>" +
            $"<a:prstGeom prst=\"{geometry}\"><a:avLst/></a:prstGeom>{properties}</wps:spPr>{style}{(text is null ? string.Empty : Text(text))}{body}</wps:wsp>";
        static string Child(string geometry, long x, long y, long cx, long cy, string fill) =>
            $"<wps:wsp><wps:cNvSpPr/><wps:spPr><a:xfrm><a:off x=\"{x}\" y=\"{y}\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm>" +
            $"<a:prstGeom prst=\"{geometry}\"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val=\"{fill}\"/></a:solidFill></wps:spPr><wps:bodyPr/></wps:wsp>";
        static string Anchor(int id, long x, long y, long cx, long cy, string wrap, string requires, string graphic, string uri) =>
            $"<w:r><mc:AlternateContent><mc:Choice Requires=\"{requires}\"><w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"114300\" distR=\"114300\" simplePos=\"0\" " +
            $"relativeHeight=\"{251659264 + id}\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\"><wp:simplePos x=\"0\" y=\"0\"/>" +
            $"<wp:positionH relativeFrom=\"column\"><wp:posOffset>{x}</wp:posOffset></wp:positionH><wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>{y}</wp:posOffset></wp:positionV>" +
            $"<wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/>{wrap}<wp:docPr id=\"{id}\" name=\"Forma {id}\"/><wp:cNvGraphicFramePr/>" +
            $"<a:graphic><a:graphicData uri=\"{uri}\">{graphic}</a:graphicData></a:graphic></wp:anchor></w:drawing></mc:Choice>" +
            "<mc:Fallback><w:pict><v:rect style=\"width:1pt;height:1pt\"/></w:pict></mc:Fallback></mc:AlternateContent></w:r>";
        const string WpsUri = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
        const string WpgUri = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";

        var box = Shape("rect", "<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill><a:ln w=\"12700\"><a:solidFill><a:prstClr val=\"black\"/></a:solidFill></a:ln>", "Cuadro flotante");
        var ellipse = Shape("ellipse", "<a:solidFill><a:srgbClr val=\"4472C4\"/></a:solidFill><a:ln><a:noFill/></a:ln>", "Elipse", "<wps:bodyPr anchor=\"ctr\"/>",
            "<wps:style><a:lnRef idx=\"0\"><a:srgbClr val=\"000000\"/></a:lnRef><a:fillRef idx=\"0\"><a:srgbClr val=\"000000\"/></a:fillRef><a:effectRef idx=\"0\"><a:srgbClr val=\"000000\"/></a:effectRef><a:fontRef idx=\"minor\"><a:schemeClr val=\"lt1\"/></a:fontRef></wps:style>");
        var arrow = Shape("rightArrow", string.Empty, null, style:
            "<wps:style><a:lnRef idx=\"2\"><a:srgbClr val=\"4472C4\"><a:shade val=\"50000\"/></a:srgbClr></a:lnRef><a:fillRef idx=\"1\"><a:srgbClr val=\"4472C4\"/></a:fillRef><a:effectRef idx=\"0\"><a:srgbClr val=\"000000\"/></a:effectRef><a:fontRef idx=\"minor\"><a:schemeClr val=\"lt1\"/></a:fontRef></wps:style>");
        var connector = Shape("straightConnector1", "<a:ln w=\"19050\"><a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill><a:tailEnd type=\"triangle\"/></a:ln>", null);
        var group = "<wpg:wgp><wpg:cNvGrpSpPr/><wpg:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1828800\" cy=\"457200\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"3657600\" cy=\"914400\"/></a:xfrm></wpg:grpSpPr>" +
            Child("rect", 0, 0, 1828800, 914400, "70AD47") + Child("rect", 1828800, 0, 1828800, 914400, "FFC000") + "</wpg:wgp>";

        var xml =
            $"<w:document {Ns}><w:body>" +
            "<w:p>" + Anchor(1, 0, 0, 1828800, 457200, "<wp:wrapSquare wrapText=\"bothSides\"/>", "wps", box, WpsUri) +
            Anchor(2, 3657600, 0, 1371600, 914400, "<wp:wrapNone/>", "wps", ellipse, WpsUri) +
            "<w:r><w:t>Texto que rodea el cuadro de texto flotante de la izquierda.</w:t></w:r></w:p>" +
            "<w:p>" + Anchor(3, 0, 914400, 914400, 457200, "<wp:wrapNone/>", "wps", arrow, WpsUri) +
            Anchor(4, 1371600, 914400, 1371600, 457200, "<wp:wrapNone/>", "wps", connector, WpsUri) +
            Anchor(5, 3657600, 914400, 1828800, 457200, "<wp:wrapNone/>", "wpg", group, WpgUri) + "<w:r><w:t>Formas</w:t></w:r></w:p>" +
            "<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>" +
            "</w:body></w:document>";

        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            AddStyles(main);
            main.Document = new Document(xml);
        }

        return stream.ToArray();
    }

    public static byte[] LongDocument(int pages, int seed = 7)
    {
        var random = new Random(seed);
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            AddStyles(main);
            main.Document = new Document(new Body());
            var body = main.Document.Body!;
            for (var page = 1; page <= pages; page++)
            {
                if (page % 10 == 1)
                {
                    body.Append(new Paragraph(
                        new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }),
                        new Run(new Text($"Capítulo {(page / 10) + 1}"))));
                }

                for (var p = 0; p < 8; p++)
                {
                    var paragraph = new Paragraph { RsidParagraphAddition = "00C0FFEE", RsidRunAdditionDefault = "00C0FFEE" };
                    for (var r = 0; r < 5; r++)
                    {
                        var run = new Run(new Text(Sentence(random, 11) + " ") { Space = SpaceProcessingModeValues.Preserve });
                        if (random.Next(6) == 0)
                        {
                            run.PrependChild(new RunProperties(random.Next(2) == 0 ? new Bold() : new Italic()));
                        }

                        paragraph.Append(run);
                    }

                    body.Append(paragraph);
                }

                if (page % 25 == 0)
                {
                    body.Append(Table(4, 3));
                }
            }

            body.Append(new SectionProperties(new PageSize { Width = 12240, Height = 15840 }));
        }

        return stream.ToArray();
    }

    private static string Sentence(Random random, int words)
    {
        var parts = new string[words];
        for (var i = 0; i < words; i++)
        {
            parts[i] = Words[random.Next(Words.Length)];
        }

        parts[0] = char.ToUpperInvariant(parts[0][0]) + parts[0][1..];
        return string.Join(' ', parts) + ".";
    }

    private static void AddStyles(MainDocumentPart main)
    {
        var styles = main.AddNewPart<StyleDefinitionsPart>();
        styles.Styles = new Styles(
            new Style(new StyleName { Val = "Normal" }) { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true },
            new Style(new StyleName { Val = "Title" }, new BasedOn { Val = "Normal" }, new StyleRunProperties(new FontSize { Val = "56" }))
            { Type = StyleValues.Paragraph, StyleId = "Title" },
            new Style(new StyleName { Val = "heading 1" }, new BasedOn { Val = "Normal" }, new StyleRunProperties(new Bold(), new FontSize { Val = "32" }))
            { Type = StyleValues.Paragraph, StyleId = "Heading1" },
            new Style(new StyleName { Val = "heading 2" }, new BasedOn { Val = "Normal" }, new StyleRunProperties(new Bold(), new FontSize { Val = "28" }))
            { Type = StyleValues.Paragraph, StyleId = "Heading2" },
            new Style(
                new StyleName { Val = "Table Grid" },
                new StyleTableProperties(new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "auto" },
                    new LeftBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "auto" },
                    new BottomBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "auto" },
                    new RightBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "auto" },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "auto" },
                    new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "auto" })))
            { Type = StyleValues.Table, StyleId = "TableGrid" },
            new Style(new StyleName { Val = "Hyperlink" }, new StyleRunProperties(new Color { Val = "0563C1" }, new Underline { Val = UnderlineValues.Single }))
            { Type = StyleValues.Character, StyleId = "Hyperlink" });
    }

    private static Table Table(int rows, int columns)
    {
        var table = new Table(new TableProperties(
            new TableWidth { Width = "0", Type = TableWidthUnitValues.Auto },
            new TableBorders(new TopBorder { Val = BorderValues.Single, Size = 4 }, new BottomBorder { Val = BorderValues.Single, Size = 4 })));
        var grid = new TableGrid();
        for (var c = 0; c < columns; c++)
        {
            grid.Append(new GridColumn { Width = "2000" });
        }

        table.Append(grid);
        for (var r = 0; r < rows; r++)
        {
            var row = new TableRow();
            for (var c = 0; c < columns; c++)
            {
                row.Append(new TableCell(new Paragraph(new Run(new Text($"Celda {r + 1},{c + 1}")))));
            }

            table.Append(row);
        }

        return table;
    }

    /// <summary>
    /// Tabla con estilo, celdas combinadas en horizontal (gridSpan) y en vertical (vMerge), bordes propios de celda
    /// y una tabla anidada.
    /// </summary>
    private static Table MergedTable()
    {
        static TableCell Cell(string text, params OpenXmlElement[] properties) =>
            new(new TableCellProperties(properties), new Paragraph(new Run(new Text(text))));

        var nested = new Table(
            new TableProperties(new TableStyle { Val = "TableGrid" }, new TableWidth { Width = "0", Type = TableWidthUnitValues.Auto }),
            new TableGrid(new GridColumn { Width = "1000" }, new GridColumn { Width = "1000" }),
            new TableRow(Cell("a"), Cell("b")));
        return new Table(
            new TableProperties(new TableStyle { Val = "TableGrid" }, new TableWidth { Width = "0", Type = TableWidthUnitValues.Auto }),
            new TableGrid(new GridColumn { Width = "2400" }, new GridColumn { Width = "2400" }, new GridColumn { Width = "2400" }),
            new TableRow(
                Cell("Encabezado combinado", new GridSpan { Val = 2 }),
                Cell("Tercera", new TableCellBorders(new BottomBorder { Val = BorderValues.Double, Size = 12, Space = 0, Color = "C00000" }))),
            new TableRow(
                Cell("Combinada en vertical", new VerticalMerge { Val = MergedCellValues.Restart }),
                Cell("Fila 2, columna 2"),
                new TableCell(nested, new Paragraph(new Run(new Text("Tras la anidada"))))),
            new TableRow(
                Cell(string.Empty, new VerticalMerge()),
                Cell("Fila 3, columna 2"),
                Cell("Fila 3, columna 3")));
    }

    private static Paragraph Raw(string xml) => new(xml);

    /// <summary>Imagen flotante: desplazada desde la columna y alineada arriba del párrafo, con ajuste cuadrado.</summary>
    private static DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor FloatingPicture(string relationshipId)
    {
        var xml =
            "<wp:anchor xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "distT=\"0\" distB=\"0\" distL=\"114300\" distR=\"114300\" simplePos=\"0\" relativeHeight=\"251658240\" " +
            "behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\">" +
            "<wp:simplePos x=\"0\" y=\"0\"/>" +
            "<wp:positionH relativeFrom=\"column\"><wp:posOffset>1905000</wp:posOffset></wp:positionH>" +
            "<wp:positionV relativeFrom=\"paragraph\"><wp:align>top</wp:align></wp:positionV>" +
            "<wp:extent cx=\"1828800\" cy=\"914400\"/><wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/>" +
            "<wp:wrapSquare wrapText=\"bothSides\"/><wp:docPr id=\"2\" name=\"Figura 2\" descr=\"Texto alternativo\"/>" +
            "<wp:cNvGraphicFramePr/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
            "<pic:pic><pic:nvPicPr><pic:cNvPr id=\"0\" name=\"figura.png\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            $"<pic:blipFill><a:blip r:embed=\"{relationshipId}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
            "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1828800\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
            "</pic:pic></a:graphicData></a:graphic></wp:anchor>";
        return new DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor(xml);
    }

    private static DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline Picture(string relationshipId)
    {
        var xml =
            "<wp:inline xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<wp:extent cx=\"914400\" cy=\"914400\"/><wp:docPr id=\"1\" name=\"Figura 1\"/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
            "<pic:pic><pic:nvPicPr><pic:cNvPr id=\"0\" name=\"figura.png\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            $"<pic:blipFill><a:blip r:embed=\"{relationshipId}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
            "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"914400\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
            "</pic:pic></a:graphicData></a:graphic></wp:inline>";
        return new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline(xml);
    }

    /// <summary>PNG de 1×1 píxel.</summary>
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
}
