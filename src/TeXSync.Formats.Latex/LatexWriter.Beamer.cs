using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Presentaciones con la clase beamer.
internal sealed partial class LatexWriter
{
    /// <summary>
    /// El tamaño de las diapositivas y los márgenes que no son los de la clase. <c>beamer</c> ya carga <c>geometry</c>:
    /// cargarlo otra vez con opciones no compila.
    /// </summary>
    public string BeamerPage()
    {
        var (margins, own) = (_page.Margins, Beamer.Margins);
        var options = new List<string> { "paperwidth=" + Millimeters(_page.Width), "paperheight=" + Millimeters(_page.Height) };
        if (!Beamer.Near(margins.Top, own.Top))
        {
            options.Add("top=" + Millimeters(margins.Top));
        }

        if (!Beamer.Near(margins.Bottom, own.Bottom))
        {
            options.Add("bottom=" + Millimeters(margins.Bottom));
        }

        var sides = Beamer.Near(margins.Left, own.Left) && Beamer.Near(margins.Right, own.Right)
            ? string.Empty
            : "\\setbeamersize{text margin left=" + Millimeters(margins.Left) + ",text margin right=" + Millimeters(margins.Right) + "}\n";
        return "\\geometry{" + string.Join(',', options) + "}\n" + sides;
    }
}
