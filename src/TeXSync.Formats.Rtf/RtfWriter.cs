using System.Globalization;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Rtf;

/// <summary>
/// Escribe un trozo como RTF para pegarlo con formato en los programas que no leen HTML (WordPad, Outlook, muchos
/// editores de escritorio). Los títulos van con los estilos de título de Word por nombre; el resto del formato, resuelto
/// en cada párrafo y fragmento, porque el que recibe no conoce los estilos del documento. Lleva listas de Word con su
/// número escrito, tablas (también anidadas), imágenes PNG, JPEG, EMF y WMF, y formas.
/// </summary>
/// <param name="png">Convierte a PNG una imagen que RTF no tiene (GIF, BMP, TIFF); <c>null</c> si no se puede.</param>
/// <param name="equation">El OMML de una ecuación; sin él, va como código LaTeX.</param>
internal sealed class RtfWriter(Clipping clipping, Func<Resource, byte[]?>? png, Func<Equation, string>? equation = null)
{
    private readonly StyleSheet _styles = clipping.Styles;
    private readonly List<string> _fonts = ["Calibri"];
    private readonly List<string> _colors = [];
    private readonly ListCounter _counter = new(clipping.Styles);
    private readonly SortedSet<int> _lists = [];

    public string Write()
    {
        var body = new StringBuilder();
        WriteBlocks(body, clipping.Blocks, 1);

        var rtf = new StringBuilder(@"{\rtf1\ansi\ansicpg1252\deff0\uc1");
        rtf.Append(@"{\fonttbl");
        for (var i = 0; i < _fonts.Count; i++)
        {
            rtf.Append(Invariant($@"{{\f{i}\fnil\fcharset0 ")).Append(Escape(_fonts[i])).Append(";}");
        }

        rtf.Append(@"}{\colortbl;");
        foreach (var color in _colors)
        {
            var value = Convert.FromHexString(color);
            rtf.Append(Invariant($@"\red{value[0]}\green{value[1]}\blue{value[2]};"));
        }

        rtf.Append('}');

        // Los títulos, por su nombre en inglés: así Word y LibreOffice los ponen con su estilo de título.
        rtf.Append(@"{\stylesheet{\ql\snext0 Normal;}");
        for (var level = 1; level <= 6; level++)
        {
            rtf.Append(Invariant($@"{{\s{level}\ql\outlinelevel{level - 1}\sbasedon0\snext0 heading {level};}}"));
        }

        rtf.Append('}');
        WriteLists(rtf);
        return rtf.Append(@"\pard\plain ").Append(body).Append('}').ToString();
    }

    /// <summary>
    /// Bloques de un contenedor; <paramref name="depth"/> es el nivel de tabla (1 fuera de las tablas o en la de fuera,
    /// 2 en una anidada...). <paramref name="last"/>: cómo termina el último párrafo (<c>\cell</c> en una celda).
    /// </summary>
    private void WriteBlocks(StringBuilder rtf, IReadOnlyList<Block> blocks, int depth, string? last = null, bool inTable = false)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            var end = i == blocks.Count - 1 && last is not null ? last : @"\par";
            switch (blocks[i])
            {
                case Paragraph paragraph:
                    WriteParagraph(rtf, paragraph, inTable ? depth : 0, end);
                    break;
                case Table table:
                    WriteTable(rtf, table, inTable ? depth + 1 : 1);
                    if (i == blocks.Count - 1 && last is not null)
                    {
                        // Una celda termina en un párrafo.
                        WriteParagraph(rtf, new Paragraph(null, []), depth, last);
                    }

                    break;
                default:
                    WriteParagraph(rtf, new Paragraph(null, [new TextRun(blocks[i].PlainText)]), inTable ? depth : 0, end);
                    break;
            }
        }
    }

    /// <param name="depth">Nivel de tabla del párrafo; 0 fuera de las tablas.</param>
    private void WriteParagraph(StringBuilder rtf, Paragraph paragraph, int depth, string end)
    {
        var style = _styles.Resolve(paragraph);
        var label = _counter.Next(paragraph);
        rtf.Append(@"\pard\plain");
        if (style.HeadingLevel is >= 1 and <= 6 and var heading)
        {
            rtf.Append(Invariant($@"\s{heading}\outlinelevel{heading - 1}"));
        }

        rtf.Append((paragraph.Alignment ?? style.Alignment) switch
        {
            ParagraphAlignment.Center => @"\qc",
            ParagraphAlignment.Right => @"\qr",
            ParagraphAlignment.Justify => @"\qj",
            _ => @"\ql",
        });
        rtf.Append(Invariant($@"\li{Twips(style.LeftIndent)}\ri{Twips(style.RightIndent)}\fi{Twips(style.FirstLineIndent)}\sb{Twips(style.SpaceBefore)}\sa{Twips(style.SpaceAfter)}"));
        if (style.ExactLineHeight is { } exact)
        {
            rtf.Append(Invariant($@"\sl-{Twips(exact)}\slmult0"));
        }
        else if (style.MinimumLineHeight is { } minimum)
        {
            rtf.Append(Invariant($@"\sl{Twips(minimum)}\slmult0"));
        }
        else if (Math.Abs(style.LineSpacing - 1) > 0.001)
        {
            rtf.Append(Invariant($@"\sl{(int)Math.Round(style.LineSpacing * 240)}\slmult1"));
        }

        if (depth > 0)
        {
            rtf.Append(Invariant($@"\intbl\itap{depth}"));
        }

        if (label is var (text, _) && _styles.ListOf(paragraph) is { } item)
        {
            _lists.Add(item.List);
            rtf.Append(Invariant($@"\ls{item.List}\ilvl{item.Level}"));
            rtf.Append(@"{\listtext\pard\plain ");
            AppendRun(rtf, text + "\t", default, style);
            rtf.Append('}');
        }

        rtf.Append(' ');
        foreach (var inline in paragraph.Inlines)
        {
            switch (inline)
            {
                case TextRun run when run.Text.Length > 0:
                    AppendRun(rtf, run.Text, run.Format, style);
                    break;
                case Image { Floating: not null } image when Picture(image.ResourceId, image.Width, image.Height, image.Crop) is { } fallback:
                    // Flota como en el documento; quien no entiende marcos la lee en línea de \shprslt.
                    WriteShape(rtf, new Shape(image.Width, image.Height, []) { Picture = image.ResourceId, Crop = image.Crop, Floating = image.Floating, Line = null }, null, fallback);
                    break;
                case Image image when Picture(image.ResourceId, image.Width, image.Height, image.Crop) is { } picture:
                    rtf.Append(@"{\*\shppict").Append(picture).Append('}');
                    break;
                case Equation formula when equation is not null:
                    var ink = style.Color is { } color ? Invariant($@"\cf{Color(color)}") : string.Empty;
                    rtf.Append(RtfMath.Write(equation(formula), Invariant($@"\f{Font("Cambria Math")}\fs{(int)Math.Round(style.FontSize * 2)}{ink}"), Escape));
                    break;
                case Equation formula:
                    AppendRun(rtf, formula.Display ? $"\\[{formula.Latex}\\]" : $"${formula.Latex}$", new RunFormat(Font: "Cambria Math"), style);
                    break;
                case PreservedInline preserved when preserved.Text.Length > 0:
                    AppendRun(rtf, preserved.Text, default, style);
                    break;
                case Note note:
                    var mark = note.Mark is { } own ? Escape(own) : @"\chftn";
                    rtf.Append(@"{\super ").Append(mark).Append('}').Append(note.AtEnd ? @"{\footnote\ftnalt " : @"{\footnote ").Append(@"\pard\plain {\super ").Append(mark).Append("} ");
                    AppendRun(rtf, string.Join('\n', note.Blocks.Select(b => b.PlainText)), default, _styles.Resolve("FootnoteText"));
                    rtf.Append('}');
                    break;
                case PreservedInline { Shape: { } shape }:
                    WriteShape(rtf, shape, null);
                    break;
            }
        }

        rtf.Append(end).Append("\r\n");
    }

    /// <summary>
    /// La imagen como <c>\pict</c>, con su recorte; en PNG si RTF no tiene su formato, o <c>null</c> si tampoco se puede
    /// convertir.
    /// </summary>
    private string? Picture(string resourceId, Length width, Length height, ImageCrop? crop)
    {
        if (clipping.Resources.Find(resourceId) is not { } resource)
        {
            return null;
        }

        var bytes = resource.Bytes.Span;
        string kind;
        switch (resource.ContentType)
        {
            case "image/png":
                kind = "pngblip";
                break;
            case "image/jpeg":
                kind = "jpegblip";
                break;
            case "image/x-emf" or "image/emf":
                kind = "emfblip";
                break;
            case "image/x-wmf" or "image/wmf":
                // RTF lleva el WMF sin su cabecera «colocable» de 22 bytes: el tamaño va en \picwgoal.
                kind = Invariant($@"wmetafile8\picw{(long)Math.Round(width.Inches * 2540)}\pich{(long)Math.Round(height.Inches * 2540)}");
                bytes = bytes.StartsWith((ReadOnlySpan<byte>)[0xD7, 0xCD, 0xC6, 0x9A]) ? bytes[22..] : bytes;
                break;
            default:
                if (png?.Invoke(resource) is not { } converted)
                {
                    return null;
                }

                kind = "pngblip";
                bytes = converted;
                break;
        }

        // El tamaño que se escribe es el de la imagen entera; el recorte, lo que se le quita a cada lado.
        var part = crop ?? default;
        var (w, h) = (width.Points / Math.Max(1 - part.Left - part.Right, 0.001), height.Points / Math.Max(1 - part.Top - part.Bottom, 0.001));
        var cropped = crop is null ? string.Empty : Invariant($@"\piccropl{Twips(w * part.Left)}\piccropt{Twips(h * part.Top)}\piccropr{Twips(w * part.Right)}\piccropb{Twips(h * part.Bottom)}");
        return Invariant($@"{{\pict\{kind}\picwgoal{Twips(w)}\pichgoal{Twips(h)}{cropped} {Convert.ToHexString(bytes)}}}");
    }

    /// <summary>
    /// Una forma o un grupo (<c>\shp</c>, <c>\shpgrp</c>) con su caja, su dibujo y su texto, como Word. Los programas que
    /// no entienden formas leen en su lugar el texto de <c>\shprslt</c>.
    /// </summary>
    /// <param name="group">El grupo que la contiene; <c>null</c> si flota en el texto.</param>
    /// <param name="fallback">Lo que va en <c>\shprslt</c> en vez de su texto.</param>
    private void WriteShape(StringBuilder rtf, Shape shape, Shape? group, string? fallback = null)
    {
        var grouped = group is not null;
        void Property(string name, object value) => rtf.Append(Invariant($@"{{\sp{{\sn {name}}}{{\sv {value}}}}}"));
        rtf.Append(shape.Children.IsEmpty ? @"{\shp{\*\shpinst" : @"{\shpgrp{\*\shpinst");

        // Cerca de 90° o 270° la caja se guarda tumbada (ancho y alto cambiados alrededor del centro), como Word.
        var (width, height) = (shape.Width.Points, shape.Height.Points);
        var lying = ((shape.Rotation % 180) + 180) % 180 is >= 45 and < 135;
        var (dx, dy) = lying ? ((width - height) / 2, (height - width) / 2) : (0, 0);
        (width, height) = lying ? (height, width) : (width, height);
        if (!grouped)
        {
            WritePlacement(rtf, shape, dx, dy, width, height, Property);
        }
        else
        {
            Property("relLeft", Twips(shape.X.Points + dx));
            Property("relTop", Twips(shape.Y.Points + dy));
            Property("relRight", Twips(shape.X.Points + dx + width));
            Property("relBottom", Twips(shape.Y.Points + dy + height));
        }

        if (shape.Rotation != 0)
        {
            Property("rotation", RtfShapes.Fixed(shape.Rotation));
        }

        if (!shape.Children.IsEmpty)
        {
            Property("groupLeft", 0);
            Property("groupTop", 0);
            Property("groupRight", Twips(shape.Width.Points));
            Property("groupBottom", Twips(shape.Height.Points));
            foreach (var child in shape.Children)
            {
                WriteShape(rtf, child, shape);
            }
        }
        else if (shape.Picture is { } resource)
        {
            Property("shapeType", 75);
            if (shape.Crop is { } crop)
            {
                Property("cropFromLeft", RtfShapes.Fixed(crop.Left));
                Property("cropFromTop", RtfShapes.Fixed(crop.Top));
                Property("cropFromRight", RtfShapes.Fixed(crop.Right));
                Property("cropFromBottom", RtfShapes.Fixed(crop.Bottom));
            }

            Property("fLine", 0);
            if (Picture(resource, shape.Width, shape.Height, null) is { } picture)
            {
                Property("pib", picture);
            }
        }
        else
        {
            WriteLeaf(rtf, shape, Property);
        }

        rtf.Append('}');
        if (!grouped)
        {
            var text = string.Join('\n', shape.Leaves().SelectMany(l => l.Blocks).Select(b => b.PlainText).Where(t => t.Length > 0));
            rtf.Append(@"{\shprslt ").Append(fallback ?? Escape(text)).Append('}');
        }

        rtf.Append('}');
    }

    /// <summary>La caja de una forma flotante y sus marcos; una en línea, en el punto del texto donde va.</summary>
    private static void WritePlacement(StringBuilder rtf, Shape shape, double dx, double dy, double width, double height, Action<string, object> property)
    {
        var floating = shape.Floating ?? new FloatingPlacement(AnchorFrame.Column, default(Length), PositionAlignment.None, AnchorFrame.Paragraph, default(Length), PositionAlignment.None, TextWrap.TopAndBottom);
        var (left, top) = (Twips((floating.OffsetX ?? default).Points + dx), Twips((floating.OffsetY ?? default).Points + dy));
        rtf.Append(Invariant($@"\shpleft{left}\shptop{top}\shpright{left + Twips(width)}\shpbottom{top + Twips(height)}\shpfhdr0"));
        rtf.Append(floating.HorizontalFrame switch
        {
            AnchorFrame.Page => @"\shpbxpage",
            AnchorFrame.Margin => @"\shpbxmargin",
            _ => @"\shpbxcolumn",
        });
        rtf.Append(floating.VerticalFrame switch
        {
            AnchorFrame.Page => @"\shpbypage",
            AnchorFrame.Margin => @"\shpbymargin",
            _ => @"\shpbypara",
        });
        rtf.Append(floating.Wrap switch
        {
            TextWrap.TopAndBottom => @"\shpwr1",
            TextWrap.Square => @"\shpwr2",
            TextWrap.Tight => @"\shpwr4",
            TextWrap.Through => @"\shpwr5",
            _ => @"\shpwr3",
        });
        rtf.Append(floating.Wrap == TextWrap.BehindText ? @"\shpfblwtxt1" : @"\shpfblwtxt0");
        if (floating.AlignX != PositionAlignment.None)
        {
            property("posh", (int)floating.AlignX);
        }

        if (floating.AlignY != PositionAlignment.None)
        {
            property("posv", (int)floating.AlignY);
        }

        property("fBehindDocument", floating.Wrap == TextWrap.BehindText ? 1 : 0);
    }

    /// <summary>Contorno, relleno, línea, flechas, márgenes y texto de una forma suelta.</summary>
    private void WriteLeaf(StringBuilder rtf, Shape shape, Action<string, object> property)
    {
        var outline = shape.Outline();
        property("shapeType", !outline.IsEmpty ? 0 : shape.Geometry switch
        {
            ShapeGeometry.RoundedRectangle => 2,
            ShapeGeometry.Ellipse => 3,
            ShapeGeometry.Diamond => 4,
            ShapeGeometry.Triangle => 5,
            ShapeGeometry.RightTriangle => 6,
            ShapeGeometry.RightArrow => 13,
            ShapeGeometry.LeftArrow => 66,
            ShapeGeometry.DownArrow => 67,
            ShapeGeometry.UpArrow => 68,
            ShapeGeometry.Line => 20,
            _ => shape.Blocks.IsEmpty ? 1 : 202,
        });
        property("fFlipH", shape.FlipHorizontal ? 1 : 0);
        property("fFlipV", shape.FlipVertical ? 1 : 0);
        RtfShapes.WritePaths(outline, property);
        var filled = true;
        if (shape.FillPicture is { } texture && Picture(texture, shape.Width, shape.Height, null) is { } blip)
        {
            property("fillType", shape.FillTiled ? 2 : 3);
            property("fillBlip", blip);
        }
        else if (shape.Gradient is { Stops.Length: >= 2 } gradient)
        {
            RtfShapes.WriteGradient(gradient, property);
        }
        else if (shape.Fill is { Length: 6 } fill)
        {
            property("fillColor", RtfShapes.Bgr(fill));
        }
        else
        {
            filled = false;
        }

        property("fFilled", filled ? 1 : 0);
        if (shape.Line is { Length: 6 } line)
        {
            property("lineColor", RtfShapes.Bgr(line));
            property("lineWidth", (long)Math.Round(shape.LineWidth * 12700));
        }

        property("fLine", shape.Line is { Length: 6 } ? 1 : 0);
        if (shape.HeadArrow)
        {
            property("lineStartArrowhead", 1);
        }

        if (shape.TailArrow)
        {
            property("lineEndArrowhead", 1);
        }

        property("dxTextLeft", shape.PaddingLeft.Emu);
        property("dyTextTop", shape.PaddingTop.Emu);
        property("dxTextRight", shape.PaddingRight.Emu);
        property("dyTextBottom", shape.PaddingBottom.Emu);
        property("anchorText", shape.TextAnchor switch
        {
            ShapeTextAnchor.Center => 1,
            ShapeTextAnchor.Bottom => 2,
            _ => 0,
        });
        if (!shape.Blocks.IsEmpty)
        {
            rtf.Append(@"{\shptxt ");
            WriteBlocks(rtf, shape.Blocks, 1);
            rtf.Append('}');
        }
    }

    /// <summary>Un fragmento de texto en su propio grupo, con su letra, tamaño, color y estilo resueltos.</summary>
    private void AppendRun(StringBuilder rtf, string text, RunFormat format, ParagraphStyle style)
    {
        if (text.Length == 0)
        {
            return;
        }

        rtf.Append(Invariant($@"{{\f{Font(format.Font ?? style.FontFamily)}\fs{(int)Math.Round((format.Size ?? style.FontSize) * 2)}"));
        if (format.Bold || style.Bold)
        {
            rtf.Append(@"\b");
        }

        if (format.Italic || style.Italic)
        {
            rtf.Append(@"\i");
        }

        if (format.Underline)
        {
            rtf.Append(format.UnderlineKind switch
            {
                UnderlineKind.DoubleLine => @"\uldb",
                UnderlineKind.Thick => @"\ulth",
                UnderlineKind.Dotted => @"\uld",
                UnderlineKind.Dashed => @"\uldash",
                UnderlineKind.Wave => @"\ulwave",
                UnderlineKind.Words => @"\ulw",
                _ => @"\ul",
            });
        }

        if (format.DoubleStrike)
        {
            rtf.Append(@"\striked1");
        }

        if (format.AllCaps)
        {
            rtf.Append(@"\caps");
        }

        if ((format.Color ?? style.Color) is { Length: 6 } color)
        {
            rtf.Append(Invariant($@"\cf{Color(color)}"));
        }

        if (format.Strike && !format.DoubleStrike)
        {
            rtf.Append(@"\strike");
        }

        if (format.SmallCaps)
        {
            rtf.Append(@"\scaps");
        }

        if (format.Highlight is { Length: 6 } highlight)
        {
            // \highlight solo admite los colores de Word; \chcbpat, cualquiera. Se ponen los dos.
            var index = Color(highlight);
            rtf.Append(Invariant($@"\chcbpat{index}\highlight{index}"));
        }

        rtf.Append(format.Script switch
        {
            ScriptPosition.Superscript => @"\super",
            ScriptPosition.Subscript => @"\sub",
            _ => string.Empty,
        });
        rtf.Append(' ').Append(Escape(text)).Append('}');
    }

    /// <summary>
    /// Una tabla: cada fila define sus celdas por su borde derecho (<c>\cellx</c>) y las combinaciones verticales. Una
    /// anidada (<paramref name="depth"/> &gt; 1) cierra sus celdas con <c>\nestcell</c> y sus filas en
    /// <c>\nesttableprops</c>, como Word.
    /// </summary>
    private void WriteTable(StringBuilder rtf, Table table, int depth)
    {
        var edges = new List<long>();
        long right = 0;
        foreach (var column in table.Grid)
        {
            right += Twips(column.Points);
            edges.Add(right);
        }

        var borders = _styles.BordersOf(table);
        var lined = borders.Top?.IsVisible == true || borders.InsideHorizontal?.IsVisible == true || borders.Left?.IsVisible == true;
        foreach (var row in table.Rows)
        {
            var definition = new StringBuilder(@"\trowd\trgaph108\trleft0");
            var column = 0;
            foreach (var cell in row.Cells)
            {
                column += Math.Max(cell.GridSpan, 1);
                definition.Append(cell.Merge switch
                {
                    VerticalMerge.Restart => @"\clvmgf",
                    VerticalMerge.Continue => @"\clvmrg",
                    _ => string.Empty,
                });
                definition.Append(cell.VerticalAlignment switch
                {
                    CellAlignment.Center => @"\clvertalc",
                    CellAlignment.Bottom => @"\clvertalb",
                    _ => string.Empty,
                });
                if (lined || cell.Borders.Top?.IsVisible == true)
                {
                    definition.Append(@"\clbrdrt\brdrs\brdrw10\clbrdrl\brdrs\brdrw10\clbrdrb\brdrs\brdrw10\clbrdrr\brdrs\brdrw10");
                }

                if (cell.Shading is { Length: 6 } shading)
                {
                    definition.Append(Invariant($@"\clcbpat{Color(shading)}"));
                }

                var edge = edges.Count == 0 ? column * 1440L : edges[Math.Min(column, edges.Count) - 1];
                definition.Append(Invariant($@"\cellx{edge}"));
            }

            var nested = depth > 1;
            if (!nested)
            {
                rtf.Append(definition).Append("\r\n");
            }

            foreach (var cell in row.Cells)
            {
                var blocks = cell.Blocks.IsEmpty ? [new Paragraph(null, [])] : cell.Blocks;
                WriteBlocks(rtf, blocks, depth, nested ? @"\nestcell" : @"\cell", inTable: true);
            }

            if (nested)
            {
                rtf.Append(Invariant($@"\pard\plain\intbl\itap{depth}{{\*\nesttableprops")).Append(definition).Append(@"\nestrow}{\nonesttables\par}").Append("\r\n");
            }
            else
            {
                rtf.Append(Invariant($@"\pard\plain\intbl\itap{depth}{{")).Append(definition).Append(@"\row}").Append("\r\n");
            }
        }
    }

    /// <summary>
    /// Las listas usadas, para que quien pega las reconozca como listas: cada una con sus nueve niveles (formato del
    /// número, su patrón y su sangría).
    /// </summary>
    private void WriteLists(StringBuilder rtf)
    {
        if (_lists.Count == 0)
        {
            return;
        }

        rtf.Append(@"{\*\listtable");
        foreach (var id in _lists)
        {
            var list = _styles.Lists.GetValueOrDefault(id);
            rtf.Append(Invariant($@"{{\list\listtemplateid{id}\listsimple0"));
            for (var level = 0; level < 9; level++)
            {
                var definition = list?.Level(level) ?? new ListLevel(NumberFormat.Bullet, "\u2022");
                var (text, numbers) = LevelText(definition);
                rtf.Append(Invariant($@"{{\listlevel\levelnfc{Nfc(definition.Format)}\levelnfcn{Nfc(definition.Format)}\leveljc0\leveljcn0\levelfollow0\levelstartat{definition.Start}"))
                    .Append(@"{\leveltext ").Append(text).Append(";}{\\levelnumbers ").Append(numbers).Append(";}")
                    .Append(Invariant($@"\fi{Twips(definition.FirstLineIndent ?? -18)}\li{Twips(definition.LeftIndent ?? (36 * (level + 1)))}}}"));
            }

            rtf.Append(Invariant($@"\listid{id}}}"));
        }

        rtf.Append(@"}{\*\listoverridetable");
        foreach (var id in _lists)
        {
            rtf.Append(Invariant($@"{{\listoverride\listid{id}\listoverridecount0\ls{id}}}"));
        }

        rtf.Append('}');
    }

    /// <summary>
    /// El patrón de un nivel como lo pide RTF: su longitud en el primer byte y cada contador como el byte de su nivel
    /// (<c>%1.</c> → <c>\'02\'00.</c>), y las posiciones de los contadores.
    /// </summary>
    private static (string Text, string Numbers) LevelText(ListLevel level)
    {
        if (level.Format is NumberFormat.Bullet or NumberFormat.None)
        {
            var bullet = level.Format == NumberFormat.None ? string.Empty : level.Text;
            return (Invariant($@"\'{bullet.Length:x2}") + Escape(bullet), string.Empty);
        }

        var text = new StringBuilder();
        var numbers = new StringBuilder();
        var length = 0;
        for (var i = 0; i < level.Text.Length; i++)
        {
            length++;
            if (level.Text[i] == '%' && i + 1 < level.Text.Length && char.IsAsciiDigit(level.Text[i + 1]))
            {
                text.Append(Invariant($@"\'{level.Text[i + 1] - '1':x2}"));
                numbers.Append(Invariant($@"\'{length:x2}"));
                i++;
            }
            else
            {
                text.Append(Escape(level.Text[i].ToString()));
            }
        }

        return (Invariant($@"\'{length:x2}") + text, numbers.ToString());
    }

    private static int Nfc(NumberFormat format) => format switch
    {
        NumberFormat.Arabic => 0,
        NumberFormat.UpperRoman => 1,
        NumberFormat.LowerRoman => 2,
        NumberFormat.UpperLetter => 3,
        NumberFormat.LowerLetter => 4,
        NumberFormat.DecimalZero => 22,
        NumberFormat.None => 255,
        _ => 23,
    };

    private int Font(string? name)
    {
        var index = _fonts.IndexOf(name ?? "Calibri");
        if (index < 0)
        {
            _fonts.Add(name!);
            index = _fonts.Count - 1;
        }

        return index;
    }

    /// <summary>Índice del color en la tabla de colores (el 0 es el automático).</summary>
    private int Color(string color)
    {
        var index = _colors.IndexOf(color.ToUpperInvariant());
        if (index < 0)
        {
            _colors.Add(color.ToUpperInvariant());
            index = _colors.Count - 1;
        }

        return index + 1;
    }

    /// <summary>Texto en RTF de 7 bits: las barras y llaves escapadas, saltos y tabuladores como palabras y el resto con <c>\u</c>.</summary>
    private static string Escape(string text)
    {
        var rtf = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\' or '{' or '}':
                    rtf.Append('\\').Append(c);
                    break;
                case '\n':
                    rtf.Append(@"\line ");
                    break;
                case '\t':
                    rtf.Append(@"\tab ");
                    break;
                case '\u00A0':
                    rtf.Append(@"\~");
                    break;
                case < ' ':
                    break;
                case > '~':
                    rtf.Append(Invariant($@"\u{(short)c}?"));
                    break;
                default:
                    rtf.Append(c);
                    break;
            }
        }

        return rtf.ToString();
    }

    private static long Twips(double points) => (long)Math.Round(points * 20);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
