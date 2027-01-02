using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using Border = Avalonia.Controls.Border;

namespace TeXSync.App;

/// <summary>Una miniatura dibujada en la app.</summary>
internal sealed class Sketch : Control
{
    private readonly Action<Sketch, DrawingContext> _draw;

    public Sketch(double width, double height, Action<Sketch, DrawingContext> draw)
    {
        (Width, Height, _draw) = (width, height, draw);
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        AppTheme.Follow(this, InvalidateVisual);
    }

    public override void Render(DrawingContext context) => _draw(this, context);

    /// <summary>Un color del tema.</summary>
    public IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var found) && found is IBrush brush ? brush : Brushes.Gray;
}

/// <summary>
/// Las miniaturas de los menús. Todas dicen lo mismo de la misma manera: la hoja es blanca, el texto son rayas grises y lo que
/// cambia va en el color del formato del documento.
/// </summary>
internal static class Sketches
{
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#B9C0CE")).ToImmutable();
    private static readonly IBrush Strong = new SolidColorBrush(Color.Parse("#5B6478")).ToImmutable();
    private static readonly IBrush Edge = new SolidColorBrush(Color.Parse("#C3C9D6")).ToImmutable();
    private static readonly IBrush Faint = new SolidColorBrush(Color.Parse("#E9ECF2")).ToImmutable();

    /// <summary>Lo que cambia, en el color del formato. Siempre va sobre blanco, así que es el de los temas claros.</summary>
    private static IBrush Accent { get; set; } = new SolidColorBrush(Color.Parse("#1E40AF")).ToImmutable();

    private static IBrush Wash { get; set; } = Brushes.LightBlue;

    /// <summary>Usa el color de este formato en las miniaturas que se hagan desde ahora.</summary>
    public static void Follow(string color)
    {
        var accent = Color.Parse(color);
        Accent = new SolidColorBrush(accent).ToImmutable();
        Wash = new SolidColorBrush(accent, 0.16).ToImmutable();
    }

    private static double Snap(double value) => Math.Round(value * 2) / 2;

    private static void Sheet(DrawingContext context, Rect box, double radius = 2)
    {
        context.DrawRectangle(new SolidColorBrush(Colors.Black, 0.07), null, box.Translate(new Vector(0, 1)).Inflate(0.5), radius, radius);
        context.DrawRectangle(Brushes.White, new Pen(Edge), box.Deflate(0.5), radius, radius);
    }

    private static void Bar(DrawingContext context, double x, double y, double width, IBrush? brush = null, double thick = 2) =>
        context.DrawRectangle(brush ?? Ink, null, new Rect(x, Snap(y), Math.Max(width, 0), thick), thick / 2, thick / 2);

    /// <summary>Rayas de texto que llenan <paramref name="box"/>; la última, más corta.</summary>
    private static void Text(DrawingContext context, Rect box, double step, IBrush? brush = null, bool ends = true)
    {
        var count = (int)((box.Height + step - 2) / step);
        for (var i = 0; i < count; i++)
        {
            Bar(context, box.X, box.Y + (i * step), box.Width * (ends && i == count - 1 ? 0.6 : 1), brush);
        }
    }

    private static void Write(DrawingContext context, string text, double size, IBrush brush, Point at, FontWeight weight = FontWeight.Normal, HorizontalAlignment align = HorizontalAlignment.Left, FontFamily? font = null)
    {
        var letters = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(font ?? FontFamily.Default, FontStyle.Normal, weight), size, brush);
        context.DrawText(letters, new Point(align switch { HorizontalAlignment.Center => at.X - (letters.Width / 2), HorizontalAlignment.Right => at.X - letters.Width, _ => at.X }, at.Y - (letters.Height / 2)));
    }

    private static Pen Dotted(IBrush brush) => new(brush, 1, new DashStyle([1, 2], 0));

    /// <summary>Una flecha de <paramref name="from"/> a <paramref name="to"/>, con punta en el final.</summary>
    private static void Arrow(DrawingContext context, Point from, Point to, bool both = false)
    {
        var pen = new Pen(Accent, 1.5, lineCap: PenLineCap.Round);
        context.DrawLine(pen, from, to);
        Head(to, from);
        if (both)
        {
            Head(from, to);
        }

        void Head(Point tip, Point tail)
        {
            var way = new Vector(tail.X - tip.X, tail.Y - tip.Y).Normalize();
            var side = new Vector(-way.Y, way.X);
            context.DrawLine(pen, tip, tip + (way * 3.5) + (side * 3));
            context.DrawLine(pen, tip, tip + (way * 3.5) - (side * 3));
        }
    }

    // ---- Fuente y párrafo ----

    /// <summary>Sin color: un cuadro blanco con la raya roja de siempre.</summary>
    public static Control NoColor() => new Sketch(20, 20, (_, c) =>
    {
        c.DrawRectangle(Brushes.White, new Pen(Edge), new Rect(0.5, 0.5, 19, 19), 4, 4);
        c.DrawLine(new Pen(Brushes.Firebrick, 1.5), new Point(3, 17), new Point(17, 3));
    });

    /// <summary>Unas letras con el color de fuente, de resaltado o de fondo elegido.</summary>
    public static Control ColoredText(string? ink, string? back) => new Sketch(92, 34, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 92, 33), 4);
        if (back is not null)
        {
            c.DrawRectangle(new SolidColorBrush(Color.Parse("#" + back)), null, new Rect(11, 6, 70, 21));
        }

        var dark = back is not null && Luminance(back) < 0.35;
        Write(c, "Muestra", 16, new SolidColorBrush(ink is not null ? Color.Parse("#" + ink) : dark ? Colors.White : Color.Parse("#20242F")), new Point(46, 16.5), FontWeight.SemiBold, HorizontalAlignment.Center);
    });

    private static double Luminance(string rgb)
    {
        var color = Color.Parse("#" + rgb);
        return ((0.299 * color.R) + (0.587 * color.G) + (0.114 * color.B)) / 255;
    }

    public static Control Underline(UnderlineKind kind) => new Sketch(120, 26, (s, c) =>
    {
        var ink = s.Brush("InkBrush");
        Write(c, "Texto subrayado", 14, ink, new Point(0, 10));
        var blue = s.Brush("BlueBrush");
        const double y = 20.5;
        void Line(double at, double thick, DashStyle? dash = null, double x = 0, double to = 106) => c.DrawLine(new Pen(blue, thick, dash), new Point(x, at), new Point(to, at));
        switch (kind)
        {
            case UnderlineKind.Words:
                Line(y, 1.3, null, 0, 35);
                Line(y, 1.3, null, 40);
                break;
            case UnderlineKind.DoubleLine:
                Line(y - 0.5, 1);
                Line(y + 2.5, 1);
                break;
            case UnderlineKind.Thick:
                Line(y + 0.5, 3);
                break;
            case UnderlineKind.Dotted:
                Line(y, 1.6, new DashStyle([1, 1.4], 0));
                break;
            case UnderlineKind.Dashed:
                Line(y, 1.4, new DashStyle([4, 2.4], 0));
                break;
            case UnderlineKind.Wave:
                var wave = new StreamGeometry();
                using (var g = wave.Open())
                {
                    g.BeginFigure(new Point(0, y), false);
                    for (var x = 0; x < 106; x += 6)
                    {
                        g.QuadraticBezierTo(new Point(x + 1.5, y - 3), new Point(x + 3, y));
                        g.QuadraticBezierTo(new Point(x + 4.5, y + 3), new Point(x + 6, y));
                    }

                    g.EndFigure(false);
                }

                c.DrawGeometry(null, new Pen(blue, 1.2), wave);
                break;
            default:
                Line(y, 1.3);
                break;
        }
    });

    /// <summary>Tres líneas de lista con su viñeta o su número.</summary>
    public static Control List(IReadOnlyList<string> marks) => new Sketch(76, 62, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 76, 61), 4);
        for (var i = 0; i < 3; i++)
        {
            var y = 13 + (i * 17.5);
            Write(c, marks[i % marks.Count], marks[i % marks.Count].Length > 1 ? 11 : 13, Accent, new Point(22, y), FontWeight.SemiBold, HorizontalAlignment.Right);
            Bar(c, 29, y - 1, i == 1 ? 26 : 36);
        }
    });

    /// <summary>Lo que hace un interlineado: las mismas líneas, más o menos juntas.</summary>
    public static Control LineSpacing(double spacing) => new Sketch(48, 38, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 48, 37));
        using (c.PushClip(new Rect(1, 1, 46, 35)))
        {
            var step = 5 * spacing;
            Arrow(c, new Point(8, 6), new Point(8, 31), both: true);
            for (var y = 6.0; y < 33; y += step)
            {
                Bar(c, 15, y, 27, Strong, 1.5);
            }
        }
    });

    /// <summary>El hueco antes o después de un párrafo.</summary>
    public static Control ParagraphSpace(bool before) => new Sketch(48, 38, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 48, 37));
        var gap = before ? 5 : 23;
        c.DrawRectangle(Wash, null, new Rect(6, gap, 36, 9), 1, 1);
        Text(c, new Rect(6, before ? 17 : 6, 36, 14), 5, Strong);
    });

    /// <summary>Sangría del primer renglón: 1 lo mete, -1 mete los demás y 0 los deja iguales.</summary>
    public static Control SpecialIndent(int sign) => new Sketch(48, 38, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 48, 37));
        for (var i = 0; i < 5; i++)
        {
            var moved = sign > 0 ? i == 0 : sign < 0 && i > 0;
            var x = moved ? 16.0 : 7;
            if (moved && (i == 0 || i == 2))
            {
                Arrow(c, new Point(6, 8 + (i * 5)), new Point(13, 8 + (i * 5)));
            }

            Bar(c, x, 7 + (i * 5), i == 4 ? 14 : 41 - x, moved ? Strong : Ink);
        }
    });

    /// <summary>Los bordes que pone una opción, sobre un párrafo o sobre cuatro celdas.</summary>
    public static Control Borders(BorderPreset preset, bool cells) => new Sketch(44, 38, (_, c) =>
    {
        var box = new Rect(4.5, 3.5, 35, 31);
        var (across, down) = (box.Center.X - 0.5, box.Center.Y);
        c.DrawRectangle(Brushes.White, null, box);
        if (cells)
        {
            foreach (var at in new[] { new Point(9, 10.5), new Point(26, 10.5), new Point(9, 26), new Point(26, 26) })
            {
                Bar(c, at.X, at.Y, 9);
            }
        }
        else
        {
            Text(c, new Rect(10, 9, 24, 8), 5);
            Text(c, new Rect(10, 24, 24, 8), 5);
        }

        void Side(bool on, double x1, double y1, double x2, double y2) => c.DrawLine(on ? new Pen(Accent, 2) : Dotted(Edge), new Point(x1, y1), new Point(x2, y2));
        var (all, outside, inside) = (preset == BorderPreset.All, preset is BorderPreset.Outside or BorderPreset.All, preset is BorderPreset.Inside or BorderPreset.All);
        var middle = inside || preset == BorderPreset.InsideHorizontal;
        if (cells || middle)
        {
            Side(middle && (cells || !all), box.X, down, box.Right, down);
        }

        if (cells)
        {
            Side(inside || preset == BorderPreset.InsideVertical, across, box.Y, across, box.Bottom);
        }

        Side(outside || preset == BorderPreset.Top, box.X, box.Y, box.Right, box.Y);
        Side(outside || preset == BorderPreset.Bottom, box.X, box.Bottom, box.Right, box.Bottom);
        Side(outside || preset == BorderPreset.Left, box.X, box.Y, box.X, box.Bottom);
        Side(outside || preset == BorderPreset.Right, box.Right, box.Y, box.Right, box.Bottom);
    });

    /// <summary>Qué queda al borrar el formato: a la izquierda como está, a la derecha como queda.</summary>
    /// <param name="paragraph">También se quitan la alineación, las sangrías y el estilo.</param>
    public static Control ClearFormat(bool paragraph) => new Sketch(104, 46, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 42, 45));
        Sheet(c, new Rect(62, 0, 42, 45));
        Arrow(c, new Point(47, 22.5), new Point(56, 22.5));
        c.DrawRectangle(new SolidColorBrush(Color.Parse("#FFE14D")), null, new Rect(15, 7, 21, 13));
        Write(c, "Aa", 13, Accent, new Point(17, 13), FontWeight.Bold);
        Write(c, "Aa", 13, Strong, new Point(paragraph ? 67 : 78, 13));
        for (var i = 0; i < 3; i++)
        {
            Bar(c, 15, 25 + (i * 5), 21, i == 0 ? Accent : Ink);
            Bar(c, paragraph ? 67 : 78, 25 + (i * 5), i == 2 ? 16 : paragraph ? 32 : 21);
        }
    });

    /// <summary>La letra capital, dentro del texto o en el margen.</summary>
    public static Control DropCap(DropCap? drop) => new Sketch(56, 58, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 56, 57));
        var text = drop is { InMargin: true } ? 22.0 : 9;
        if (drop is not null)
        {
            Write(c, "A", 24, Accent, new Point(drop.InMargin ? 4 : 8, 18), FontWeight.Bold);
        }

        for (var i = 0; i < 8; i++)
        {
            var x = drop is { InMargin: false } && i < 3 ? 27 : text;
            Bar(c, x, 9 + (i * 5.5), (i == 7 ? 30 : 48) - x);
        }
    });

    // ---- Página ----

    /// <summary>Una hoja con sus márgenes, a escala: el texto ocupa lo que ocuparía.</summary>
    public static Control Margins(double top, double bottom, double left, double right, bool mirrored) => new Sketch(mirrored ? 78 : 40, 50, (_, c) =>
    {
        const double scale = 38 / 8.5;
        void Page(double x, double l, double r)
        {
            Sheet(c, new Rect(x, 0, 38, 49));
            var inner = new Rect(x + (l * scale), top * scale, 38 - ((l + r) * scale), 49 - ((top + bottom) * scale));
            Text(c, inner.Deflate(new Thickness(1.5, 2)), 4);
            c.DrawRectangle(null, new Pen(Accent, 1, new DashStyle([2, 1.5], 0)), inner);
        }

        Page(0, mirrored ? right : left, mirrored ? left : right);
        if (mirrored)
        {
            Page(39, left, right);
        }
    });

    /// <summary>Una hoja de este tamaño; las de un mismo menú, a la misma escala.</summary>
    public static Control Paper(double width, double height, double scale) => new Sketch(46, 52, (_, c) =>
    {
        var (w, h) = (Math.Max(width * scale, 6), Math.Max(height * scale, 6));
        var fit = Math.Min(1, Math.Min(44 / w, 50 / h));
        (w, h) = (Math.Round(w * fit), Math.Round(h * fit));
        var box = new Rect(Math.Round((46 - w) / 2), Math.Round((51 - h) / 2), w, h);
        Sheet(c, box);
        Text(c, box.Deflate(new Thickness(Math.Min(6, w / 5), Math.Min(7, h / 5))), 4.5);
    });

    public static Control Orientation(bool portrait) => new Sketch(64, 64, (_, c) =>
    {
        var box = portrait ? new Rect(10, 3, 44, 57) : new Rect(3, 10, 57, 44);
        Sheet(c, box);
        Bar(c, box.X + 7, box.Y + 8, box.Width * 0.45, Accent, 3);
        Text(c, new Rect(box.X + 7, box.Y + 16, box.Width - 14, box.Height - 22), 5.5);
    });

    /// <param name="widths">Lo que ocupa cada columna, en partes.</param>
    public static Control Columns(double[] widths, bool separator = false) => new Sketch(48, 58, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 47, 57));
        var room = 35 - ((widths.Length - 1) * 5.0);
        var x = 6.0;
        for (var i = 0; i < widths.Length; i++)
        {
            var width = room * widths[i] / widths.Sum();
            Text(c, new Rect(x, 8, width, 42), 5, widths.Length == 1 ? Strong : Accent, ends: i == widths.Length - 1);
            x += width + 5;
            if (separator && i < widths.Length - 1)
            {
                c.DrawLine(new Pen(Strong), new Point(Snap(x - 2.5), 7), new Point(Snap(x - 2.5), 50));
            }
        }
    });

    /// <summary>Una tabla en la hoja: estrecha, del ancho de lo que lleva, o de lado a lado.</summary>
    public static Control TableWidth(bool toPage) => new Sketch(48, 40, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 47, 39));
        double[] widths = toPage ? [14, 9, 12] : [9, 5, 7];
        var pen = new Pen(Strong);
        var (x, whole) = (6.0, widths.Sum());
        for (var r = 0; r <= 3; r++)
        {
            c.DrawLine(pen, new Point(Snap(6), Snap(10 + (r * 6))), new Point(Snap(6 + whole), Snap(10 + (r * 6))));
        }

        foreach (var width in widths.Append(0))
        {
            c.DrawLine(pen, new Point(Snap(x), Snap(10)), new Point(Snap(x), Snap(28)));
            x += width;
        }
    });

    /// <summary>Cómo pasa el texto junto a una imagen; <c>null</c>, dentro de su línea.</summary>
    public static Control Wrap(TextWrap? wrap) => new Sketch(58, 46, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 57, 45));
        var hill = Geometry.Parse("M 17,33 L 25,14 L 29,20 L 33,14 L 41,33 Z");
        var over = wrap is TextWrap.InFrontOfText;
        void Picture()
        {
            using var _ = c.PushOpacity(wrap is TextWrap.BehindText ? 0.35 : 1);
            c.DrawGeometry(Accent, null, wrap is null ? Geometry.Parse("M 21,24 L 26,12 L 31,24 Z") : hill);
        }

        if (!over)
        {
            Picture();
        }

        for (var y = 7.0; y < 41; y += 5)
        {
            // Lo que ocupa la imagen a la altura de este renglón.
            var (from, to) = wrap switch
            {
                null when y is > 11 and < 21 => (0.0, 58.0),
                null when y is > 21 and < 26 => (19, 33),
                TextWrap.Square when y is > 11 and < 36 => (14, 44),
                TextWrap.TopAndBottom when y is > 11 and < 36 => (0, 58),
                TextWrap.Tight or TextWrap.Through when y is > 11 and < 36 => (25 - ((y - 12) * 0.42) - 4, 33 + ((y - 12) * 0.42) + 4),
                _ => (0, 0),
            };
            if (to <= from)
            {
                Bar(c, 5, y, 47, Strong);
                continue;
            }

            if (from > 5)
            {
                Bar(c, 5, y, from - 5, Strong);
                Bar(c, to, y, 52 - to, Strong);
            }

            if (wrap is TextWrap.Through && y < 15)
            {
                Bar(c, 28, y, 3, Strong);
            }
        }

        if (over)
        {
            Picture();
        }
    });

    /// <summary>Tres objetos apilados, con el elegido en este puesto: 0 al fondo, 2 delante de todos.</summary>
    public static Control Order(int place) => new Sketch(58, 46, (_, c) =>
    {
        for (var k = 0; k < 3; k++)
        {
            var box = new Rect(4 + (k * 13), 3 + (k * 9), 24, 20);
            c.DrawRectangle(k == place ? Accent : Brushes.White, new Pen(k == place ? Accent : Strong), box, 2, 2);
        }
    });

    /// <summary>Una página con su marco.</summary>
    public static Control Frame(PictureFrame frame) => new Sketch(58, 66, (_, c) =>
    {
        var box = new Rect(8.5, 5.5, 41, 53);
        if (frame.HasShadow)
        {
            c.DrawRectangle(Brushes.White, null, box, 0, 0, new BoxShadows(new BoxShadow { OffsetX = 2, OffsetY = 2, Blur = 6, Color = Color.FromArgb(0x80, 0, 0, 0) }));
        }

        c.DrawRectangle(Brushes.White, frame.Line is { } line ? new Pen(new SolidColorBrush(Color.Parse("#" + line)), Math.Max(frame.Width, 1)) : null, box);
        Bar(c, box.X + 6, box.Y + 8, 18, Strong);
        Text(c, new Rect(box.X + 6, box.Y + 15, 29, 32), 5);
    });

    /// <summary>Dos formas dentro de un mismo marco, o cada una con el suyo.</summary>
    public static Control Group(bool joined) => new Sketch(58, 46, (_, c) =>
    {
        Rect[] shapes = [new(7, 7, 22, 16), new(30, 22, 20, 16)];
        c.DrawRectangle(Accent, null, shapes[0], 2, 2);
        c.DrawEllipse(Accent, null, shapes[1]);
        foreach (var frame in joined ? [shapes[0].Union(shapes[1])] : shapes)
        {
            c.DrawRectangle(null, new Pen(Strong, 1, new DashStyle([2, 2], 0)), frame.Inflate(3.5));
        }
    });

    /// <summary>Un trazo a mano, con este color y este grosor.</summary>
    public static Control Stroke(string color, double width) => new Sketch(76, 38, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 76, 37), 4);
        c.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#" + color)), width * 1.3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Geometry.Parse("M 10,25 C 18,6 27,6 26,18 C 25,29 34,29 39,18 C 43,9 50,11 48,20 C 47,27 57,26 66,14"));
    });

    /// <summary>Una hoja girada estos grados, y la flecha de hacia dónde.</summary>
    public static Control Turned(double degrees) => new Sketch(72, 62, (_, c) =>
    {
        using (c.PushTransform(Matrix.CreateTranslation(-36, -34) * Matrix.CreateRotation(degrees * Math.PI / 180) * Matrix.CreateTranslation(36, 34)))
        {
            var sheet = new Rect(20, 14, 32, 40);
            Sheet(c, sheet);
            Bar(c, 25, 20, 14, Accent, 3);
            Text(c, new Rect(25, 27, 22, 22), 5);
        }

        if (Math.Abs(degrees) > 90)
        {
            c.DrawGeometry(null, new Pen(Accent, 1.5, lineCap: PenLineCap.Round), Geometry.Parse("M 62,16 A 32,32 0 0 1 62,52"));
            Arrow(c, new Point(63.5, 50), new Point(61, 53));
        }
        else
        {
            var right = degrees > 0;
            c.DrawGeometry(null, new Pen(Accent, 1.5, lineCap: PenLineCap.Round), Geometry.Parse("M 22,9 A 26,20 0 0 1 50,9"));
            Arrow(c, new Point(right ? 48 : 24, 7.5), new Point(right ? 51.5 : 20.5, 10));
        }
    });

    /// <summary>Una hoja en blanco nueva, antes o después de la que hay.</summary>
    public static Control BlankPage(bool before) => new Sketch(76, 46, (_, c) =>
    {
        var (page, added) = before ? (43, 0) : (0, 43);
        Sheet(c, new Rect(page, 0, 32, 45));
        Text(c, new Rect(page + 5, 6, 22, 34), 5);
        c.DrawRectangle(Wash, new Pen(Accent, 1.2, new DashStyle([2.5, 2], 0)), new Rect(added + 0.5, 0.5, 31, 44), 2, 2);
        var middle = new Point(added + 16, 22.5);
        c.DrawLine(new Pen(Accent, 1.8), middle - new Vector(5, 0), middle + new Vector(5, 0));
        c.DrawLine(new Pen(Accent, 1.8), middle - new Vector(0, 5), middle + new Vector(0, 5));
    });

    /// <summary>Cómo se reparten los renglones a lo ancho.</summary>
    public static Control Align(ParagraphAlignment alignment) => new Sketch(26, 18, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 26, 17));
        double[] widths = alignment == ParagraphAlignment.Justify ? [18, 18, 18] : [18, 11, 15];
        for (var i = 0; i < 3; i++)
        {
            Bar(c, 4 + (alignment switch { ParagraphAlignment.Center => (18 - widths[i]) / 2, ParagraphAlignment.Right => 18 - widths[i], _ => 0 }), 3.5 + (i * 4), widths[i], Accent);
        }
    });

    /// <summary>Un color en una lista.</summary>
    public static Control Swatch(string? rgb) => rgb is null ? NoColor() : new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), BorderBrush = Edge, Background = new SolidColorBrush(Color.Parse("#" + rgb)) };

    /// <summary>Dónde sigue el texto después de un salto.</summary>
    /// <param name="number">El número de la página donde sigue, si es lo que importa.</param>
    public static Control Break(bool column = false, bool samePage = false, string? number = null) => new Sketch(76, 46, (_, c) =>
    {
        if (samePage || column)
        {
            Sheet(c, new Rect(20, 0, 36, 45));
            if (column)
            {
                Text(c, new Rect(25, 6, 11, 16), 5);
                Text(c, new Rect(40, 6, 11, 34), 5, Accent);
                return;
            }

            Text(c, new Rect(25, 6, 26, 14), 5);
            c.DrawLine(new Pen(Accent, 1.5, new DashStyle([2, 1.5], 0)), new Point(22, 23), new Point(54, 23));
            Text(c, new Rect(25, 28, 11, 12), 5, Accent);
            Text(c, new Rect(40, 28, 11, 12), 5, Accent);
            return;
        }

        Sheet(c, new Rect(0, 0, 31, 45));
        Sheet(c, new Rect(45, 0, 31, 45));
        Text(c, new Rect(5, 6, 21, 14), 5);
        Text(c, new Rect(50, 6, 21, number is null ? 34 : 14), 5, Accent);
        Arrow(c, new Point(34, 22.5), new Point(41.5, 22.5));
        if (number is not null)
        {
            Write(c, number, 13, Accent, new Point(60.5, 32), FontWeight.Bold, HorizontalAlignment.Center);
        }
    });

    /// <param name="numbers">Los números de cada raya; vacío si no lleva.</param>
    public static Control LineNumbers(params string[] numbers) => new Sketch(48, 42, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 47, 41));
        for (var i = 0; i < 4; i++)
        {
            var y = 7.5 + (i * 8.5);
            if (i < numbers.Length)
            {
                Write(c, numbers[i], 7.5, Accent, new Point(11, y), FontWeight.SemiBold, HorizontalAlignment.Right);
            }

            Bar(c, 15, y - 1, i == 3 ? 16 : 26);
        }
    });

    public static Control Hyphenation(bool on) => new Sketch(60, 38, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 60, 37));
        Text(c, new Rect(7, 7, on ? 36 : 28, 3), 5);
        if (on)
        {
            Write(c, "-", 14, Accent, new Point(46, 7.5), FontWeight.Bold);
        }

        Text(c, new Rect(7, 14, 45, 20), 6.5);
    });

    /// <summary>Un encabezado o un pie, y en él su número si es lo que se pone.</summary>
    public static Control Story(bool footer, ParagraphAlignment? number = null, bool removed = false) => new Sketch(44, 54, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 42, 53));
        Text(c, new Rect(6, 14, 30, 27), 5);
        var y = footer ? 44.0 : 4;
        if (number is { } place)
        {
            var (x, align) = place switch { ParagraphAlignment.Left => (6.0, HorizontalAlignment.Left), ParagraphAlignment.Right => (36.0, HorizontalAlignment.Right), _ => (21.0, HorizontalAlignment.Center) };
            Write(c, "1", 10, Accent, new Point(x, y + 3), FontWeight.Bold, align);
            return;
        }

        c.DrawRectangle(removed ? null : Wash, removed ? Dotted(Strong) : null, new Rect(3.5, y - 0.5, 35, 7), 1, 1);
        if (!removed)
        {
            Bar(c, 6, y + 2, 20, Accent);
        }
    });

    /// <summary>Una tabla de contenido con estos niveles.</summary>
    public static Control Contents(int levels) => new Sketch(60, 60, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 59, 59));
        Bar(c, 7, 7, 22, Strong, 3);
        int[] order = [1, 2, 3, 4, 5, 6, 1, 2];
        var y = 15.0;
        foreach (var level in order.Where(l => l <= levels).Concat(Enumerable.Repeat(1, 6)).Take(6))
        {
            var x = 7 + ((level - 1) * 4.5);
            Bar(c, x, y, 38 - x, level == 1 ? Accent : Ink);
            c.DrawLine(Dotted(Edge), new Point(41, y + 1.5), new Point(47, y + 1.5));
            Bar(c, 49, y, 4, level == 1 ? Accent : Ink);
            y += 6.8;
        }
    });

    // ---- Tablas ----

    /// <summary>Lo que se quita de una tabla: una fila, una columna o toda.</summary>
    public static Control DeleteFromTable(bool rows, bool columns) => new Sketch(54, 40, (_, c) =>
    {
        var box = new Rect(2.5, 2.5, 48, 34);
        c.DrawRectangle(Brushes.White, null, box);
        var red = new SolidColorBrush(Color.Parse("#C2261B"));
        var gone = rows && columns ? box : rows ? new Rect(2.5, 13.8, 48, 11.4) : new Rect(18.5, 2.5, 16, 34);
        for (var i = 0; i <= 3; i++)
        {
            c.DrawLine(new Pen(Edge), new Point(2.5 + (16 * i), 2.5), new Point(2.5 + (16 * i), 36.5));
            c.DrawLine(new Pen(Edge), new Point(2.5, 2.5 + (34 * i / 3.0)), new Point(50.5, 2.5 + (34 * i / 3.0)));
        }

        c.DrawRectangle(new SolidColorBrush(Color.Parse("#C2261B"), 0.16), new Pen(red, 1.5), gone);
        var pen = new Pen(red, 2, lineCap: PenLineCap.Round);
        var at = gone.Center;
        c.DrawLine(pen, at + new Vector(-3.5, -3.5), at + new Vector(3.5, 3.5));
        c.DrawLine(pen, at + new Vector(-3.5, 3.5), at + new Vector(3.5, -3.5));
    });

    /// <summary>Una tabla con una fila o una columna nueva, en color, a un lado de la del cursor.</summary>
    public static Control InsertIntoTable(bool rows, bool after) => new Sketch(54, 40, (_, c) =>
    {
        // La nueva va en el centro de un lado; donde está el cursor, en gris.
        c.DrawRectangle(Brushes.White, null, new Rect(2.5, 2.5, 48, 34));
        Rect Part(int i) => rows ? new Rect(2.5, 2.5 + (34 * i / 3.0), 48, 34 / 3.0) : new Rect(2.5 + (16 * i), 2.5, 16, 34);
        var fresh = after ? 2 : 0;
        c.DrawRectangle(Faint, null, Part(1));
        c.DrawRectangle(Accent, null, Part(fresh));
        for (var i = 0; i <= 3; i++)
        {
            c.DrawLine(new Pen(Edge), new Point(2.5 + (16 * i), 2.5), new Point(2.5 + (16 * i), 36.5));
            c.DrawLine(new Pen(Edge), new Point(2.5, 2.5 + (34 * i / 3.0)), new Point(50.5, 2.5 + (34 * i / 3.0)));
        }

        var at = Part(fresh).Center;
        var pen = new Pen(Brushes.White, 2, lineCap: PenLineCap.Round);
        c.DrawLine(pen, at - new Vector(3.5, 0), at + new Vector(3.5, 0));
        c.DrawLine(pen, at - new Vector(0, 3.5), at + new Vector(0, 3.5));
    });

    // ---- Cinta y cambios ----

    /// <summary>Cuánto ocupa la cinta sobre la hoja en cada modo.</summary>
    public static Control RibbonLook(RibbonMode mode) => new Sketch(64, 44, (_, c) =>
    {
        c.DrawRectangle(Faint, new Pen(Edge), new Rect(0.5, 0.5, 63, 43), 3, 3);
        var top = mode switch { RibbonMode.Full => 21.0, RibbonMode.Line => 16, RibbonMode.Tabs => 11, _ => 5 };
        c.DrawRectangle(Brushes.White, new Pen(Edge), new Rect(15.5, top + 0.5, 33, 43 - top));
        if (mode == RibbonMode.Hidden)
        {
            return;
        }

        for (var i = 0; i < 4; i++)
        {
            Bar(c, 5 + (i * 11), 5, 8, i == 0 ? Accent : Strong);
        }

        var tall = mode switch { RibbonMode.Full => 9, RibbonMode.Line => 5, _ => 0 };
        for (var i = 0; i < 6 && tall > 0; i++)
        {
            c.DrawRectangle(Accent, null, new Rect(5 + (i * 9.4), 10, 6.5, tall - 1), 1, 1);
        }
    });

    /// <summary>Un cambio registrado que se acepta o se rechaza, o todos.</summary>
    public static Control Revision(bool accept, bool all) => new Sketch(86, 58, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 85, 57));
        var red = new SolidColorBrush(Color.Parse("#C2261B"));
        for (var i = 0; i < 5; i++)
        {
            var y = 9 + (i * 9.5);
            var changed = i is 1 or 3;
            Bar(c, 7, y, changed ? 16 : i == 4 ? 34 : 54, Ink);
            if (!changed)
            {
                continue;
            }

            Bar(c, 26, y, 24, red);
            c.DrawLine(new Pen(red), new Point(26, y + 5), new Point(50, y + 5));
            if (i == 1 || all)
            {
                var at = new Point(72, y + 1);
                c.DrawEllipse(accept ? Accent : red, null, at, 7, 7);
                var pen = new Pen(Brushes.White, 1.6, lineCap: PenLineCap.Round);
                if (accept)
                {
                    c.DrawLine(pen, at + new Vector(-3, 0), at + new Vector(-0.8, 2.6));
                    c.DrawLine(pen, at + new Vector(-0.8, 2.6), at + new Vector(3.2, -2.4));
                }
                else
                {
                    c.DrawLine(pen, at + new Vector(-2.5, -2.5), at + new Vector(2.5, 2.5));
                    c.DrawLine(pen, at + new Vector(-2.5, 2.5), at + new Vector(2.5, -2.5));
                }
            }
        }
    });

    // ---- Cuadros ----

    /// <summary>Una hoja con este número al pie.</summary>
    public static Control PageNumber(string number) => new Sketch(58, 60, (_, c) =>
    {
        Sheet(c, new Rect(6, 0, 45, 59));
        Text(c, new Rect(12, 7, 33, 28), 5);
        Write(c, number, 13, Accent, new Point(28.5, 47), FontWeight.SemiBold, HorizontalAlignment.Center);
    });

    /// <summary>Las notas al pie de cada página, o todas juntas al final.</summary>
    public static Control Notes(bool atEnd) => new Sketch(78, 54, (_, c) =>
    {
        for (var i = 0; i < 2; i++)
        {
            var x = i * 40;
            Sheet(c, new Rect(x, 0, 37, 53));
            var notes = !atEnd || i == 1;
            Text(c, new Rect(x + 5, 6, 27, atEnd ? i == 0 ? 42 : 12 : 24), 5);
            if (notes)
            {
                var y = atEnd ? 23 : 35;
                c.DrawLine(new Pen(Strong), new Point(x + 5, y), new Point(x + 17, y));
                Text(c, new Rect(x + 5, y + 4, 27, atEnd ? 24 : 12), 5, Accent);
            }
        }
    });

    /// <summary>Dónde queda el texto de una página que no se llena.</summary>
    public static Control VerticalPlace(PageAlignment alignment) => new Sketch(46, 58, (_, c) =>
    {
        Sheet(c, new Rect(1, 0, 44, 57));
        double[] rows = alignment switch
        {
            PageAlignment.Center => [21, 26, 31, 36],
            PageAlignment.Bottom => [34, 39, 44, 49],
            PageAlignment.Top => [7, 12, 17, 22],
            _ => [7, 21, 35, 49],
        };
        foreach (var y in rows)
        {
            Bar(c, 7, y, 32, Accent);
        }
    });

    /// <summary>De menor a mayor, o al revés.</summary>
    public static Control Sorted(bool descending) => new Sketch(86, 50, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 85, 49));
        for (var i = 0; i < 4; i++)
        {
            Bar(c, 40, 9 + (i * 9), 10 + (9 * (descending ? 3 - i : i)), Accent, 4);
        }

        Write(c, descending ? "Z" : "A", 14, Strong, new Point(14, 14), FontWeight.SemiBold, HorizontalAlignment.Center);
        Write(c, descending ? "A" : "Z", 14, Strong, new Point(14, 36), FontWeight.SemiBold, HorizontalAlignment.Center);
        var pen = new Pen(Strong, 1.5, lineCap: PenLineCap.Round);
        c.DrawLine(pen, new Point(28, 11), new Point(28, 38));
        c.DrawLine(pen, new Point(28, 38), new Point(24.5, 34));
        c.DrawLine(pen, new Point(28, 38), new Point(31.5, 34));
    });

    /// <summary>Las celdas con las que cuenta una fórmula, y la celda donde sale el resultado.</summary>
    public static Control Counted(TableDirection direction) => new Sketch(66, 50, (_, c) =>
    {
        var (row, column) = direction switch { TableDirection.Above => (2, 1), TableDirection.Below => (0, 1), TableDirection.Left => (1, 2), _ => (1, 0) };
        c.DrawRectangle(Brushes.White, new Pen(Edge), new Rect(0.5, 0.5, 64, 48));
        for (var r = 0; r < 3; r++)
        {
            for (var k = 0; k < 3; k++)
            {
                var cell = new Rect(0.5 + (k * 64 / 3.0), 0.5 + (r * 16), 64 / 3.0, 16);
                var result = (r, k) == (row, column);
                var counted = !result && (direction is TableDirection.Above or TableDirection.Below ? k == column : r == row);
                c.DrawRectangle(result ? Accent : counted ? Faint : null, new Pen(Edge), cell);
                if (counted)
                {
                    Bar(c, cell.X + 5, cell.Y + 7, 11, Accent, 3);
                }
                else if (result)
                {
                    Write(c, "=", 13, Brushes.White, cell.Center, FontWeight.SemiBold, HorizontalAlignment.Center);
                }
            }
        }
    });

    /// <summary>Varias páginas en una hoja.</summary>
    public static Control PerSheet(int pages) => new Sketch(46, 58, (_, c) =>
    {
        // Con dos o seis, la hoja se tumba.
        var wide = pages is 2 or 6;
        var box = wide ? new Rect(0, 8, 45, 36) : new Rect(4, 0, 38, 50);
        Sheet(c, box);
        var columns = pages switch { 1 => 1, 2 => 2, 4 => 2, 6 => 3, 8 => 2, 9 => 3, _ => 4 };
        var rows = (pages + columns - 1) / columns;
        var (w, h) = ((box.Width - 5) / columns, (box.Height - 5) / rows);
        for (var i = 0; i < pages; i++)
        {
            var page = new Rect(box.X + 2.5 + (i % columns * w), box.Y + 2.5 + (i / columns * h), w, h).Deflate(1.5);
            c.DrawRectangle(new SolidColorBrush(((ISolidColorBrush)Accent).Color, 0.18), new Pen(Accent, 0.8), page);
        }
    });

    /// <summary>Un símbolo grande sobre blanco: el de una función, por ejemplo.</summary>
    public static Control Sign(string text) => new Sketch(52, 40, (_, c) =>
    {
        Sheet(c, new Rect(0, 0, 51, 39));
        Write(c, text, text.Length > 2 ? 14 : 20, Accent, new Point(25.5, 19.5), FontWeight.SemiBold, HorizontalAlignment.Center);
    });

    // ---- Ilustraciones ----

    /// <summary>El contorno de una forma, con las proporciones con que se dibuja.</summary>
    public static Control Shape(ShapeGeometry geometry) => new Sketch(30, 26, (s, c) =>
    {
        var ink = s.Brush("InkBrush");
        var pen = new Pen(ink, 1.4, lineJoin: PenLineJoin.Round, lineCap: PenLineCap.Round);
        var fill = new SolidColorBrush(((ISolidColorBrush)s.Brush("BlueBrush")).Color, 0.14);
        var square = geometry is ShapeGeometry.Star4 or ShapeGeometry.Star5 or ShapeGeometry.Star6 or ShapeGeometry.Heart or ShapeGeometry.Plus or ShapeGeometry.Octagon or ShapeGeometry.Pentagon or ShapeGeometry.UpArrow or ShapeGeometry.DownArrow;
        var box = square ? new Rect(5, 3, 20, 20) : new Rect(3, 5, 24, 16);
        switch (geometry)
        {
            case ShapeGeometry.Line:
                c.DrawLine(pen, new Point(4, 21), new Point(26, 5));
                return;
            case ShapeGeometry.Ellipse:
                c.DrawEllipse(fill, pen, box);
                return;
            case ShapeGeometry.Rectangle or ShapeGeometry.RoundedRectangle:
                var radius = geometry == ShapeGeometry.RoundedRectangle ? 4 : 0;
                c.DrawRectangle(fill, pen, box, radius, radius);
                return;
        }

        var corners = ShapeOutlines.Corners(geometry, box.Width, box.Height);
        foreach (var path in corners.IsEmpty ? ShapeOutlines.Preset(geometry, box.Width, box.Height) : [new ShapePath([.. corners.Select((p, i) => new PathStep(i == 0 ? PathCommand.Move : PathCommand.Line, p.X, p.Y)), new PathStep(PathCommand.Close)])])
        {
            c.DrawGeometry(path.Filled ? fill : null, pen, Outline(path, box));
        }
    });

    /// <summary>Una forma con su relleno, su contorno y sus rayas, en pequeño sobre un trozo de hoja.</summary>
    public static Control Painted(Shape shape, double width = 50, double height = 38) => new Sketch(width, height, (_, c) =>
    {
        c.DrawRectangle(Brushes.White, new Pen(Edge), new Rect(0.5, 0.5, width - 1, height - 1), 3, 3);
        IBrush? fill = shape.Fill is not { } color ? null
            : shape.Gradient is not { } gradient ? new SolidColorBrush(Color.Parse("#" + color), shape.FillOpacity)
            : new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = [.. gradient.Stops.Select(s => new Avalonia.Media.GradientStop(Color.Parse("#" + s.Color), s.Offset))] };
        var pen = shape.Line is { } line ? new Pen(new SolidColorBrush(Color.Parse("#" + line)), Math.Clamp(shape.LineWidth, 0.75, 6), shape.Dash switch
        {
            LineDash.Solid => null,
            LineDash.Dot or LineDash.ShortDot => new DashStyle([1, 1.6], 0),
            LineDash.DashDot or LineDash.LongDashDot or LineDash.ShortDashDot => new DashStyle([4, 2, 1, 2], 0),
            _ => new DashStyle([4, 2], 0),
        }, lineJoin: PenLineJoin.Round) : null;
        var box = new Rect(9, 8, width - 18, height - 16);
        if (shape.Geometry == ShapeGeometry.Line && shape.Paths.IsEmpty)
        {
            c.DrawLine(pen ?? new Pen(Edge), box.BottomLeft, box.TopRight);
            return;
        }

        if (shape.Paths.IsEmpty && shape.Geometry is ShapeGeometry.Rectangle or ShapeGeometry.RoundedRectangle)
        {
            var radius = shape.Geometry == ShapeGeometry.Rectangle ? 0 : 5;
            c.DrawRectangle(fill, pen, box, radius, radius);
            return;
        }

        if (shape.Paths.IsEmpty && shape.Geometry == ShapeGeometry.Ellipse)
        {
            c.DrawEllipse(fill, pen, box);
            return;
        }

        var corners = shape.Paths.IsEmpty ? ShapeOutlines.Corners(shape.Geometry, box.Width, box.Height) : [];
        foreach (var path in !shape.Paths.IsEmpty ? shape.Paths : corners.IsEmpty ? ShapeOutlines.Preset(shape.Geometry, box.Width, box.Height)
            : [new ShapePath([.. corners.Select((p, i) => new PathStep(i == 0 ? PathCommand.Move : PathCommand.Line, p.X, p.Y)), new PathStep(PathCommand.Close)])])
        {
            c.DrawGeometry(path.Filled ? fill : null, path.Stroked ? pen : null, Outline(path, box));
        }
    });

    private static StreamGeometry Outline(ShapePath path, Rect box)
    {
        var geometry = new StreamGeometry();
        using var g = geometry.Open();
        var open = false;
        Point At(double x, double y) => new(box.X + (x * box.Width), box.Y + (y * box.Height));
        foreach (var step in path.Steps)
        {
            switch (step.Command)
            {
                case PathCommand.Move:
                    if (open)
                    {
                        g.EndFigure(false);
                    }

                    g.BeginFigure(At(step.X, step.Y), path.Filled);
                    open = true;
                    break;
                case PathCommand.Line:
                    g.LineTo(At(step.X, step.Y));
                    break;
                case PathCommand.Curve:
                    g.CubicBezierTo(At(step.X1, step.Y1), At(step.X2, step.Y2), At(step.X, step.Y));
                    break;
                case PathCommand.Close:
                    g.EndFigure(true);
                    open = false;
                    break;
            }
        }

        if (open)
        {
            g.EndFigure(false);
        }

        return geometry;
    }

    private static readonly IBrush[] Series = [.. new[] { "#3E7CB1", "#E07A3F", "#7A9E4B", "#C9A227" }.Select(c => new SolidColorBrush(Color.Parse(c)).ToImmutable())];

    /// <summary>Un gráfico de esta clase, con los colores con que se inserta.</summary>
    public static Control Chart(ChartKind kind, bool stacked, bool percent, double scale = 1) => new Sketch(76 * scale, 54 * scale, (_, context) =>
    {
        using var scaled = context.PushTransform(Matrix.CreateScale(scale, scale));
        var c = context;
        Sheet(c, new Rect(0, 0, 76, 53), 4);
        double[][] values = [[0.55, 0.35, 0.75, 0.6], [0.3, 0.6, 0.45, 0.85], [0.4, 0.25, 0.5, 0.65]];
        var plot = new Rect(9, 7, 60, 38);
        if (kind is ChartKind.Pie or ChartKind.Doughnut)
        {
            var center = new Point(38, 26.5);
            var from = 0.0;
            double[] parts = [0.5, 0.25, 0.15, 0.1];
            for (var i = 0; i < parts.Length; i++)
            {
                var to = from + parts[i];
                Point On(double part) => center + new Vector(20 * Math.Sin(part * 2 * Math.PI), -20 * Math.Cos(part * 2 * Math.PI));
                var slice = new StreamGeometry();
                using (var g = slice.Open())
                {
                    g.BeginFigure(center, true);
                    g.LineTo(On(from));
                    g.ArcTo(On(to), new Size(20, 20), 0, parts[i] > 0.5, SweepDirection.Clockwise);
                    g.EndFigure(true);
                }

                c.DrawGeometry(Series[i], new Pen(Brushes.White), slice);
                from = to;
            }

            if (kind == ChartKind.Doughnut)
            {
                c.DrawEllipse(Brushes.White, null, center, 10, 10);
            }

            return;
        }

        var across = kind == ChartKind.Bar;
        for (var i = 1; i <= 3; i++)
        {
            var (x, y) = (Snap(plot.X + (plot.Width * i / 3)), Snap(plot.Bottom - (plot.Height * i / 3)));
            c.DrawLine(new Pen(Faint), across ? new Point(x, plot.Y) : new Point(plot.X, y), across ? new Point(x, plot.Bottom) : new Point(plot.Right, y));
        }

        if (kind is ChartKind.Column or ChartKind.Bar)
        {
            var (length, slot) = across ? (plot.Width, plot.Height / 3) : (plot.Height, plot.Width / 4);
            for (var k = 0; k < (across ? 3 : 4); k++)
            {
                var total = percent ? values.Sum(v => v[k]) : 2.3;
                var sum = 0.0;
                for (var s = 0; s < 3; s++)
                {
                    var size = stacked ? values[s][k] / total * length : values[s][k] * length;
                    var thick = stacked ? slot * 0.62 : slot * 0.26;
                    var place = (k * slot) + (slot * 0.12) + (stacked ? slot * 0.07 : s * thick);
                    c.FillRectangle(Series[s], across
                        ? new Rect(plot.X + sum, plot.Bottom - place - thick, size, thick)
                        : new Rect(plot.X + place, plot.Bottom - sum - size, thick, size));
                    sum += stacked ? size : 0;
                }
            }
        }
        else if (kind == ChartKind.Scatter)
        {
            (double X, double Y)[] points = [(0.1, 0.2), (0.2, 0.42), (0.34, 0.3), (0.45, 0.58), (0.6, 0.5), (0.72, 0.8), (0.88, 0.7)];
            foreach (var (i, p) in points.Index())
            {
                c.DrawEllipse(Series[i % 2], null, new Point(plot.X + (p.X * plot.Width), plot.Bottom - (p.Y * plot.Height)), 2.6, 2.6);
            }
        }
        else
        {
            for (var s = 2; s >= 0; s--)
            {
                Point On(int k, int upTo)
                {
                    var total = percent ? values.Sum(v => v[k]) : 2.3;
                    var height = stacked ? values.Take(upTo + 1).Sum(v => v[k]) / total : kind == ChartKind.Area ? values[upTo][k] * (0.45 + (0.25 * upTo)) + (upTo * 0.12) : values[upTo][k];
                    return new Point(plot.X + (plot.Width * k / 3), plot.Bottom - (height * plot.Height));
                }

                var line = new StreamGeometry();
                using (var g = line.Open())
                {
                    g.BeginFigure(kind == ChartKind.Area ? new Point(plot.X, plot.Bottom) : On(0, s), kind == ChartKind.Area);
                    for (var k = 0; k < 4; k++)
                    {
                        g.LineTo(On(k, s));
                    }

                    if (kind == ChartKind.Area)
                    {
                        g.LineTo(plot.BottomRight);
                    }

                    g.EndFigure(kind == ChartKind.Area);
                }

                c.DrawGeometry(kind == ChartKind.Area ? Series[s] : null, kind == ChartKind.Area ? null : new Pen(Series[s], 2, lineJoin: PenLineJoin.Round, lineCap: PenLineCap.Round), line);
            }
        }

        c.DrawLine(new Pen(Strong), across ? new Point(plot.X, plot.Y - 1) : new Point(plot.X, plot.Bottom + 0.5), across ? new Point(plot.X, plot.Bottom) : new Point(plot.Right, plot.Bottom + 0.5));
    });

    /// <summary>La forma de verdad, dibujada como quedaría en la página y reducida a este ancho.</summary>
    public static Control Real(Shape shape, double width, double margin = 0.12)
    {
        var (edge, sheet) = (Length.FromInches(margin), Length.Zero);
        var page = new PageSetup(shape.Width + edge + edge, shape.Height + edge + edge, PageOrientation.Portrait, new PageMargins(sheet, sheet, sheet, sheet, sheet, sheet, sheet));
        var placed = shape with { Floating = new FloatingPlacement(AnchorFrame.Page, edge, PositionAlignment.None, AnchorFrame.Page, edge, PositionAlignment.None, TextWrap.InFrontOfText) };
        var document = new Document([new Paragraph(null, [new PreservedInline("r:drawing", string.Empty) { Shape = placed }])]) { Page = page };
        return new Border
        {
            Classes = { "real" },
            Width = width,
            Height = Math.Round(width * page.Height.Inches / page.Width.Inches),
            Child = new SheetPreview { FillsWidth = true, Sheet = PrintPages.Of(document).Arrange([0], 1)[0] },
        };
    }

    /// <summary>Unas letras centradas en una hoja, dibujadas como en la página.</summary>
    /// <param name="size">El tamaño de las que no dicen el suyo, en puntos.</param>
    public static Control Letters(IReadOnlyList<TextRun> runs, double width, double height, double? size)
    {
        var box = Editing.NewTextBox() with
        {
            Fill = null,
            Line = null,
            Width = Length.FromInches(width / 96),
            Height = Length.FromInches(height / 96),
            TextAnchor = ShapeTextAnchor.Center,
            PaddingTop = Length.Zero,
            PaddingBottom = Length.Zero,
            Blocks = [new Paragraph(null, [.. runs.Select(r => size is null ? r : r with { Format = r.Format with { Size = size } })]) { Alignment = ParagraphAlignment.Center, Format = new ParagraphFormat { SpaceBefore = 0, SpaceAfter = 0, LineSpacing = 1 } }],
        };
        return Real(box, width, 0);
    }

    /// <summary>Un SmartArt de esta clase, sin texto para que se vea cómo ordena sus elementos.</summary>
    public static Control SmartArt(SmartArtKind kind)
    {
        var shape = DocxFile.NewSmartArt(kind);
        return Real(shape.WithDiagramLines([.. shape.DiagramLines.Select(l => l with { Text = string.Empty })]), 132);
    }

    /// <summary>Dónde pone una maqueta de diapositiva el título, el texto y lo demás.</summary>
    public static Control Slide(SlideLayout layout, Length width, Length height) => new Sketch(112, Math.Round(112 * height.Inches / width.Inches), (s, c) =>
    {
        var all = new Rect(0, 0, s.Width, s.Height - 1);
        Sheet(c, all, 4);
        foreach (var holder in layout.Placeholders.Where(p => p.Role != SlideRole.Footer))
        {
            var box = new Rect(holder.X.Inches / width.Inches * all.Width, holder.Y.Inches / height.Inches * all.Height, holder.Width.Inches / width.Inches * all.Width, holder.Height.Inches / height.Inches * all.Height);
            box = new Rect(Snap(box.X), Snap(box.Y), Snap(box.Width), Snap(box.Height));
            c.DrawRectangle(null, Dotted(Strong), box.Inflate(-0.5));
            if (holder.Role == SlideRole.Title)
            {
                var wide = box.Width * 0.6;
                Bar(c, box.Center.X - (layout.Placeholders.Any(p => p.Role == SlideRole.Subtitle) ? wide / 2 : (box.Width / 2) - 4), box.Center.Y - 2, wide, Accent, 4);
            }
            else if (holder.Role == SlideRole.Subtitle)
            {
                Bar(c, box.Center.X - (box.Width * 0.2), box.Center.Y - 1, box.Width * 0.4);
            }
            else
            {
                for (var y = box.Y + 5; y < box.Bottom - 3; y += 7)
                {
                    c.DrawEllipse(Accent, null, new Point(box.X + 5, y + 1), 1.3, 1.3);
                    Bar(c, box.X + 9, y, (box.Width - 14) * ((int)y % 2 == 0 ? 0.9 : 0.7));
                }
            }
        }
    });

    /// <summary>Una fórmula, como se verá.</summary>
    public static Control Formula(string latex, double width, double height, double size = 17) => new Border
    {
        Classes = { "real" },
        Width = width,
        Height = height,
        Child = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(6), Child = new FormulaView { Latex = latex, FontSize = size } },
    };
}
