using System.Globalization;
using System.IO.Compression;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Paquete <c>.docx</c> mínimo para un documento nuevo en blanco: un párrafo vacío, la página pedida y los estilos
/// integrados de Word más usados (Normal, títulos, lista, cita, encabezado, pie, tabla). Se importa como cualquier
/// archivo, así el documento nuevo tiene instantánea y se edita y se guarda por la misma ruta que uno abierto.
/// </summary>
internal static class BlankPackage
{
    private const string Main = WordNames.Main;
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <param name="page">Tamaño y márgenes de la página.</param>
    /// <param name="language">Idioma del texto (etiqueta BCP 47, por ejemplo <c>es-MX</c>).</param>
    public static byte[] Create(PageSetup page, string language)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml", ContentTypes);
            Add(zip, "_rels/.rels", Declaration +
                $"<Relationships xmlns=\"{PackageRelationships}\"><Relationship Id=\"rId1\" Type=\"{WordNames.OfficeDocumentRelationship}\" Target=\"word/document.xml\"/></Relationships>");
            Add(zip, "word/_rels/document.xml.rels", Declaration +
                $"<Relationships xmlns=\"{PackageRelationships}\">" +
                $"<Relationship Id=\"rId1\" Type=\"{OfficeRelationships}/styles\" Target=\"styles.xml\"/>" +
                $"<Relationship Id=\"rId2\" Type=\"{OfficeRelationships}/settings\" Target=\"settings.xml\"/>" +
                "</Relationships>");
            Add(zip, "word/document.xml", Document(page));
            Add(zip, "word/styles.xml", Styles(page, language));
            Add(zip, "word/settings.xml", Settings);
        }

        return output.ToArray();
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(new UTF8Encoding(false).GetBytes(text));
    }

    private const string ContentTypes = Declaration +
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
        "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
        "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>" +
        "<Override PartName=\"/word/settings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml\"/>" +
        "</Types>";

    /// <summary>Ajustes de un documento de Word actual: sin el modo de compatibilidad con versiones antiguas.</summary>
    private const string Settings = Declaration +
        $"<w:settings xmlns:w=\"{Main}\">" +
        "<w:zoom w:percent=\"100\"/><w:defaultTabStop w:val=\"720\"/><w:characterSpacingControl w:val=\"doNotCompress\"/>" +
        "<w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat>" +
        "</w:settings>";

    private static string Document(PageSetup page)
    {
        var m = page.Margins;
        var orientation = page.Orientation == PageOrientation.Landscape ? " w:orient=\"landscape\"" : string.Empty;
        return Declaration +
            $"<w:document xmlns:w=\"{Main}\" xmlns:r=\"{OfficeRelationships}\"><w:body><w:p/>" +
            $"<w:sectPr><w:pgSz w:w=\"{Twips(page.Width)}\" w:h=\"{Twips(page.Height)}\"{orientation}/>" +
            $"<w:pgMar w:top=\"{Twips(m.Top)}\" w:right=\"{Twips(m.Right)}\" w:bottom=\"{Twips(m.Bottom)}\" w:left=\"{Twips(m.Left)}\" " +
            $"w:header=\"{Twips(m.Header)}\" w:footer=\"{Twips(m.Footer)}\" w:gutter=\"{Twips(m.Gutter)}\"/>" +
            "<w:cols w:space=\"720\"/><w:docGrid w:linePitch=\"360\"/></w:sectPr></w:body></w:document>";
    }

    private static string Styles(PageSetup page, string language)
    {
        // Las tabulaciones de Encabezado y Pie centran y alinean a la derecha dentro del ancho del texto.
        var text = page.Width - page.Margins.Left - page.Margins.Right - page.Margins.Gutter;
        var tabs = $"<w:tabs><w:tab w:val=\"center\" w:pos=\"{Twips(text * 0.5)}\"/><w:tab w:val=\"right\" w:pos=\"{Twips(text)}\"/></w:tabs>";
        const string Body = "Calibri";
        const string Headings = "Calibri Light";
        var lang = Escape.Attribute(language);

        static string Fonts(string font) => $"<w:rFonts w:ascii=\"{font}\" w:hAnsi=\"{font}\" w:eastAsia=\"{font}\" w:cs=\"{font}\"/>";

        static string Paragraph(string id, string name, string pPr, string rPr, int priority, bool primary = true, string basedOn = "Normal") =>
            $"<w:style w:type=\"paragraph\" w:styleId=\"{id}\"><w:name w:val=\"{name}\"/>" +
            (basedOn.Length > 0 ? $"<w:basedOn w:val=\"{basedOn}\"/>" : string.Empty) +
            "<w:next w:val=\"Normal\"/>" +
            $"<w:uiPriority w:val=\"{priority}\"/>" + (primary ? "<w:qFormat/>" : "<w:unhideWhenUsed/>") +
            (pPr.Length > 0 ? $"<w:pPr>{pPr}</w:pPr>" : string.Empty) +
            (rPr.Length > 0 ? $"<w:rPr>{rPr}</w:rPr>" : string.Empty) +
            "</w:style>";

        // Entrada de un índice: el número, el título y la página a la derecha, con puntos hasta ella.
        string Contents(string id, string name, int indent, int number) => Paragraph(id, name,
            $"<w:tabs><w:tab w:val=\"left\" w:pos=\"{number}\"/><w:tab w:val=\"right\" w:leader=\"dot\" w:pos=\"{Twips(text)}\"/></w:tabs><w:spacing w:after=\"100\"/>" + (indent > 0 ? $"<w:ind w:left=\"{indent}\"/>" : string.Empty),
            string.Empty, id == "TableofFigures" ? 99 : 39, primary: false);

        // Título que no sale en el índice: a los integrados, Word siempre los cuenta.
        static string Unlisted(int level) => Paragraph($"UnlistedHeading{level}", $"Título {level} sin índice", "<w:outlineLvl w:val=\"9\"/>", string.Empty, 40, primary: false, basedOn: $"Heading{level}");

        static string Heading(int level, string before, string color, int size) => Paragraph(
            $"Heading{level}",
            $"heading {level}",
            $"<w:keepNext/><w:keepLines/><w:spacing w:before=\"{before}\" w:after=\"0\"/><w:outlineLvl w:val=\"{level - 1}\"/>",
            $"{Fonts(Headings)}<w:color w:val=\"{color}\"/><w:sz w:val=\"{size}\"/><w:szCs w:val=\"{size}\"/>",
            9);

        var styles = new StringBuilder(Declaration)
            .Append(CultureInfo.InvariantCulture, $"<w:styles xmlns:w=\"{Main}\">")
            .Append("<w:docDefaults><w:rPrDefault><w:rPr>").Append(Fonts(Body))
            .Append(CultureInfo.InvariantCulture, $"<w:sz w:val=\"22\"/><w:szCs w:val=\"22\"/><w:lang w:val=\"{lang}\" w:eastAsia=\"en-US\" w:bidi=\"ar-SA\"/>")
            .Append("</w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after=\"160\" w:line=\"259\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>")
            .Append("<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/></w:style>")
            .Append(Heading(1, "240", "2F5496", 32))
            .Append(Heading(2, "40", "2F5496", 26))
            .Append(Heading(3, "40", "1F3763", 24))
            .Append(Paragraph("Title", "Title", "<w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/><w:contextualSpacing/>",
                $"{Fonts(Headings)}<w:spacing w:val=\"-10\"/><w:kern w:val=\"28\"/><w:sz w:val=\"56\"/><w:szCs w:val=\"56\"/>", 10))
            .Append(Paragraph("Subtitle", "Subtitle", string.Empty,
                "<w:color w:val=\"5A5A5A\"/><w:spacing w:val=\"15\"/><w:sz w:val=\"22\"/><w:szCs w:val=\"22\"/>", 11))
            .Append(Paragraph("NoSpacing", "No Spacing", "<w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>", string.Empty, 1, basedOn: string.Empty))
            .Append(Paragraph("Quote", "Quote", "<w:spacing w:before=\"200\"/><w:ind w:left=\"864\" w:right=\"864\"/><w:jc w:val=\"center\"/>",
                "<w:i/><w:iCs/><w:color w:val=\"404040\"/>", 29))
            .Append(Paragraph("ListParagraph", "List Paragraph", "<w:ind w:left=\"720\"/><w:contextualSpacing/>", string.Empty, 34))
            .Append(Paragraph("Caption", "caption", "<w:spacing w:after=\"200\" w:line=\"240\" w:lineRule=\"auto\"/>",
                "<w:i/><w:iCs/><w:color w:val=\"44546A\"/><w:sz w:val=\"18\"/><w:szCs w:val=\"18\"/>", 35))
            .Append(Paragraph("Header", "header", $"{tabs}<w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>", string.Empty, 99, primary: false))
            .Append(Paragraph("Footer", "footer", $"{tabs}<w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>", string.Empty, 99, primary: false))
            .Append(Paragraph("TOCHeading", "TOC Heading", "<w:outlineLvl w:val=\"9\"/>", string.Empty, 39, basedOn: "Heading1"))
            .Append(Unlisted(1))
            .Append(Unlisted(2))
            .Append(Unlisted(3))
            .Append(Contents("TOC1", "toc 1", 0, 440))
            .Append(Contents("TOC2", "toc 2", 220, 880))
            .Append(Contents("TOC3", "toc 3", 440, 1320))
            .Append(Contents("TOC4", "toc 4", 660, 1760))
            .Append(Contents("TOC5", "toc 5", 880, 2200))
            .Append(Contents("TableofFigures", "table of figures", 0, 440))
            .Append(Paragraph("FootnoteText", "footnote text", "<w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>", "<w:sz w:val=\"20\"/><w:szCs w:val=\"20\"/>", 99, primary: false))
            .Append("<w:style w:type=\"character\" w:default=\"1\" w:styleId=\"DefaultParagraphFont\"><w:name w:val=\"Default Paragraph Font\"/>")
            .Append("<w:uiPriority w:val=\"1\"/><w:semiHidden/><w:unhideWhenUsed/></w:style>")
            .Append("<w:style w:type=\"table\" w:default=\"1\" w:styleId=\"TableNormal\"><w:name w:val=\"Normal Table\"/><w:uiPriority w:val=\"99\"/>")
            .Append("<w:semiHidden/><w:unhideWhenUsed/><w:tblPr><w:tblInd w:w=\"0\" w:type=\"dxa\"/><w:tblCellMar><w:top w:w=\"0\" w:type=\"dxa\"/>")
            .Append("<w:left w:w=\"108\" w:type=\"dxa\"/><w:bottom w:w=\"0\" w:type=\"dxa\"/><w:right w:w=\"108\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr></w:style>")
            .Append("<w:style w:type=\"table\" w:styleId=\"TableGrid\"><w:name w:val=\"Table Grid\"/><w:basedOn w:val=\"TableNormal\"/><w:uiPriority w:val=\"39\"/>")
            .Append("<w:pPr><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/></w:pPr><w:tblPr><w:tblBorders>");
        foreach (var side in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
        {
            styles.Append(CultureInfo.InvariantCulture, $"<w:{side} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"auto\"/>");
        }

        return styles
            .Append("</w:tblBorders></w:tblPr></w:style>")
            .Append("<w:style w:type=\"numbering\" w:default=\"1\" w:styleId=\"NoList\"><w:name w:val=\"No List\"/><w:uiPriority w:val=\"99\"/>")
            .Append("<w:semiHidden/><w:unhideWhenUsed/></w:style>")
            .Append("</w:styles>")
            .ToString();
    }

    private static string Twips(Length length) => Math.Round(length.Emu / 635.0).ToString(CultureInfo.InvariantCulture);
}
