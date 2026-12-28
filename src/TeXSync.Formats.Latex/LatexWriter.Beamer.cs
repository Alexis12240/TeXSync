using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Presentaciones con la clase beamer.
internal sealed partial class LatexWriter
{
    private readonly bool _isBeamer;

    /// <summary>Hay una diapositiva abierta.</summary>
    private bool _inSlide;

    /// <summary>Dónde empieza el contenido de la diapositiva abierta y si lleva título.</summary>
    private (int Start, bool Titled) _slide;

    /// <summary>La diapositiva abierta lleva un dibujo que beamer tiene que leer tal cual.</summary>
    private bool _fragileSlide;

    /// <summary>Las notas del orador de la diapositiva abierta.</summary>
    private string? _notes;

    /// <summary>Dónde van las opciones de la diapositiva abierta.</summary>
    private int _slideOptions;

    private bool _hasTitlePage;

    private string BeamerClass(double size)
    {
        // Los tamaños que trae la clase (extsizes); el texto de otro tamaño toma el más cercano.
        var nearest = ((int[])[8, 9, 10, 11, 12, 14, 17, 20]).MinBy(s => Math.Abs(s - size));
        var options = new List<string> { Invariant($"{nearest}pt") };
        if (Beamer.RatioOf(_page) is { } ratio && ratio != "43")
        {
            options.Add("aspectratio=" + ratio);
        }

        if (_fromTop)
        {
            options.Add("t");
        }

        // La clase carga xcolor: su opción va antes. Con «xcolor=table» no compilaría donde falta colortbl.
        var before = _packages.Exists(p => p.Name == "xcolor" && p.Options.Contains("table")) ? "\\IfFileExists{colortbl.sty}{\\PassOptionsToPackage{table}{xcolor}}{}\n" : string.Empty;
        return before + "\\documentclass[" + string.Join(',', options) + "]{beamer}\n";
    }

    /// <summary>Sin los botones de navegación, que no estaban en el original, y con su página si no es una de la clase.</summary>
    private string BeamerSetup() => "\\setbeamertemplate{navigation symbols}{}\n" + (Beamer.RatioOf(_page) is null || !SameMargins() ? BeamerPage() : string.Empty);

    private bool SameMargins() => Beamer.Near(_page.Margins.Left, Beamer.Margins.Left) && Beamer.Near(_page.Margins.Right, Beamer.Margins.Right)
        && Beamer.Near(_page.Margins.Top, Beamer.Margins.Top) && Beamer.Near(_page.Margins.Bottom, Beamer.Margins.Bottom);

    private void OpenSlide(StringBuilder tex, Block first)
    {
        CloseSlide(tex);
        _inSlide = true;
        tex.Append("\\begin{frame}");
        _slide = (tex.Length, false);
        _fragileSlide = false;
        _notes = (first as Paragraph)?.Notes;
        _slideOptions = tex.Length;
        if (first is Paragraph { StyleId: Slides.TitleStyle } title && Inlines(title.Inlines, _styles.Resolve(title), heading: true, _textWidth).Trim() is { Length: > 0 } text)
        {
            tex.Append('{').Append(text).Append('}');
            _slide = (tex.Length, true);
        }

        tex.Append('\n');
    }

    /// <summary>Viene de PowerPoint, donde el texto empieza bajo el título y no a media altura.</summary>
    private readonly bool _fromTop;

    /// <summary>La columna de la diapositiva que se está escribiendo.</summary>
    private SlideColumn? _openColumn;

    /// <summary>Pasa a la columna de un bloque, o fuera de todas; devuelve el ancho que tiene.</summary>
    private double EnterColumn(StringBuilder tex, SlideColumn? column)
    {
        if (column?.Group != _openColumn?.Group)
        {
            CloseColumns(tex);
        }

        if (column is not null)
        {
            tex.Append(_openColumn is null ? "\n\\begin{columns}[T]\n" : "\n\\end{column}\n")
                .Append("\\begin{column}{").Append(Number(column.Width)).Append("\\textwidth}\n");
        }

        _openColumn = column;
        return _textWidth * (column?.Width ?? 1);
    }

    private void CloseColumns(StringBuilder tex)
    {
        if (_openColumn is not null)
        {
            tex.Append("\n\\end{column}\n\\end{columns}\n\n");
            _openColumn = null;
        }
    }

    private void CloseSlide(StringBuilder tex)
    {
        if (_inSlide)
        {
            var first = _slide.Start;
            while (first < tex.Length && char.IsWhiteSpace(tex[first]))
            {
                first++;
            }

            // Un contenido que empieza por un grupo se tomaría por el título o el subtítulo; por un corchete, por las opciones.
            if (first < tex.Length && (tex[first] == '{' || (!_slide.Titled && tex[first] is '[' or '<')))
            {
                tex.Insert(_slide.Start, _slide.Titled ? "{}" : "{}{}");
            }

            CloseColumns(tex);
            if (_fragileSlide)
            {
                tex.Insert(_slideOptions, "[fragile]");
            }

            var end = tex.Length;
            while (end > 0 && tex[end - 1] == '\n')
            {
                end--;
            }

            tex.Length = end;
            if (_notes is { } notes)
            {
                tex.Append("\n\n\\note{").AppendJoin("\\par\n", notes.Split('\n').Select(l => PlainText(l, heading: false).Trim())).Append('}');
                _notes = null;
            }

            tex.Append("\n\\end{frame}\n\n");
            _inSlide = false;
        }
    }

    /// <summary>Lo que en una diapositiva tiene su propia orden: portada, subtítulo y títulos de recuadro. Falso si es texto normal.</summary>
    private bool WriteSlideText(StringBuilder tex, Paragraph paragraph, ParagraphStyle style, double available)
    {
        if (style.Id is not ("Title" or "Subtitle" or Slides.SubtitleStyle or Slides.BlockTitleStyle) && HeadingOf(paragraph) is null)
        {
            return false;
        }

        var text = Inlines(paragraph.Inlines, style, heading: true, available).Trim();
        if (text.Length == 0)
        {
            return true;
        }

        switch (style.Id)
        {
            case "Title" when !_hasTitlePage && Source is null:
                _hasTitlePage = true;
                _definitions.Add("\\title{" + text + "}");
                _definitions.Add("\\date{}");
                tex.Append("\\titlepage\n\n");
                return true;
            case "Subtitle" when _hasTitlePage && Source is null:
                var known = _definitions.FindIndex(d => d.StartsWith("\\subtitle{", StringComparison.Ordinal));
                if (known < 0)
                {
                    _definitions.Add("\\subtitle{" + text + "}");
                }
                else
                {
                    _definitions[known] = _definitions[known][..^1] + "\\\\ " + text + "}";
                }

                return true;
            case "Title" or "Subtitle":
                return false;
            case Slides.SubtitleStyle:
                tex.Append("\\framesubtitle{").Append(text).Append("}\n\n");
                return true;
            default:
                // Una sección no se ve dentro de una diapositiva: su título va como texto.
                tex.Append("\\structure{\\textbf{").Append(text).Append("}}\n\n");
                return true;
        }
    }

    /// <summary>La etiqueta de una lista en beamer, que no admite enumitem: una muestra de su primer número (<c>[(a)]</c>).</summary>
    private static string BeamerLabel(ListDefinition? definition, int depth)
    {
        if (definition?.Level(depth) is not { } level || Label(definition, depth) is not { } label || label == DefaultLabels[depth] || (depth > 0 && label == @"\arabic*."))
        {
            return string.Empty;
        }

        var sample = level.Format switch
        {
            NumberFormat.LowerLetter => "a",
            NumberFormat.UpperLetter => "A",
            NumberFormat.LowerRoman => "i",
            NumberFormat.UpperRoman => "I",
            _ => "1",
        };
        var own = "%" + (depth + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return "[" + Escape(level.Text.Replace(own, "\u0001", StringComparison.Ordinal)).Replace("\u0001", sample, StringComparison.Ordinal) + "]";
    }

    /// <summary>El número con el que sigue una lista, si no empieza en el 1.</summary>
    private string BeamerStart(ListDefinition? definition, int list, int depth)
    {
        if (!_isBeamer)
        {
            return string.Empty;
        }

        var start = _counters.TryGetValue((SequenceOf(definition, list), depth), out var done) ? done + 1 : definition?.Level(depth)?.Start ?? 1;
        return start == 1 ? string.Empty : Invariant($"\\setcounter{{enum{((string[])["i", "ii", "iii", "iv"])[Math.Min(depth, 3)]}}}{{{start - 1}}}\n");
    }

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
