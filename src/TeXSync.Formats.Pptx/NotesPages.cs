using System.Globalization;

namespace TeXSync.Formats.Pptx;

/// <summary>El XML de una página de notas nueva y el de su patrón, que PowerPoint exige aunque la presentación no lo tuviera.</summary>
internal static class NotesPages
{
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n";
    private const string Namespaces = $"xmlns:a=\"{OfficeNames.Drawing}\" xmlns:r=\"{OfficeNames.Relationships}\" xmlns:p=\"{PptxNames.Main}\"";
    private const string Tree = "<p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"0\" cy=\"0\"/></a:xfrm></p:grpSpPr>";

    /// <summary>Una línea de las notas, con las propiedades de párrafo y de letra que se le den, ya escritas.</summary>
    public static string Paragraph(string text, string format, string letter) =>
        "<a:p>" + format + (text.Length == 0 ? string.Empty : $"<a:r>{letter}<a:t>{Escape.Text(text)}</a:t></a:r>") + "</a:p>";

    /// <summary>El cuadro del texto de una página de notas.</summary>
    /// <param name="box">Su sitio, en el patrón; una página lo toma de él.</param>
    public static string Body(int id, string text, string? box) => string.Create(CultureInfo.InvariantCulture,
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"Marcador de notas {id - 1}\"/><p:cNvSpPr><a:spLocks noGrp=\"1\"/></p:cNvSpPr><p:nvPr><p:ph type=\"body\" {(box is null ? string.Empty : "sz=\"quarter\" ")}idx=\"1\"/></p:nvPr></p:nvSpPr>")
        + $"<p:spPr>{box}</p:spPr><p:txBody><a:bodyPr/><a:lstStyle/>{string.Concat(text.Split('\n').Select(l => Paragraph(l, string.Empty, string.Empty)))}</p:txBody></p:sp>";

    public static string Page(string text) =>
        $"{Declaration}<p:notes {Namespaces}><p:cSld><p:spTree>{Tree}{Picture(string.Empty)}{Body(3, text, null)}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:notes>";

    /// <summary>El patrón de las notas: la diapositiva arriba, a su proporción, y el texto debajo.</summary>
    /// <param name="page">Tamaño de la hoja de notas.</param>
    /// <param name="ratio">Ancho de la diapositiva entre su alto.</param>
    public static string Master((long Width, long Height) page, double ratio)
    {
        string Box(double x, double y, double width, double height) => string.Create(CultureInfo.InvariantCulture,
            $"<a:xfrm><a:off x=\"{(long)(x * page.Width)}\" y=\"{(long)(y * page.Height)}\"/><a:ext cx=\"{(long)(width * page.Width)}\" cy=\"{(long)(height * page.Height)}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>");
        var tall = 0.3375 * page.Height;
        var wide = Math.Min(0.8 * page.Width, tall * ratio);
        var picture = Box((1 - (wide / page.Width)) / 2, 0.125, wide / page.Width, wide / ratio / page.Height) + "<a:noFill/><a:ln w=\"12700\"><a:solidFill><a:prstClr val=\"black\"/></a:solidFill></a:ln>";
        var levels = string.Concat(Enumerable.Range(1, 9).Select(i => string.Create(CultureInfo.InvariantCulture,
            $"<a:lvl{i}pPr marL=\"{(i - 1) * 457_200}\" algn=\"l\" defTabSz=\"914400\" rtl=\"0\" eaLnBrk=\"1\" latinLnBrk=\"0\" hangingPunct=\"1\"><a:defRPr sz=\"1200\" kern=\"1200\"><a:solidFill><a:schemeClr val=\"tx1\"/></a:solidFill><a:latin typeface=\"+mn-lt\"/><a:ea typeface=\"+mn-ea\"/><a:cs typeface=\"+mn-cs\"/></a:defRPr></a:lvl{i}pPr>")));
        return $"{Declaration}<p:notesMaster {Namespaces}><p:cSld><p:bg><p:bgRef idx=\"1001\"><a:schemeClr val=\"bg1\"/></p:bgRef></p:bg><p:spTree>{Tree}{Picture(picture)}{Body(3, string.Empty, Box(0.1, 0.48, 0.8, 0.4))}</p:spTree></p:cSld>"
            + "<p:clrMap bg1=\"lt1\" tx1=\"dk1\" bg2=\"lt2\" tx2=\"dk2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/>"
            + $"<p:notesStyle>{levels}</p:notesStyle></p:notesMaster>";
    }

    /// <summary>El hueco de la miniatura de la diapositiva.</summary>
    private static string Picture(string properties) =>
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Marcador de imagen de diapositiva 1\"/><p:cNvSpPr><a:spLocks noGrp=\"1\" noRot=\"1\" noChangeAspect=\"1\"/></p:cNvSpPr><p:nvPr><p:ph type=\"sldImg\"/></p:nvPr></p:nvSpPr><p:spPr>{properties}</p:spPr></p:sp>";
}
