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
    /// <param name="look">
    /// Estilos de un documento de otro formato que se guarda como Word: los del mismo identificador toman su aspecto, para que
    /// se vea igual que en su formato. <c>null</c> = el aspecto de un documento nuevo de Word.
    /// </param>
    public static byte[] Create(PageSetup page, string language, StyleSheet? look = null)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml", ContentTypes);
            Add(zip, "_rels/.rels", Declaration +
                $"<Relationships xmlns=\"{PackageRelationships}\"><Relationship Id=\"rId1\" Type=\"{OfficeNames.OfficeDocumentRelationship}\" Target=\"word/document.xml\"/></Relationships>");
            Add(zip, "word/_rels/document.xml.rels", Declaration +
                $"<Relationships xmlns=\"{PackageRelationships}\">" +
                $"<Relationship Id=\"rId1\" Type=\"{OfficeRelationships}/styles\" Target=\"styles.xml\"/>" +
                $"<Relationship Id=\"rId2\" Type=\"{OfficeRelationships}/settings\" Target=\"settings.xml\"/>" +
                "</Relationships>");
            Add(zip, "word/document.xml", Document(page));
            Add(zip, "word/styles.xml", Styles(page, language, look?.Paragraphs.ContainsKey("Normal") == true ? look : null, look));

            // Con una letra incrustada, Word la conserva al guardar.
            var settings = Settings(look is { KernsOnRequest: false } or { KeepsBrokenLines: true });
            Add(zip, "word/settings.xml", look?.DefaultParagraph.FontFamily is { } font && Fonts.InWord(font) is not null ? settings.Replace("<w:defaultTabStop", "<w:embedTrueTypeFonts/><w:defaultTabStop", StringComparison.Ordinal) : settings);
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
    /// <param name="keepsBrokenLines">
    /// Un renglón que acaba en un salto de línea no se estira aunque el párrafo vaya justificado, como en LaTeX.
    /// </param>
    private static string Settings(bool keepsBrokenLines) => Declaration +
        $"<w:settings xmlns:w=\"{Main}\">" +
        "<w:zoom w:percent=\"100\"/><w:defaultTabStop w:val=\"720\"/><w:characterSpacingControl w:val=\"doNotCompress\"/>" +
        "<w:compat>" + (keepsBrokenLines ? "<w:doNotExpandShiftReturn/>" : string.Empty) + "<w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat>" +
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

    /// <param name="look">El aspecto de los estilos de siempre; <c>null</c>, el de Word.</param>
    /// <param name="origin">El documento de origen, que puede traer además estilos propios.</param>
    private static string Styles(PageSetup page, string language, StyleSheet? look, StyleSheet? origin)
    {
        // Las tabulaciones de Encabezado y Pie centran y alinean a la derecha dentro del ancho del texto.
        var text = page.TextWidth();
        var tabs = $"<w:tabs><w:tab w:val=\"center\" w:pos=\"{Twips(text * 0.5)}\"/><w:tab w:val=\"right\" w:pos=\"{Twips(text)}\"/></w:tabs>";
        var normal = look?.Paragraphs["Normal"];
        var body = normal is null ? "Calibri" : normal.FontFamily ?? OtherFont;
        var size = normal is null ? "22" : HalfPoints(normal.FontSize);
        const string Headings = "Calibri Light";
        var lang = Escape.Attribute(language);

        static string Fonts(string font) => $"<w:rFonts w:ascii=\"{font}\" w:hAnsi=\"{font}\" w:eastAsia=\"{font}\" w:cs=\"{font}\"/>";

        string Paragraph(string id, string name, string pPr, string rPr, int priority, bool primary = true, string basedOn = "Normal")
        {
            if (look?.Paragraphs.GetValueOrDefault(id) is { } own)
            {
                (pPr, rPr) = (ParagraphLook(own, StyleReader.Justified(look)), RunLook(own, body, normal));
            }
            else if (look is not null && basedOn == "Normal")
            {
                basedOn = string.Empty; // La sangría y la justificación del cuerpo no son para un encabezado o una cita.
            }

            return
            $"<w:style w:type=\"paragraph\" w:styleId=\"{Escape.Attribute(id)}\"><w:name w:val=\"{name}\"/>" +
            (basedOn.Length > 0 ? $"<w:basedOn w:val=\"{basedOn}\"/>" : string.Empty) +
            "<w:next w:val=\"Normal\"/>" +
            $"<w:uiPriority w:val=\"{priority}\"/>" + (primary ? "<w:qFormat/>" : "<w:unhideWhenUsed/>") +
            (pPr.Length > 0 ? $"<w:pPr>{pPr}</w:pPr>" : string.Empty) +
            (rPr.Length > 0 ? $"<w:rPr>{rPr}</w:rPr>" : string.Empty) +
            "</w:style>";
        }

        // Entrada de un índice: el número, el título y la página a la derecha, con puntos hasta ella.
        string Contents(string id, string name, int indent, int number) => Paragraph(id, name,
            $"<w:tabs><w:tab w:val=\"left\" w:pos=\"{number}\"/><w:tab w:val=\"right\" w:leader=\"dot\" w:pos=\"{Twips(text)}\"/></w:tabs><w:spacing w:after=\"100\"/>" + (indent > 0 ? $"<w:ind w:left=\"{indent}\"/>" : string.Empty),
            string.Empty, id == "TableofFigures" ? 99 : 39, primary: false);

        // Título que no sale en el índice: a los integrados, Word siempre los cuenta.
        string Unlisted(int level) => Paragraph($"UnlistedHeading{level}", $"Título {level} sin índice", "<w:outlineLvl w:val=\"9\"/>", string.Empty, 40, primary: false, basedOn: $"Heading{level}");

        string Heading(int level, string before, string color, int size) => Paragraph(
            $"Heading{level}",
            $"heading {level}",
            $"<w:keepNext/><w:keepLines/><w:spacing w:before=\"{before}\" w:after=\"0\"/><w:outlineLvl w:val=\"{level - 1}\"/>",
            $"{Fonts(Headings)}<w:color w:val=\"{color}\"/><w:sz w:val=\"{size}\"/><w:szCs w:val=\"{size}\"/>",
            9);

        // Títulos más hondos que los de un documento nuevo, si el de origen los tiene.
        string Deeper(Func<int, int, string> style) =>
            string.Concat(Enumerable.Range(4, 6).Where(level => look?.Paragraphs.ContainsKey($"Heading{level}") == true).Select(style));

        var styles = new StringBuilder(Declaration)
            .Append(CultureInfo.InvariantCulture, $"<w:styles xmlns:w=\"{Main}\">")
            .Append("<w:docDefaults><w:rPrDefault><w:rPr>").Append(Fonts(body))
            .Append(CultureInfo.InvariantCulture, $"<w:sz w:val=\"{size}\"/><w:szCs w:val=\"{size}\"/><w:lang w:val=\"{lang}\" w:eastAsia=\"en-US\" w:bidi=\"ar-SA\"/>")
            .Append("</w:rPr></w:rPrDefault><w:pPrDefault><w:pPr>").Append(normal is null ? "<w:spacing w:after=\"160\" w:line=\"259\" w:lineRule=\"auto\"/>" : Spacing(normal)).Append("</w:pPr></w:pPrDefault></w:docDefaults>")
            .Append("<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/>")
            .Append(normal is null ? string.Empty : $"<w:pPr>{ParagraphLook(normal, StyleReader.Justified(look))}</w:pPr>{(Letters(normal, null) is { Length: > 0 } letters ? $"<w:rPr>{letters}</w:rPr>" : string.Empty)}").Append("</w:style>")
            .Append(Heading(1, "240", "2F5496", 32))
            .Append(Heading(2, "40", "2F5496", 26))
            .Append(Heading(3, "40", "1F3763", 24))
            .Append(Deeper((level, _) => Heading(level, "40", "1F3763", 22)))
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
            .Append(Deeper((level, _) => Unlisted(level)))
            .Append(Contents("TOC1", "toc 1", 0, 440))
            .Append(Contents("TOC2", "toc 2", 220, 880))
            .Append(Contents("TOC3", "toc 3", 440, 1320))
            .Append(Contents("TOC4", "toc 4", 660, 1760))
            .Append(Contents("TOC5", "toc 5", 880, 2200))
            .Append(Contents("TableofFigures", "table of figures", 0, 440))
            .Append(string.Concat(Enumerable.Range(1, 3).Select(level => Paragraph($"Index{level}", $"index {level}", $"<w:spacing w:after=\"0\"/><w:ind w:left=\"{level * 220}\" w:hanging=\"220\"/>", string.Empty, 99, primary: false))))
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

        // Los estilos propios del documento de origen, como el título de diapositiva, que además empieza página. Los que numeran
        // no: su lista la llevan los párrafos.
        var known = styles.ToString();
        var own = (origin?.Paragraphs ?? []).Where(s => s.Value is { Name: not null, List: null } && !known.Contains($"w:styleId=\"{Escape.Attribute(s.Key)}\"", StringComparison.Ordinal))
            .OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => Paragraph(s.Key, Escape.Attribute(s.Value.Name!), ParagraphLook(s.Value, StyleReader.Justified(origin!)), RunLook(s.Value, body, normal), s.Value.Priority, s.Value.Quick, basedOn: string.Empty)).ToList();

        return styles
            .Append("</w:tblBorders></w:tblPr></w:style>")
            .AppendJoin(string.Empty, own)
            .Append("<w:style w:type=\"numbering\" w:default=\"1\" w:styleId=\"NoList\"><w:name w:val=\"No List\"/><w:uiPriority w:val=\"99\"/>")
            .Append("<w:semiHidden/><w:unhideWhenUsed/></w:style>")
            .Append("</w:styles>")
            .ToString();
    }

    /// <summary>Fuente con la que se ve un documento que no dice la suya, como los de LaTeX.</summary>
    private const string OtherFont = "Times New Roman";

    private static string Spacing(ParagraphStyle style)
    {
        var (line, rule) = style.ExactLineHeight is { } exact ? (exact * 20, "exact")
            : style.MinimumLineHeight is { } least ? (least * 20, "atLeast")
            : (style.LineSpacing * 240 * style.FontSize / (Math.Round(style.FontSize * 2) / 2), "auto"); // Con la letra al medio punto, el renglón mide lo mismo.
        return $"<w:spacing w:before=\"{Twips(style.SpaceBefore)}\" w:after=\"{Twips(style.SpaceAfter)}\" w:line=\"{Math.Round(line).ToString(CultureInfo.InvariantCulture)}\" w:lineRule=\"{rule}\"/>";
    }

    /// <summary>Propiedades de párrafo que dan a un estilo de Word el aspecto de <paramref name="style"/>, en el orden del esquema.</summary>
    private static string ParagraphLook(ParagraphStyle style, string justified)
    {
        var xml = new StringBuilder();
        xml.Append(style.KeepWithNext ? "<w:keepNext/>" : string.Empty)
            .Append(style.KeepLinesTogether ? "<w:keepLines/>" : string.Empty)
            .Append(style.PageBreakBefore ? "<w:pageBreakBefore/>" : string.Empty)
            .Append(style.WidowControl ? string.Empty : "<w:widowControl w:val=\"0\"/>");
        if (!style.Tabs.IsEmpty)
        {
            xml.Append("<w:tabs>");
            foreach (var tab in style.Tabs)
            {
                var kind = tab.Alignment switch { TabAlignment.Center => "center", TabAlignment.Right => "right", TabAlignment.DecimalPoint => "decimal", TabAlignment.Clear => "clear", _ => "left" };
                var leader = tab.Leader switch { TabLeader.Dot => "dot", TabLeader.Hyphen => "hyphen", TabLeader.Underscore => "underscore", TabLeader.MiddleDot => "middleDot", _ => "none" };
                xml.Append(CultureInfo.InvariantCulture, $"<w:tab w:val=\"{kind}\" w:leader=\"{leader}\" w:pos=\"{Twips(tab.Position)}\"/>");
            }

            xml.Append("</w:tabs>");
        }

        var first = style.FirstLineIndent < 0 ? $"w:hanging=\"{Twips(-style.FirstLineIndent)}\"" : $"w:firstLine=\"{Twips(style.FirstLineIndent)}\"";
        var alignment = style.Alignment switch { ParagraphAlignment.Center => "center", ParagraphAlignment.Right => "right", ParagraphAlignment.Justify => justified, _ => "left" };
        return xml.Append(Spacing(style))
            .Append(CultureInfo.InvariantCulture, $"<w:ind w:left=\"{Twips(style.LeftIndent)}\" w:right=\"{Twips(style.RightIndent)}\" {first}/>")
            .Append(style.ContextualSpacing ? "<w:contextualSpacing/>" : string.Empty)
            .Append(CultureInfo.InvariantCulture, $"<w:jc w:val=\"{alignment}\"/>")
            .Append(CultureInfo.InvariantCulture, $"<w:outlineLvl w:val=\"{(style.HeadingLevel ?? 10) - 1}\"/>")
            .ToString();
    }

    private static string RunLook(ParagraphStyle style, string body, ParagraphStyle? normal)
    {
        var font = Escape.Attribute(style.FontFamily ?? body);
        var size = HalfPoints(style.FontSize);
        return $"<w:rFonts w:ascii=\"{font}\" w:hAnsi=\"{font}\" w:eastAsia=\"{font}\" w:cs=\"{font}\"/>" +
            (style.Bold ? "<w:b/><w:bCs/>" : string.Empty) + (style.Italic ? "<w:i/><w:iCs/>" : string.Empty) +
            (style.Color is { } color ? $"<w:color w:val=\"{color.TrimStart('#')}\"/>" : string.Empty) +
            Letters(style, normal) +
            $"<w:sz w:val=\"{size}\"/><w:szCs w:val=\"{size}\"/>";
    }

    /// <summary>El ancho y el ajuste de las letras de un estilo que hereda de <paramref name="normal"/>.</summary>
    private static string Letters(ParagraphStyle style, ParagraphStyle? normal)
    {
        static int WidthOf(ParagraphStyle style) => (int)Math.Round(WidthAtHalfPoint(style.FontSize) * (style.Text?.LetterScale ?? 1));
        var width = WidthOf(style);
        return (width != (normal is null ? 100 : WidthOf(normal)) || width != 100 ? $"<w:w w:val=\"{width}\"/>" : string.Empty) +
            (style.KernFrom is { } kern ? $"<w:kern w:val=\"{HalfPoints(Math.Max(kern, 0.5))}\"/>" : string.Empty);
    }

    /// <summary>
    /// Ancho, en tanto por ciento, con el que las letras ocupan lo mismo aunque Word redondee su tamaño al medio punto: las de
    /// LaTeX miden 10,91 y a 11 ya no cabrían en sus renglones.
    /// </summary>
    internal static int WidthAtHalfPoint(double points) => (int)Math.Round(points * 200 / Math.Max(Math.Round(points * 2), 1));

    private static string HalfPoints(double points) => Math.Round(points * 2).ToString(CultureInfo.InvariantCulture);

    private static string Twips(double points) => Math.Round(points * 20).ToString(CultureInfo.InvariantCulture);

    private static string Twips(Length length) => Math.Round(length.Emu / 635.0).ToString(CultureInfo.InvariantCulture);
}
