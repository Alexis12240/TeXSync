using System.Globalization;
using System.IO.Compression;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <summary>
/// Paquete <c>.pptx</c> mínimo para una presentación nueva: el tema de Office, un patrón, las maquetas más usadas y una
/// diapositiva de título. Se importa como cualquier archivo, así la presentación nueva se edita y se guarda por la misma
/// ruta que una abierta.
/// </summary>
internal static class BlankPresentation
{
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n";
    private const string Office = OfficeNames.Relationships;
    private const string PresentationType = "application/vnd.openxmlformats-officedocument.presentationml.";
    private const string Namespaces = $"xmlns:a=\"{OfficeNames.Drawing}\" xmlns:r=\"{Office}\" xmlns:p=\"{PptxNames.Main}\"";

    /// <summary>Un marcador de una maqueta, en partes de la diapositiva.</summary>
    private sealed record Box(string Name, string? Type, int? Index, double X, double Y, double Width, double Height, string? Body = null, string? Styles = null);

    private static readonly Box Title = new("Título", "title", null, 0.06875, 0.05324, 0.8625, 0.19329);

    private static readonly (string Name, string? Type, Box[] Boxes)[] Layouts =
    [
        ("Diapositiva de título", "title",
        [
            new("Título", "ctrTitle", null, 0.125, 0.16366, 0.75, 0.34815, "anchor=\"b\"", "<a:lvl1pPr algn=\"ctr\"><a:defRPr sz=\"6000\"/></a:lvl1pPr>"),
            new("Subtítulo", "subTitle", 1, 0.125, 0.52523, 0.75, 0.24144, null, Unmarked(2400, "algn=\"ctr\"")),
        ]),
        ("Título y objetos", "obj", [Title, new("Marcador de contenido", null, 1, 0.06875, 0.26620, 0.8625, 0.63449)]),
        ("Encabezado de sección", "secHead",
        [
            new("Título", "title", null, 0.06823, 0.24931, 0.8625, 0.41597, "anchor=\"b\"", "<a:lvl1pPr><a:defRPr sz=\"6000\"/></a:lvl1pPr>"),
            new("Marcador de texto", "body", 1, 0.06823, 0.66921, 0.8625, 0.21875, null, Unmarked(2400, string.Empty)),
        ]),
        ("Dos objetos", "twoObj",
        [
            Title,
            new("Marcador de contenido", null, 1, 0.06875, 0.26620, 0.425, 0.63449),
            new("Marcador de contenido", null, 2, 0.50625, 0.26620, 0.425, 0.63449),
        ]),
        ("Solo el título", "titleOnly", [Title]),
        ("En blanco", "blank", []),
    ];

    public static byte[] Create(Length width, Length height, string language)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            var types = new StringBuilder(Declaration).Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">")
                .Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            void Add(string name, string type, string xml, params (string Type, string Target)[] relations)
            {
                types.Append(CultureInfo.InvariantCulture, $"<Override PartName=\"/{name}\" ContentType=\"{type}\"/>");
                Write(zip, name, Declaration + xml);
                if (relations.Length > 0)
                {
                    Write(zip, $"{Path.GetDirectoryName(name)!.Replace('\\', '/')}/_rels/{Path.GetFileName(name)}.rels", Relationships(relations));
                }
            }

            Write(zip, "_rels/.rels", Relationships([("officeDocument", "/ppt/presentation.xml")]));
            Add("ppt/presentation.xml", PresentationType + "presentation.main+xml", Presentation(width, height, language),
                ("slideMaster", "slideMasters/slideMaster1.xml"), ("slide", "slides/slide1.xml"), ("theme", "theme/theme1.xml"));
            Add("ppt/theme/theme1.xml", "application/vnd.openxmlformats-officedocument.theme+xml", Theme);
            Add("ppt/slideMasters/slideMaster1.xml", PresentationType + "slideMaster+xml", Master(width, height),
                [.. Layouts.Select((_, i) => ("slideLayout", $"../slideLayouts/slideLayout{i + 1}.xml")), ("theme", "../theme/theme1.xml")]);
            for (var i = 0; i < Layouts.Length; i++)
            {
                var (name, type, boxes) = Layouts[i];
                Add($"ppt/slideLayouts/slideLayout{i + 1}.xml", PresentationType + "slideLayout+xml",
                    $"<p:sldLayout {Namespaces} type=\"{type}\" preserve=\"1\"><p:cSld name=\"{name}\">{Tree(boxes.Concat(Footers), width, height, prompts: true)}</p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>",
                    ("slideMaster", "../slideMasters/slideMaster1.xml"));
            }

            Add("ppt/slides/slide1.xml", PresentationType + "slide+xml",
                $"<p:sld {Namespaces}><p:cSld>{Tree(Layouts[0].Boxes.Select(b => b with { Width = 0, Body = null, Styles = null }), width, height, prompts: false)}</p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>",
                ("slideLayout", "../slideLayouts/slideLayout1.xml"));
            Write(zip, "[Content_Types].xml", types.Append("</Types>").ToString());
        }

        return output.ToArray();
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(new UTF8Encoding(false).GetBytes(text));
    }

    private static string Relationships(IEnumerable<(string Type, string Target)> relations) =>
        Declaration + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
        + string.Concat(relations.Select((r, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"{Office}/{r.Type}\" Target=\"{r.Target}\"/>")) + "</Relationships>";

    private static string Presentation(Length width, Length height, string language)
    {
        var levels = string.Concat(Enumerable.Range(1, 9).Select(i =>
            $"<a:lvl{i}pPr marL=\"{(i - 1) * 457_200}\" algn=\"l\" defTabSz=\"914400\" rtl=\"0\" eaLnBrk=\"1\" latinLnBrk=\"0\" hangingPunct=\"1\"><a:defRPr sz=\"1800\" kern=\"1200\">{Look("mn")}</a:defRPr></a:lvl{i}pPr>"));
        return string.Create(CultureInfo.InvariantCulture, $"<p:presentation {Namespaces} saveSubsetFonts=\"1\"><p:sldMasterIdLst><p:sldMasterId id=\"2147483648\" r:id=\"rId1\"/></p:sldMasterIdLst>")
            + string.Create(CultureInfo.InvariantCulture, $"<p:sldIdLst><p:sldId id=\"256\" r:id=\"rId2\"/></p:sldIdLst><p:sldSz cx=\"{width.Emu}\" cy=\"{height.Emu}\"/><p:notesSz cx=\"6858000\" cy=\"9144000\"/>")
            + $"<p:defaultTextStyle><a:defPPr><a:defRPr lang=\"{Escape.Attribute(language)}\"/></a:defPPr>{levels}</p:defaultTextStyle></p:presentation>";
    }

    private static string Look(string font, string color = "tx1") =>
        $"<a:solidFill><a:schemeClr val=\"{color}\"/></a:solidFill><a:latin typeface=\"+{font}-lt\"/><a:ea typeface=\"+{font}-ea\"/><a:cs typeface=\"+{font}-cs\"/>";

    private static readonly Box[] Footers =
    [
        new("Marcador de fecha", "dt", 10, 0.06875, 0.92685, 0.225, 0.05324),
        new("Marcador de pie de página", "ftr", 11, 0.33125, 0.92685, 0.3375, 0.05324),
        new("Marcador de número de diapositiva", "sldNum", 12, 0.70625, 0.92685, 0.225, 0.05324),
    ];

    private static string Master(Length width, Length height)
    {
        Box[] boxes =
        [
            Title with { Body = "vert=\"horz\" lIns=\"91440\" tIns=\"45720\" rIns=\"91440\" bIns=\"45720\" rtlCol=\"0\" anchor=\"ctr\"" },
            new("Marcador de texto", "body", 1, 0.06875, 0.26620, 0.8625, 0.63449, "vert=\"horz\" lIns=\"91440\" tIns=\"45720\" rIns=\"91440\" bIns=\"45720\" rtlCol=\"0\""),
            Footer(0, "l"), Footer(1, "ctr"), Footer(2, "r"),
        ];
        var body = string.Concat(Enumerable.Range(1, 9).Select(i =>
            $"<a:lvl{i}pPr marL=\"{228_600 + ((i - 1) * 457_200)}\" indent=\"-228600\" algn=\"l\" defTabSz=\"914400\" rtl=\"0\" eaLnBrk=\"1\" latinLnBrk=\"0\" hangingPunct=\"1\"><a:lnSpc><a:spcPct val=\"90000\"/></a:lnSpc><a:spcBef><a:spcPts val=\"{(i == 1 ? 1000 : 500)}\"/></a:spcBef>"
            + $"<a:buFont typeface=\"Arial\"/><a:buChar char=\"•\"/><a:defRPr sz=\"{(i switch { 1 => 2800, 2 => 2400, 3 => 2000, _ => 1800 })}\" kern=\"1200\">{Look("mn")}</a:defRPr></a:lvl{i}pPr>"));
        var other = string.Concat(Enumerable.Range(1, 9).Select(i => $"<a:lvl{i}pPr marL=\"{(i - 1) * 457_200}\" algn=\"l\" defTabSz=\"914400\"><a:defRPr sz=\"1800\" kern=\"1200\">{Look("mn")}</a:defRPr></a:lvl{i}pPr>"));
        return $"<p:sldMaster {Namespaces}><p:cSld><p:bg><p:bgRef idx=\"1001\"><a:schemeClr val=\"bg1\"/></p:bgRef></p:bg>{Tree(boxes, width, height, prompts: true)}</p:cSld>"
            + "<p:clrMap bg1=\"lt1\" tx1=\"dk1\" bg2=\"lt2\" tx2=\"dk2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/>"
            + $"<p:sldLayoutIdLst>{string.Concat(Layouts.Select((_, i) => $"<p:sldLayoutId id=\"{2_147_483_649 + i}\" r:id=\"rId{i + 1}\"/>"))}</p:sldLayoutIdLst>"
            + $"<p:txStyles><p:titleStyle><a:lvl1pPr algn=\"l\" defTabSz=\"914400\" rtl=\"0\" eaLnBrk=\"1\" latinLnBrk=\"0\" hangingPunct=\"1\"><a:lnSpc><a:spcPct val=\"90000\"/></a:lnSpc><a:spcBef><a:spcPct val=\"0\"/></a:spcBef><a:buNone/><a:defRPr sz=\"4400\" kern=\"1200\">{Look("mj")}</a:defRPr></a:lvl1pPr></p:titleStyle>"
            + $"<p:bodyStyle>{body}</p:bodyStyle><p:otherStyle>{other}</p:otherStyle></p:txStyles></p:sldMaster>";

        static Box Footer(int index, string align) => Footers[index] with
        {
            Index = index + 2,
            Body = "vert=\"horz\" lIns=\"91440\" tIns=\"45720\" rIns=\"91440\" bIns=\"45720\" rtlCol=\"0\" anchor=\"ctr\"",
            Styles = $"<a:lvl1pPr algn=\"{align}\"><a:defRPr sz=\"1200\"><a:solidFill><a:schemeClr val=\"tx1\"><a:tint val=\"75000\"/></a:schemeClr></a:solidFill></a:defRPr></a:lvl1pPr>",
        };
    }

    /// <summary>Los nueve niveles sin viñeta ni sangría.</summary>
    private static string Unmarked(int size, string attributes) => string.Concat(Enumerable.Range(1, 9).Select(i =>
        $"<a:lvl{i}pPr marL=\"{(i - 1) * 457_200}\" indent=\"0\" {attributes}><a:buNone/><a:defRPr sz=\"{Math.Max(size - ((i - 1) * 400), 1600)}\"/></a:lvl{i}pPr>"));

    private static string Tree(IEnumerable<Box> boxes, Length width, Length height, bool prompts)
    {
        var xml = new StringBuilder("<p:spTree><p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"0\" cy=\"0\"/></a:xfrm></p:grpSpPr>");
        var id = 1;
        foreach (var box in boxes)
        {
            static long Of(double part, Length side) => (long)Math.Round(part * side.Emu);
            var place = box.Width == 0 ? "<p:spPr/>" : string.Create(CultureInfo.InvariantCulture,
                $"<p:spPr><a:xfrm><a:off x=\"{Of(box.X, width)}\" y=\"{Of(box.Y, height)}\"/><a:ext cx=\"{Of(box.Width, width)}\" cy=\"{Of(box.Height, height)}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr>");
            var text = !prompts ? "<a:p/>" : box.Type switch
            {
                "dt" or "ftr" => "<a:p/>",
                "sldNum" => "<a:p><a:fld id=\"{B6F15528-21DE-4FAA-801E-634DDDAF4B2B}\" type=\"slidenum\"><a:rPr/><a:t>‹Nº›</a:t></a:fld><a:endParaRPr/></a:p>",
                "title" or "ctrTitle" => "<a:p><a:r><a:rPr/><a:t>Haz clic para modificar el estilo de título del patrón</a:t></a:r></a:p>",
                _ => "<a:p><a:pPr lvl=\"0\"/><a:r><a:rPr/><a:t>Haz clic para modificar los estilos de texto del patrón</a:t></a:r></a:p>",
            };
            xml.Append(CultureInfo.InvariantCulture, $"<p:sp><p:nvSpPr><p:cNvPr id=\"{++id}\" name=\"{box.Name} {id - 1}\"/><p:cNvSpPr><a:spLocks noGrp=\"1\"/></p:cNvSpPr><p:nvPr><p:ph")
                .Append(box.Type is null ? string.Empty : $" type=\"{box.Type}\"").Append(box.Index is { } index ? string.Create(CultureInfo.InvariantCulture, $" idx=\"{index}\"") : string.Empty)
                .Append(CultureInfo.InvariantCulture, $"/></p:nvPr></p:nvSpPr>{place}<p:txBody><a:bodyPr{(box.Body is null ? string.Empty : " " + box.Body)}><a:normAutofit/></a:bodyPr><a:lstStyle>{box.Styles}</a:lstStyle>{text}</p:txBody></p:sp>");
        }

        return xml.Append("</p:spTree>").ToString();
    }

    private const string PlaceholderFill = "<a:solidFill><a:schemeClr val=\"phClr\"/></a:solidFill>";

    /// <summary>Colores y fuentes del tema de Office, con rellenos y líneas lisos.</summary>
    private const string Theme = $"<a:theme xmlns:a=\"{OfficeNames.Drawing}\" name=\"Tema de Office\"><a:themeElements><a:clrScheme name=\"Office\">" +
        "<a:dk1><a:sysClr val=\"windowText\" lastClr=\"000000\"/></a:dk1><a:lt1><a:sysClr val=\"window\" lastClr=\"FFFFFF\"/></a:lt1><a:dk2><a:srgbClr val=\"44546A\"/></a:dk2><a:lt2><a:srgbClr val=\"E7E6E6\"/></a:lt2>" +
        "<a:accent1><a:srgbClr val=\"4472C4\"/></a:accent1><a:accent2><a:srgbClr val=\"ED7D31\"/></a:accent2><a:accent3><a:srgbClr val=\"A5A5A5\"/></a:accent3><a:accent4><a:srgbClr val=\"FFC000\"/></a:accent4><a:accent5><a:srgbClr val=\"5B9BD5\"/></a:accent5><a:accent6><a:srgbClr val=\"70AD47\"/></a:accent6>" +
        "<a:hlink><a:srgbClr val=\"0563C1\"/></a:hlink><a:folHlink><a:srgbClr val=\"954F72\"/></a:folHlink></a:clrScheme>" +
        "<a:fontScheme name=\"Office\"><a:majorFont><a:latin typeface=\"Calibri Light\"/><a:ea typeface=\"\"/><a:cs typeface=\"\"/></a:majorFont><a:minorFont><a:latin typeface=\"Calibri\"/><a:ea typeface=\"\"/><a:cs typeface=\"\"/></a:minorFont></a:fontScheme>" +
        $"<a:fmtScheme name=\"Office\"><a:fillStyleLst>{PlaceholderFill}{PlaceholderFill}{PlaceholderFill}</a:fillStyleLst>" +
        $"<a:lnStyleLst><a:ln w=\"6350\">{PlaceholderFill}</a:ln><a:ln w=\"12700\">{PlaceholderFill}</a:ln><a:ln w=\"19050\">{PlaceholderFill}</a:ln></a:lnStyleLst>" +
        "<a:effectStyleLst><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle></a:effectStyleLst>" +
        $"<a:bgFillStyleLst>{PlaceholderFill}{PlaceholderFill}{PlaceholderFill}</a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>";
}
