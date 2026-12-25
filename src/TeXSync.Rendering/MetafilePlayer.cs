using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TeXSync.Rendering;

/// <summary>
/// Dibuja metarchivos EMF y WMF sin Windows: repite sus órdenes de GDI (trazos, rellenos, curvas, texto, imágenes y
/// recortes) sobre un mapa de bits transparente. No entiende las de EMF+, que casi siempre llevan su copia en EMF, ni las
/// operaciones de mezcla raras. En Windows se usa <see cref="GdiPicture"/>, que es el original.
/// </summary>
internal sealed partial class MetafilePlayer
{
    /// <summary>Pluma; sin color no pinta (PS_NULL).</summary>
    private sealed record PenObject(Color? Color, double Width, IDashStyle? Dash, PenLineCap Cap, PenLineJoin Join, bool Cosmetic);

    private sealed record BrushObject(IBrush? Fill);

    private sealed record FontObject(string Family, double Height, bool Bold, bool Italic, bool Underline, bool StrikeOut, double Escapement);

    /// <summary>Un objeto que ocupa su número pero no se usa (paletas, regiones).</summary>
    private sealed record OtherObject;

    /// <summary>Estado del contexto de dibujo: lo que guardan y recuperan SaveDC y RestoreDC.</summary>
    private sealed record State
    {
        public int MapMode { get; set; } = 1;
        public Point WindowOrigin { get; set; }
        public Vector WindowExtent { get; set; } = new(1, 1);
        public Point ViewportOrigin { get; set; }
        public Vector ViewportExtent { get; set; } = new(1, 1);
        public Matrix World { get; set; } = Matrix.Identity;
        public PenObject Pen { get; set; } = MakePen(0, 0, 0, cosmetic: true);
        public BrushObject Brush { get; set; } = new(Brushes.White);
        public FontObject Font { get; set; } = new("Arial", -12, false, false, false, false, 0);
        public Color TextColor { get; set; } = Colors.Black;
        public Color Background { get; set; } = Colors.White;
        public bool Opaque { get; set; } = true;
        public int TextAlign { get; set; }
        public bool Winding { get; set; }
        public bool Clockwise { get; set; }
        public Point Position { get; set; }
        public Geometry? Clip { get; set; }
    }

    private sealed record Pixels(int Width, int Height, byte[] Bgra);

    private readonly byte[] _data;
    private readonly bool _wmf;
    private readonly DrawingContext _context;

    /// <summary>De las coordenadas de dispositivo del metarchivo a las del mapa de bits.</summary>
    private readonly Matrix _page;

    /// <summary>Puntos de dispositivo por milímetro, para los modos de medida métricos.</summary>
    private readonly Vector _perMillimeter;

    private readonly Dictionary<int, object> _objects = [];
    private readonly Stack<State> _saved = [];
    private State _state = new();

    /// <summary>Trazado entre BeginPath y EndPath; <c>null</c> fuera.</summary>
    private Figures? _recording;
    private Figures? _path;

    /// <summary>Máscara pendiente de una imagen transparente (SRCAND seguido de SRCPAINT o SRCINVERT en el mismo sitio).</summary>
    private (Rect Target, Pixels Mask)? _mask;

    private MetafilePlayer(byte[] data, bool wmf, DrawingContext context, Matrix page, Vector perMillimeter)
    {
        (_data, _wmf, _context, _page, _perMillimeter) = (data, wmf, context, page, perMillimeter);
    }

    /// <summary>El dibujo con fondo transparente, o <c>null</c> si no tiene tamaño.</summary>
    public static RenderTargetBitmap? Draw(byte[] data)
    {
        var wmf = data[1] != 0 || data[2] == 9;
        Rect frame;
        var perMillimeter = new Vector(96 / 25.4, 96 / 25.4);
        if (wmf)
        {
            frame = Pictures.IsPlaceable(data) ? new Rect(new Point(Short(data, 6), Short(data, 8)), new Point(Short(data, 10), Short(data, 12))).Normalize() : WmfWindow(data);
        }
        else
        {
            // El marco va en centésimas de milímetro del dispositivo en que se grabó.
            var (dw, dh, mw, mh) = (Int(data, 72), Int(data, 76), Int(data, 80), Int(data, 84));
            if (dw > 0 && dh > 0 && mw > 0 && mh > 0)
            {
                perMillimeter = new Vector(dw / (double)mw, dh / (double)mh);
            }

            frame = new Rect(
                new Point(Int(data, 24) / 100.0 * perMillimeter.X, Int(data, 28) / 100.0 * perMillimeter.Y),
                new Point(Int(data, 32) / 100.0 * perMillimeter.X, Int(data, 36) / 100.0 * perMillimeter.Y));
        }

        if (frame.Width <= 0 || frame.Height <= 0)
        {
            return null;
        }

        var scale = Pictures.Side / Math.Max(frame.Width, frame.Height);
        var size = new PixelSize(Math.Max((int)Math.Round(frame.Width * scale), 1), Math.Max((int)Math.Round(frame.Height * scale), 1));
        var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        using (context.PushTextOptions(Pictures.SmoothText))
        {
            // Un WMF se estira a toda la caja: su ventana es la imagen.
            var page = wmf ? Matrix.Identity
                : Matrix.CreateTranslation(-frame.X, -frame.Y) * Matrix.CreateScale(size.Width / frame.Width, size.Height / frame.Height);
            var player = new MetafilePlayer(data, wmf, context, page, perMillimeter);
            if (wmf)
            {
                player._state.MapMode = 8;
                player._state.WindowOrigin = frame.Position;
                player._state.WindowExtent = new Vector(frame.Width, frame.Height);
                player._state.ViewportExtent = new Vector(size.Width, size.Height);
                player.PlayWmf();
            }
            else
            {
                player.PlayEmf();
            }
        }

        return bitmap;
    }

    private static int Int(byte[] data, int at) => at >= 0 && at + 4 <= data.Length ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at)) : 0;

    private static short Short(byte[] data, int at) => at >= 0 && at + 2 <= data.Length ? BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at)) : (short)0;

    private static Color Rgb(int value) => Color.FromRgb((byte)value, (byte)(value >> 8), (byte)(value >> 16));

    // ---- Coordenadas

    /// <summary>De coordenadas lógicas a las del mapa de bits: mundo, ventana y área de dibujo, y página.</summary>
    private Matrix Logical()
    {
        var s = _state;
        double sx = 1, sy = 1;
        if (s.MapMode is 7 or 8)
        {
            (sx, sy) = (s.ViewportExtent.X / Nonzero(s.WindowExtent.X), s.ViewportExtent.Y / Nonzero(s.WindowExtent.Y));
            if (s.MapMode == 7)
            {
                var side = Math.Min(Math.Abs(sx), Math.Abs(sy));
                (sx, sy) = (Math.CopySign(side, sx), Math.CopySign(side, sy));
            }
        }
        else if (s.MapMode != 1)
        {
            // Milímetros (décimas y centésimas), pulgadas (centésimas y milésimas) y twips, con la y hacia arriba.
            var unit = s.MapMode switch { 2 => 0.1, 3 => 0.01, 4 => 0.254, 5 => 0.0254, _ => 25.4 / 1440 };
            (sx, sy) = (unit * _perMillimeter.X, -unit * _perMillimeter.Y);
        }

        return s.World * Matrix.CreateTranslation(-s.WindowOrigin.X, -s.WindowOrigin.Y) * Matrix.CreateScale(sx, sy)
            * Matrix.CreateTranslation(s.ViewportOrigin.X, s.ViewportOrigin.Y) * _page;
    }

    private static double Nonzero(double value) => value == 0 ? 1 : value;

    /// <summary>Lo que aumenta una medida al pasar a la página.</summary>
    private static double ScaleOf(Matrix matrix) => Math.Sqrt(Math.Abs(matrix.GetDeterminant()));

    // ---- Trazados

    /// <summary>Trazado en las coordenadas del mapa de bits.</summary>
    private sealed class Figures
    {
        public List<(Point Start, List<(Point? C1, Point C2, Point End)> Segments, bool Closed)> Items { get; } = [];

        public void Move(Point to) => Items.Add((to, [], false));

        public void Line(Point to) => Items[^1].Segments.Add((null, default, to));

        public void Curve(Point c1, Point c2, Point to) => Items[^1].Segments.Add((c1, c2, to));

        public void Close()
        {
            if (Items.Count > 0)
            {
                Items[^1] = Items[^1] with { Closed = true };
            }
        }

        public void Add(List<Point> points, Matrix matrix, bool close)
        {
            if (points.Count == 0)
            {
                return;
            }

            Move(points[0].Transform(matrix));
            foreach (var point in points.Skip(1))
            {
                Line(point.Transform(matrix));
            }

            if (close)
            {
                Close();
            }
        }

        public void AddCurves(List<Point> points, int from, Matrix matrix)
        {
            for (var i = from; i + 2 < points.Count; i += 3)
            {
                Curve(points[i].Transform(matrix), points[i + 1].Transform(matrix), points[i + 2].Transform(matrix));
            }
        }

        public StreamGeometry ToGeometry(bool winding)
        {
            var geometry = new StreamGeometry();
            using var figure = geometry.Open();
            figure.SetFillRule(winding ? FillRule.NonZero : FillRule.EvenOdd);
            foreach (var (start, segments, closed) in Items.Where(i => i.Segments.Count > 0))
            {
                figure.BeginFigure(start, isFilled: true);
                foreach (var (c1, c2, end) in segments)
                {
                    if (c1 is { } control)
                    {
                        figure.CubicBezierTo(control, c2, end);
                    }
                    else
                    {
                        figure.LineTo(end);
                    }
                }

                figure.EndFigure(closed);
            }

            return geometry;
        }
    }

    private static Figures Polyline(List<Point> points, Matrix matrix, bool close)
    {
        var figures = new Figures();
        figures.Add(points, matrix, close);
        return figures;
    }

    private static Figures Polygon(Rect box, Matrix matrix) => Polyline([box.TopLeft, box.TopRight, box.BottomRight, box.BottomLeft], matrix, close: true);

    /// <summary>Arco de elipse dentro de una caja desde un ángulo y con un recorrido, en radianes: su principio y sus curvas.</summary>
    private static List<Point> Arc(Rect box, double from, double sweep)
    {
        var count = Math.Max((int)Math.Ceiling((Math.Abs(sweep) / (Math.PI / 2)) - 1e-9), 1);
        var step = sweep / count;
        var k = 4.0 / 3 * Math.Tan(step / 4);
        Point At(double cos, double sin) => new(box.Center.X + (box.Width / 2 * cos), box.Center.Y + (box.Height / 2 * sin));
        var points = new List<Point> { At(Math.Cos(from), Math.Sin(from)) };
        for (var i = 0; i < count; i++)
        {
            var (a, b) = (from + (i * step), from + ((i + 1) * step));
            points.Add(At(Math.Cos(a) - (k * Math.Sin(a)), Math.Sin(a) + (k * Math.Cos(a))));
            points.Add(At(Math.Cos(b) + (k * Math.Sin(b)), Math.Sin(b) - (k * Math.Cos(b))));
            points.Add(At(Math.Cos(b), Math.Sin(b)));
        }

        return points;
    }

    // ---- Dibujo

    /// <summary>Dibuja un trazado o, entre BeginPath y EndPath, lo añade al trazado en curso.</summary>
    private void Paint(Figures figures, bool fill, bool stroke = true)
    {
        if (_recording is { } recording)
        {
            recording.Items.AddRange(figures.Items);
            return;
        }

        var brush = fill ? _state.Brush.Fill : null;
        var pen = stroke ? PenFor(_state.Pen) : null;
        if (brush is not null || pen is not null)
        {
            Clipped(() => _context.DrawGeometry(brush, pen, figures.ToGeometry(_state.Winding)));
        }
    }

    private Pen? PenFor(PenObject pen)
    {
        if (pen.Color is not { } color)
        {
            return null;
        }

        // Nunca más fina que un punto del dispositivo, como en GDI.
        var device = _wmf ? 1 : ScaleOf(_page);
        var width = Math.Max(pen.Width * (pen.Cosmetic ? device : ScaleOf(Logical())), Math.Max(device, 1));
        return new Pen(new SolidColorBrush(color), width, pen.Dash, pen.Cap, pen.Join);
    }

    private void Clipped(Action draw)
    {
        if (_state.Clip is not { } clip)
        {
            draw();
            return;
        }

        using (_context.PushGeometryClip(clip))
        {
            draw();
        }
    }

    /// <param name="mode">1 = intersección, 2 = unión, 4 = diferencia, 5 = sustituir.</param>
    private void Clip(Geometry? region, int mode)
    {
        if (region is null || mode == 5)
        {
            _state.Clip = region;
            return;
        }

        var clip = _state.Clip ?? new RectangleGeometry(new Rect(-1e5, -1e5, 2e5, 2e5));
        _state.Clip = new CombinedGeometry(mode switch { 2 => GeometryCombineMode.Union, 4 => GeometryCombineMode.Exclude, _ => GeometryCombineMode.Intersect }, clip, region);
    }

    /// <summary>Rectángulo, con las esquinas redondeadas si se da su tamaño.</summary>
    private void Box(Rect box, double cornerWidth = 0, double cornerHeight = 0)
    {
        var matrix = Logical();
        var round = new Size(Math.Min(Math.Abs(cornerWidth), box.Width), Math.Min(Math.Abs(cornerHeight), box.Height));
        if (round.Width <= 0 || round.Height <= 0)
        {
            Paint(Polygon(box, matrix), fill: true);
            return;
        }

        var figures = new Figures();
        var (right, bottom) = (box.Right - round.Width, box.Bottom - round.Height);
        (Point Corner, double From)[] corners = [(box.TopLeft, Math.PI), (new(right, box.Top), -Math.PI / 2), (new(right, bottom), 0), (new(box.Left, bottom), Math.PI / 2)];
        foreach (var (corner, from) in corners)
        {
            var arc = Arc(new Rect(corner, round), from, Math.PI / 2);
            if (figures.Items.Count == 0)
            {
                figures.Move(arc[0].Transform(matrix));
            }
            else
            {
                figures.Line(arc[0].Transform(matrix));
            }

            figures.AddCurves(arc, 1, matrix);
        }

        figures.Close();
        Paint(figures, fill: true);
    }

    /// <param name="kind">0 elipse entera, 1 arco, 2 segmento (cuerda), 3 sector, 4 arco unido a la posición actual.</param>
    private void Ellipse(Rect box, int kind, Point start = default, Point end = default)
    {
        if (box.Width <= 0 || box.Height <= 0)
        {
            return;
        }

        var matrix = Logical();
        var (from, sweep) = (0d, 2 * Math.PI);
        if (kind != 0)
        {
            // Los ángulos, en la elipse hecha círculo. Se recorre al revés que el reloj, tal como se ve.
            double Angle(Point p) => Math.Atan2((p.Y - box.Center.Y) / box.Height, (p.X - box.Center.X) / box.Width);
            from = Angle(start);
            sweep = Angle(end) - from;
            var forward = _state.Clockwise != (matrix.GetDeterminant() < 0);
            sweep += forward && sweep <= 0 ? 2 * Math.PI : !forward && sweep >= 0 ? -2 * Math.PI : 0;
        }

        var arc = Arc(box, from, sweep);
        var figures = new Figures();
        if (kind is 3 or 4)
        {
            figures.Move((kind == 3 ? box.Center : _state.Position).Transform(matrix));
            figures.Line(arc[0].Transform(matrix));
        }
        else
        {
            figures.Move(arc[0].Transform(matrix));
        }

        figures.AddCurves(arc, 1, matrix);
        if (kind is 0 or 2 or 3)
        {
            figures.Close();
        }

        Paint(figures, fill: kind is 0 or 2 or 3);
        if (kind == 4)
        {
            _state.Position = arc[^1];
        }
    }

    /// <summary>Sigue desde la posición actual con rectas o curvas hasta el último punto.</summary>
    private void Continue(List<Point> points, bool curves)
    {
        if (points.Count == 0)
        {
            return;
        }

        var matrix = Logical();
        var figures = _recording ?? new Figures();
        if (figures.Items.Count == 0 || figures.Items[^1].Closed)
        {
            figures.Move(_state.Position.Transform(matrix));
        }

        if (curves)
        {
            figures.AddCurves(points, 0, matrix);
        }
        else
        {
            points.ForEach(p => figures.Line(p.Transform(matrix)));
        }

        _state.Position = points[^1];
        if (_recording is null)
        {
            Paint(figures, fill: false);
        }
    }

    // ---- Texto

    /// <param name="advances">Avance de cada carácter en unidades lógicas; vacío = los de la letra.</param>
    private void Text(string text, Point at, List<double> advances)
    {
        if (text.Length == 0)
        {
            return;
        }

        var font = _state.Font;

        // El alto negativo es el de la letra; el positivo, el de la línea.
        var em = font.Height < 0 ? -font.Height : font.Height > 0 ? font.Height / 1.15 : 12;
        var typeface = new Typeface(OfficeFonts.Family(font.Family), font.Italic ? FontStyle.Italic : FontStyle.Normal, font.Bold ? FontWeight.Bold : FontWeight.Normal);
        FormattedText Layout(string part)
        {
            var formatted = new FormattedText(part, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, em, new SolidColorBrush(_state.TextColor));
            if (font.Underline || font.StrikeOut)
            {
                formatted.SetTextDecorations([.. font.Underline ? [TextRules.Underline] : Array.Empty<TextDecoration>(), .. font.StrikeOut ? [TextRules.Strike] : Array.Empty<TextDecoration>()]);
            }

            return formatted;
        }

        var whole = Layout(text);
        var spaced = advances.Count >= text.Length;
        var width = spaced ? advances.Take(text.Length).Sum() : whole.WidthIncludingTrailingWhitespace;
        var follow = (_state.TextAlign & 1) != 0;
        at = follow ? _state.Position : at;
        var x = (_state.TextAlign & 6) switch { 6 => -width / 2, 2 => -width, _ => 0 };
        var y = (_state.TextAlign & 24) switch { 24 => -whole.Baseline, 8 => -whole.Height, _ => 0 };

        // Las letras no se voltean aunque la y del metarchivo vaya hacia arriba.
        var matrix = Logical();
        var upright = matrix.M22 < 0 && matrix.M11 > 0 ? Matrix.CreateScale(1, -1) : Matrix.Identity;
        var place = Matrix.CreateTranslation(x, y) * Matrix.CreateRotation(-font.Escapement * Math.PI / 180) * upright * Matrix.CreateTranslation(at.X, at.Y) * matrix;
        Clipped(() =>
        {
            using (_context.PushTransform(place))
            {
                if (_state.Opaque)
                {
                    _context.FillRectangle(new SolidColorBrush(_state.Background), new Rect(0, 0, width, whole.Height));
                }

                if (!spaced)
                {
                    _context.DrawText(whole, default);
                    return;
                }

                var pen = 0d;
                for (var i = 0; i < text.Length; i++)
                {
                    var length = char.IsSurrogatePair(text, i) ? 2 : 1;
                    _context.DrawText(Layout(text.Substring(i, length)), new Point(pen, 0));
                    pen += advances[i] + (length == 2 ? advances[i + 1] : 0);
                    i += length - 1;
                }
            }
        });
        if (follow)
        {
            _state.Position = at + new Vector(width, 0);
        }
    }

    private static string Ansi(ReadOnlySpan<byte> bytes) => CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes);

    // ---- Imágenes

    /// <summary>
    /// Una imagen DIB sin comprimir (cabecera en <paramref name="header"/>, píxeles en <paramref name="bits"/> o detrás de la
    /// paleta) en BGRA, o <c>null</c> si no se entiende.
    /// </summary>
    private Pixels? Dib(int header, int? bits, bool alpha = false)
    {
        var size = Int(_data, header);
        if (size is not 12 and < 40)
        {
            return null;
        }

        var old = size == 12;
        var (width, rows, depth) = old
            ? ((ushort)Short(_data, header + 4), (ushort)Short(_data, header + 6), Short(_data, header + 10))
            : (Int(_data, header + 4), Int(_data, header + 8), Short(_data, header + 14));
        var (compression, used) = old ? (0, 0) : (Int(_data, header + 16), Int(_data, header + 32));
        var height = Math.Abs((long)rows);
        if (width is <= 0 or > 20_000 || height is <= 0 or > 20_000 || compression is not (0 or 3) || depth is not (1 or 4 or 8 or 16 or 24 or 32) || used is < 0 or > 256)
        {
            return null;
        }

        var palette = header + size + (compression == 3 && size == 40 ? 12 : 0);
        var entry = old ? 3 : 4;
        var colors = depth > 8 ? used : used > 0 ? used : 1 << depth;
        var start = bits ?? palette + (colors * entry);
        var stride = ((width * depth) + 31) / 32 * 4;
        if (start < 0 || palette + (colors * entry) > _data.Length || start + (stride * height) > _data.Length)
        {
            return null;
        }

        var green6 = compression == 3 && depth == 16 && Int(_data, header + 44) == 0x07E0;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var line = start + (stride * (rows > 0 ? (int)height - 1 - y : y));
            for (var x = 0; x < width; x++)
            {
                byte b, g, r, a = 255;
                switch (depth)
                {
                    case 16:
                        var value = (ushort)Short(_data, line + (x * 2));
                        b = (byte)((value & 31) * 255 / 31);
                        g = (byte)(green6 ? ((value >> 5) & 63) * 255 / 63 : ((value >> 5) & 31) * 255 / 31);
                        r = (byte)(((value >> (green6 ? 11 : 10)) & 31) * 255 / 31);
                        break;
                    case 24 or 32:
                        var at = line + (x * depth / 8);
                        (b, g, r) = (_data[at], _data[at + 1], _data[at + 2]);
                        a = alpha && depth == 32 ? _data[at + 3] : a;
                        break;
                    default:
                        var index = (_data[line + (x * depth / 8)] >> (8 - depth - (x * depth % 8))) & ((1 << depth) - 1);
                        var color = palette + (Math.Min(index, colors - 1) * entry);
                        (b, g, r) = (_data[color], _data[color + 1], _data[color + 2]);
                        break;
                }

                var to = ((y * width) + x) * 4;
                (pixels[to], pixels[to + 1], pixels[to + 2], pixels[to + 3]) = (b, g, r, a);
            }
        }

        return new Pixels(width, (int)height, pixels);
    }

    /// <param name="premultiplied">El color ya está multiplicado por su opacidad (AlphaBlend).</param>
    private static Bitmap ToBitmap(Pixels pixels, bool premultiplied)
    {
        var handle = GCHandle.Alloc(pixels.Bgra, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, premultiplied ? AlphaFormat.Premul : AlphaFormat.Unpremul, handle.AddrOfPinnedObject(),
                new PixelSize(pixels.Width, pixels.Height), new Vector(96, 96), pixels.Width * 4);
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>Copia una parte de una imagen a una caja, según la operación de mezcla (<paramref name="rop"/>).</summary>
    private void Blit(Pixels? image, Rect source, Rect target, int rop, bool alpha = false, double opacity = 1)
    {
        const int And = 0x008800C6, Or = 0x00EE0086, Xor = 0x00660046;
        if (image is null || target.Width == 0 || target.Height == 0)
        {
            return;
        }

        if (rop == And)
        {
            _mask = (target, image);
            return;
        }

        if (rop is Or or Xor && _mask is var (where, mask) && where == target && mask.Width == image.Width && mask.Height == image.Height)
        {
            // Donde la máscara es blanca se ve lo de debajo.
            var cut = (byte[])image.Bgra.Clone();
            for (var i = 0; i < cut.Length; i += 4)
            {
                cut[i + 3] = (byte)(255 - mask.Bgra[i]);
            }

            image = image with { Bgra = cut };
        }

        _mask = null;
        var matrix = Logical();

        // Un ancho o alto negativo refleja la imagen.
        var mirror = Matrix.CreateScale(target.Width < 0 ? -1 : 1, target.Height < 0 ? -1 : 1) * Matrix.CreateTranslation(target.X, target.Y);
        var box = new Rect(0, 0, Math.Abs(target.Width), Math.Abs(target.Height));
        Clipped(() =>
        {
            using var bitmap = ToBitmap(image, alpha);
            using (_context.PushTransform(mirror * matrix))
            using (_context.PushOpacity(opacity))
            {
                _context.DrawImage(bitmap, source.Normalize().Intersect(new Rect(bitmap.Size)), box);
            }
        });
    }

    /// <summary>Rellena una caja sin imagen: blanco, negro o la brocha.</summary>
    private void PatternBlit(Rect box, int rop)
    {
        var brush = rop switch { 0x00FF0062 => Brushes.White, 0x00000042 => Brushes.Black, 0x00F00021 => _state.Brush.Fill, _ => null };
        if (brush is not null)
        {
            Clipped(() => _context.DrawGeometry(brush, null, Polygon(box.Normalize(), Logical()).ToGeometry(false)));
        }
    }

    // ---- Objetos

    private static PenObject MakePen(int style, double width, int color, bool cosmetic)
    {
        IDashStyle? dash = (style & 15) switch
        {
            1 => DashStyle.Dash,
            2 => DashStyle.Dot,
            3 => DashStyle.DashDot,
            4 => DashStyle.DashDotDot,
            _ => null,
        };
        var cap = (style & 0xF00) switch { 0x100 => PenLineCap.Square, 0x200 => PenLineCap.Flat, _ => PenLineCap.Round };
        var join = (style & 0xF000) switch { 0x1000 => PenLineJoin.Bevel, 0x2000 => PenLineJoin.Miter, _ => PenLineJoin.Round };
        return new PenObject((style & 15) == 5 ? null : Rgb(color), Math.Abs(width), dash, cap, join, cosmetic);
    }

    /// <summary>Brocha: lisa, vacía o rayada (que se dibuja con su color suavizado).</summary>
    private static BrushObject MakeBrush(int style, int color) => new(style switch
    {
        0 => new SolidColorBrush(Rgb(color)),
        1 => null,
        _ => new SolidColorBrush(Rgb(color), 0.4),
    });

    /// <summary>Brocha de trama: se dibuja con el color medio de su imagen, como se ve de lejos.</summary>
    private static BrushObject PatternBrush(Pixels? image)
    {
        if (image is null)
        {
            return new(Brushes.LightGray);
        }

        byte Mean(int channel) => (byte)Enumerable.Range(0, image.Bgra.Length / 4).Average(i => image.Bgra[(i * 4) + channel]);
        return new(new SolidColorBrush(Color.FromRgb(Mean(2), Mean(1), Mean(0))));
    }

    /// <summary>Una letra; <paramref name="flags"/> apunta a los bytes de cursiva, subrayado y tachado.</summary>
    private FontObject MakeFont(string family, double height, int escapement, int weight, int flags)
    {
        // Los nombres de las letras de las primeras versiones de Windows, que hoy son otras.
        family = family.Split('\0')[0];
        family = family.ToUpperInvariant() switch
        {
            "" or "HELV" or "HELVETICA" or "MS SANS SERIF" or "MS SHELL DLG" or "SYSTEM" => "Arial",
            "TMS RMN" or "TIMES" or "MS SERIF" or "ROMAN" => "Times New Roman",
            "COURIER" or "TERMINAL" or "FIXEDSYS" => "Courier New",
            _ => family,
        };
        return new FontObject(family, height, weight >= 600, _data[flags] != 0, _data[flags + 1] != 0, _data[flags + 2] != 0, escapement / 10.0);
    }

    private void Select(object? chosen)
    {
        switch (chosen)
        {
            case PenObject pen:
                _state.Pen = pen;
                break;
            case BrushObject brush:
                _state.Brush = brush;
                break;
            case FontObject font:
                _state.Font = font;
                break;
        }
    }

    /// <summary>Objetos de serie de GDI (<c>0x80000000 + n</c>).</summary>
    private static object? Stock(int index) => index switch
    {
        0 => MakeBrush(0, 0xFFFFFF),
        1 => MakeBrush(0, 0xC0C0C0),
        2 => MakeBrush(0, 0x808080),
        3 => MakeBrush(0, 0x404040),
        4 => MakeBrush(0, 0),
        5 => MakeBrush(1, 0),
        6 => MakePen(0, 0, 0xFFFFFF, cosmetic: true),
        7 => MakePen(0, 0, 0, cosmetic: true),
        8 => MakePen(5, 0, 0, cosmetic: true),
        >= 10 and <= 17 => new FontObject(index is 10 or 11 or 16 ? "Courier New" : "Arial", -12, false, false, false, false, 0),
        _ => null,
    };

    private void Save()
    {
        _saved.Push(_state);
        _state = _state with { };
    }

    /// <param name="which">Negativo: cuántos atrás; positivo: cuál de los guardados.</param>
    private void Restore(int which)
    {
        for (var count = which < 0 ? -which : _saved.Count - which + 1; count > 0 && _saved.Count > 0; count--)
        {
            _state = _saved.Pop();
        }
    }
}
