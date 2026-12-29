using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace TeXSync.Pdfium;

/// <summary>Un rectángulo de la página en puntos, con el origen arriba a la izquierda, como se ve.</summary>
public readonly record struct PdfBox(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;

    public double Height => Bottom - Top;

    public PdfBox Union(PdfBox other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    public bool Touches(PdfBox other, double margin = 0) =>
        Left - margin < other.Right && other.Left < Right + margin && Top - margin < other.Bottom && other.Top < Bottom + margin;

    public bool Contains(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
}

/// <param name="Name">Nombre en el archivo, sin el prefijo de subconjunto (<c>ABCDEF+</c>).</param>
public sealed record PdfFont(string Name, bool Bold, bool Italic, bool Monospaced, bool Serif)
{
    /// <summary>Una letra hecha para fórmulas, como las de OpenType, la de OpenOffice y las de KaTeX.</summary>
    public bool IsMath { get; } = Name.Contains("Math", StringComparison.OrdinalIgnoreCase) || Name.Contains("Symbol", StringComparison.OrdinalIgnoreCase) || Name.StartsWith("KaTeX", StringComparison.OrdinalIgnoreCase);

    /// <summary>La de los símbolos grandes de TeX: paréntesis, llaves, sumatorios e integrales.</summary>
    public bool IsExtension { get; } = Name.StartsWith("CMEX", StringComparison.OrdinalIgnoreCase) || Name.Contains("MathExtension", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Una letra.</summary>
/// <param name="Baseline">Altura de su línea base.</param>
/// <param name="Size">Tamaño con el que se ve, en puntos.</param>
/// <param name="Color">Color en <c>RRGGBB</c>.</param>
/// <param name="AfterSpace">El archivo tiene un espacio escrito antes; muchos no los escriben y solo dejan el hueco.</param>
public readonly record struct PdfGlyph(string Text, double Left, double Right, double Baseline, double Size, PdfFont Font, string Color, bool AfterSpace = false)
{
    /// <summary>
    /// De dónde a dónde pinta, en los símbolos grandes de las fórmulas: cuelgan de su línea base y miden mucho más que su letra.
    /// <c>null</c> en los demás.
    /// </summary>
    public (double Top, double Bottom)? Ink { get; init; }

    /// <summary>Lo que dice de ella la estructura del archivo; <c>null</c> si nada.</summary>
    public PdfTag? Tag { get; init; }
}

public enum PdfObjectKind
{
    Path,
    Image,

    /// <summary>Un dibujo aparte: así van las figuras de LaTeX y los gráficos de otros programas.</summary>
    Drawing,
}

/// <param name="Jpeg">El archivo JPEG de una imagen que se ve tal cual; <c>null</c> si no lo es.</param>
/// <param name="Curved">El trazo tiene más que un segmento recto o un rectángulo.</param>
/// <param name="Fill">Color de relleno de un trazo en <c>RRGGBB</c>; <c>null</c> si no se rellena o casi no se ve.</param>
/// <param name="Stroke">Color de la línea de un trazo; <c>null</c> si no la tiene.</param>
public sealed record PdfObject(PdfObjectKind Kind, PdfBox Box, byte[]? Jpeg = null, bool Curved = false, string? Fill = null, string? Stroke = null)
{
    /// <summary>Grosor de la línea, en puntos.</summary>
    public double LineWidth { get; init; }

    /// <summary>Un trazo que es un rectángulo derecho.</summary>
    public bool IsBox { get; init; }

    /// <summary>Tiene alguna raya recta en diagonal.</summary>
    public bool IsOblique { get; init; }

    /// <summary>Su lugar entre los objetos de la página.</summary>
    public int Index { get; init; }
}

/// <summary>Los píxeles de una imagen: rojo, verde, azul y opacidad de cada uno, por filas.</summary>
public sealed record PdfPixels(int Width, int Height, byte[] Rgba);

/// <summary>Una página abierta de un <see cref="PdfFile"/>.</summary>
public sealed unsafe class PdfPage : IDisposable
{
    private const int Bgra = 4;

    private readonly nint _document;
    private readonly Native.Rect _bounds;
    private readonly int _rotation; // Cuartos de vuelta a la derecha con los que se muestra.
    private nint _page;

    internal PdfPage(nint document, nint page)
    {
        (_document, _page) = (document, page);
        (Width, Height) = (Native.FPDF_GetPageWidthF(page), Native.FPDF_GetPageHeightF(page));
        _rotation = Native.FPDFPage_GetRotation(page);
        Native.Rect bounds;
        _bounds = Native.FPDF_GetPageBoundingBox(page, &bounds) != 0 ? bounds : new Native.Rect { Top = (float)Height, Right = (float)Width };
    }

    internal nint Handle => _page;

    /// <summary>Ancho con el que se ve, en puntos.</summary>
    public double Width { get; }

    public double Height { get; }

    /// <summary>Dibuja la página en unos píxeles BGRA con fondo transparente. Falso si no se puede.</summary>
    public bool Draw(byte* pixels, int width, int height)
    {
        var target = Native.FPDFBitmap_CreateEx(width, height, Bgra, pixels, width * 4);
        if (target == 0)
        {
            return false;
        }

        Native.FPDF_RenderPageBitmap(target, _page, 0, 0, width, height, 0, 0);
        Native.FPDFBitmap_Destroy(target);
        return true;
    }

    /// <summary>
    /// Dibuja la página en un contexto de dispositivo de Windows, como el de una impresora: las letras y las líneas, como
    /// trazos a su resolución. Falso si no se puede.
    /// </summary>
    /// <param name="turned">Girada un cuarto de vuelta a la derecha; <paramref name="width"/> y <paramref name="height"/> son ya los del papel.</param>
    [SupportedOSPlatform("windows")]
    public bool Print(nint deviceContext, int x, int y, int width, int height, bool turned)
    {
        return Native.FPDF_RenderPage(deviceContext, _page, x, y, width, height, turned ? 1 : 0, WithAnnotations | ForPrinting) != 0;
    }

    /// <summary>
    /// Pinta sobre blanco una franja de la página, en filas de píxeles BGR que ocupan un múltiplo de 4 bytes. Sirve para
    /// imprimir lo que una impresora no sabe mezclar; véase <see cref="Blends"/>.
    /// </summary>
    /// <param name="width">Ancho de la página entera, en píxeles, y también el de la franja.</param>
    /// <param name="top">Primera fila de la franja.</param>
    public bool Paint(byte[] pixels, int width, int height, int top, int rows, bool turned)
    {
        const int bgr = 2;
        const uint white = 0xFFFFFFFF;
        var stride = ((width * 3) + 3) / 4 * 4;
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, stride * rows);
        fixed (byte* first = pixels)
        {
            var target = Native.FPDFBitmap_CreateEx(width, rows, bgr, first, stride);
            if (target == 0)
            {
                return false;
            }

            _ = Native.FPDFBitmap_FillRect(target, 0, 0, width, rows, new CULong(white));
            Native.FPDF_RenderPageBitmap(target, _page, 0, -top, width, height, turned ? 1 : 0, WithAnnotations | ForPrinting);
            Native.FPDFBitmap_Destroy(target);
            return true;
        }
    }

    private const int WithAnnotations = 0x01, ForPrinting = 0x800;

    /// <summary>
    /// ¿Hay algo que se mezcla con lo de debajo, como un relleno a medias o un resaltado? Una impresora de Windows no deja leer lo
    /// que ya tiene pintado, y esos colores saldrían mal al dibujar directamente en ella.
    /// </summary>
    public bool Blends()
    {
        for (var i = 0; i < Native.FPDFPage_GetAnnotCount(_page); i++)
        {
            const int link = 2, widget = 20;
            var mark = Native.FPDFPage_GetAnnot(_page, i);
            var kind = Native.FPDFAnnot_GetSubtype(mark);
            Native.FPDFPage_CloseAnnot(mark);
            if (kind is not (link or widget))
            {
                return true;
            }
        }

        return Native.FPDFPage_HasTransparency(_page) != 0
            || Enumerable.Range(0, Native.FPDFPage_CountObjects(_page)).Any(i => Blends(Native.FPDFPage_GetObject(_page, i), 0));

        static bool Blends(nint item, int depth)
        {
            const int form = 5, deepest = 16;
            return Native.FPDFPageObj_HasTransparency(item) != 0
                || (depth < deepest && Native.FPDFPageObj_GetType(item) == form
                    && Enumerable.Range(0, Native.FPDFFormObj_CountObjects(item)).Any(i => Blends(Native.FPDFFormObj_GetObject(item, new CULong((uint)i)), depth + 1)));
        }
    }

    /// <summary>Dónde hay letras que no se leen por estar giradas, como los rótulos de un eje; las llena <see cref="Glyphs"/>.</summary>
    public IReadOnlyList<PdfBox> Turned => _turned;

    private readonly List<PdfBox> _turned = [];

    /// <summary>Dónde hay letras que el PDF no dice cuáles son; se llena al leer <see cref="Glyphs"/>.</summary>
    public IReadOnlyList<PdfBox> Unread => _unread;

    private readonly List<PdfBox> _unread = [];

    /// <summary>Las letras en el orden del archivo, sin espacios: quien las lee los deduce del hueco. Solo el texto horizontal.</summary>
    public IReadOnlyList<PdfGlyph> Glyphs()
    {
        var text = Native.FPDFText_LoadPage(_page);
        if (text == 0)
        {
            return [];
        }

        try
        {
            var fonts = new Dictionary<(string, int), PdfFont>();
            var glyphs = new List<PdfGlyph>();
            var tags = Tags();
            var (afterSpace, isGuessed) = (false, false);
            var count = Native.FPDFText_CountChars(text);
            for (var i = 0; i < count; i++)
            {
                var code = Native.FPDFText_GetUnicode(text, i);
                if (Native.FPDFText_IsGenerated(text, i) == 1)
                {
                    isGuessed |= code == ' ';
                    continue;
                }

                // Un par subrogado llega en dos partes seguidas.
                string letter;
                Native.Rect shape;
                if (Native.FPDFText_GetLooseCharBox(text, i, &shape) != 0 && TeXSymbols.Of(FontOf(text, i, fonts), code, (shape.Right - shape.Left) / Math.Max(1, Native.FPDFText_GetFontSize(text, i))) is { } symbol)
                {
                    letter = symbol;
                }
                else if (code is >= 0xD800 and < 0xDC00 && i + 1 < count && Native.FPDFText_GetUnicode(text, i + 1) is >= 0xDC00 and < 0xE000 and var low)
                {
                    letter = new string([(char)code, (char)low]);
                }
                else if (code is 2 or 0xFFFE)
                {
                    letter = "-"; // Guion con el que PDFium marca una palabra partida.
                }
                else if (Rune.TryCreate(code, out var rune) && !Rune.IsControl(rune))
                {
                    letter = rune.ToString();
                }
                else if (code is 0x88 or 0x95)
                {
                    letter = "•"; // La viñeta de las letras de LaTeX (TS1) y de Windows, sin tabla que diga cuál es.
                }
                else
                {
                    Native.Rect lost;
                    if (code is not ('\r' or '\n') && Native.FPDFText_GetLooseCharBox(text, i, &lost) != 0)
                    {
                        _unread.Add(FromUser(lost));
                    }

                    continue;
                }

                if (string.IsNullOrWhiteSpace(letter))
                {
                    afterSpace = true;
                    continue;
                }

                Native.Matrix matrix;
                Native.Rect loose;
                double x, y;
                if (Native.FPDFText_GetCharOrigin(text, i, &x, &y) == 0 || Native.FPDFText_GetLooseCharBox(text, i, &loose) == 0
                    || Native.FPDFText_GetMatrix(text, i, &matrix) == 0)
                {
                    continue;
                }

                // La dirección de la letra, ya girada la página: solo se lee lo que se ve horizontal.
                var (dx, dy) = Turn(matrix.A, matrix.B);
                if (dx <= 0 || Math.Abs(dy) > dx * 0.1)
                {
                    _turned.Add(FromUser(loose));
                    continue;
                }

                var size = Native.FPDFText_GetFontSize(text, i) * Math.Sqrt((matrix.C * matrix.C) + (matrix.D * matrix.D));
                if (!(size > 0.5))
                {
                    continue;
                }

                uint r, g, b, a;
                var color = Native.FPDFText_GetFillColor(text, i, &r, &g, &b, &a) != 0 ? $"{r:X2}{g:X2}{b:X2}" : "000000";
                var box = FromUser(loose);

                // La f y otras asoman por encima del espacio que las sigue, y el hueco parece menor: vale el que PDFium deduce por su avance.
                afterSpace |= isGuessed && glyphs.Count > 0 && char.IsLetter(glyphs[^1].Text[0]) && char.IsLetter(letter[0]) && box.Left - glyphs[^1].Right > size * 0.1;
                var font = FontOf(text, i, fonts);
                var ink = InkOf(text, i, font, letter, size);
                glyphs.Add(new PdfGlyph(letter, box.Left, box.Right, Point(x, y).Y, size, font, color, afterSpace)
                {
                    Ink = ink is { } grown ? (grown.Top, grown.Bottom) : null,
                    Tag = tags.Count > 0 ? tags.GetValueOrDefault(Native.FPDFText_GetTextObject(text, i)) : null,
                });
                (afterSpace, isGuessed) = (false, false);
            }

            return glyphs;
        }
        finally
        {
            Native.FPDFText_ClosePage(text);
        }
    }

    /// <summary>
    /// La etiqueta de cada texto de la página. Los de un dibujo incluido no cuentan: sus trozos llevan números propios, que se
    /// confundirían con los de ella.
    /// </summary>
    private Dictionary<nint, PdfTag> Tags()
    {
        const int text = 1;
        var found = new Dictionary<nint, PdfTag>();
        var marks = PdfTag.Read(_page);
        for (var i = 0; i < Native.FPDFPage_CountObjects(_page) && marks.Count > 0; i++)
        {
            var item = Native.FPDFPage_GetObject(_page, i);
            if (Native.FPDFPageObj_GetType(item) == text && marks.TryGetValue(Native.FPDFPageObj_GetMarkedContentID(item), out var tag))
            {
                found[item] = tag;
            }
        }

        return found;
    }

    /// <summary>Los signos que crecen con la fórmula: de ellos hace falta saber de dónde a dónde llegan.</summary>
    private const string Grows = Fences + "√∑∏∐∫∮∬∭⋃⋂⋁⋀⨁⨂⎛⎜⎝⎞⎟⎠⎡⎢⎣⎤⎥⎦⎧⎨⎩⎫⎬⎭⎪";

    /// <summary>Los que también se escriben en su tamaño de siempre.</summary>
    private const string Fences = "()[]{}⟨⟩⌊⌋⌈⌉|‖∣∥";

    /// <summary>Lo que pinta un signo que crece con la fórmula; <c>null</c> si no crece o tiene su tamaño de siempre.</summary>
    private PdfBox? InkOf(nint text, int index, PdfFont font, string letter, double size)
    {
        double left, right, bottom, top;
        if (!(font.IsExtension || (font.IsMath && Grows.Contains(letter[0], StringComparison.Ordinal))) || Native.FPDFText_GetCharBox(text, index, &left, &right, &bottom, &top) == 0)
        {
            return null;
        }

        var ink = FromUser(new Native.Rect { Left = (float)left, Bottom = (float)bottom, Right = (float)right, Top = (float)top });
        return ink.Height > (font.IsExtension || !Fences.Contains(letter[0], StringComparison.Ordinal) ? 0 : size * 1.3) ? ink : null;
    }

    /// <summary>La letra con su línea base, su tamaño y, si es un signo grande de una fórmula, cuál es y hasta dónde llega.</summary>
    internal PdfLetter Place(nint text, int index, PdfLetter letter)
    {
        Native.Matrix matrix;
        double x, y;
        if (letter.Box.Width <= 0 || Native.FPDFText_GetCharOrigin(text, index, &x, &y) == 0 || Native.FPDFText_GetMatrix(text, index, &matrix) == 0)
        {
            return letter;
        }

        // Todas las letras de un mismo objeto de texto tienen la misma fuente.
        var owner = Native.FPDFText_GetTextObject(text, index);
        if (_lastFont is not { } last || last.Owner != owner || index == 0 || owner == 0)
        {
            _lastFont = last = (owner, FontOf(text, index, _fonts));
        }

        var (dx, dy) = Turn(matrix.A, matrix.B);
        var fontSize = Native.FPDFText_GetFontSize(text, index);
        var size = fontSize * Math.Sqrt((matrix.C * matrix.C) + (matrix.D * matrix.D));
        var shown = TeXSymbols.Of(last.Font, Native.FPDFText_GetUnicode(text, index), letter.Box.Width / Math.Max(1, size)) ?? letter.Text;
        return letter with
        {
            Text = shown,
            Baseline = Point(x, y).Y,
            Size = size,
            IsTurned = dx <= 0 || Math.Abs(dy) > dx * 0.1,
            Ink = shown.Length > 0 ? InkOf(text, index, last.Font, shown, size) : null,
        };
    }

    private readonly Dictionary<(string, int), PdfFont> _fonts = [];
    private (nint Owner, PdfFont Font)? _lastFont;

    private static PdfFont FontOf(nint text, int index, Dictionary<(string, int), PdfFont> known)
    {
        const int fixedPitch = 1, serif = 2, italic = 64, forceBold = 1 << 18;
        var flags = 0;
        var name = Native.Text((buffer, length) =>
        {
            int own;
            var size = Native.FPDFText_GetFontInfo(text, index, buffer, length, &own);
            flags = own;
            return size;
        }, Encoding.UTF8);
        if (known.TryGetValue((name, flags), out var font))
        {
            return font;
        }

        var plain = name.IndexOf('+') == 6 ? name[7..] : name;
        bool Has(params ReadOnlySpan<string> words)
        {
            foreach (var word in words)
            {
                if (plain.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // El peso se estima por el grosor del trazo, que en una cursiva engaña: si el nombre dice el estilo, manda.
        var isNamed = Has("italic", "oblique", "regular", "roman", "light", "book");

        // Las de TeX dicen su clase con siglas: CMBX es negrita, CMTI cursiva y CMTT de máquina.
        return known[(name, flags)] = new PdfFont(
            plain,
            (flags & forceBold) != 0 || (!isNamed && Native.FPDFText_GetFontWeight(text, index) >= 600) || Has("bold", "black", "heavy", "cmbx", "sfbx", "cmssbx", "-demi"),
            (flags & italic) != 0 || Has("italic", "oblique", "cmti", "sfti", "cmmi", "cmsl", "sfsl", "cmbxti"),
            (flags & fixedPitch) != 0 || Has("mono", "courier", "consolas", "cmtt", "sftt", "typewriter"),
            (flags & serif) != 0 || Has("times", "cmr", "sfrm", "lmroman", "cmbx", "cmti", "serif", "garamond", "cambria", "georgia", "charter", "palatino", "pagella", "palladio", "termes", "nimbusrom", "schola", "schoolbook", "schlbk", "bookman", "bonum", "utopia",
                "libertin", "minion", "baskerville", "caslon", "stix", "tinos", "crimson", "merriweather", "lora"));
    }

    /// <summary>Trazos, imágenes y dibujos de la página, en el orden en que se pintan.</summary>
    public IReadOnlyList<PdfObject> Objects()
    {
        var objects = new List<PdfObject>();
        var count = Native.FPDFPage_CountObjects(_page);
        for (var i = 0; i < count; i++)
        {
            var item = Native.FPDFPage_GetObject(_page, i);
            float left, bottom, right, top;
            if (item == 0 || Native.FPDFPageObj_GetBounds(item, &left, &bottom, &right, &top) == 0)
            {
                continue;
            }

            var box = FromUser(new Native.Rect { Left = left, Bottom = bottom, Right = right, Top = top });
            switch (Native.FPDFPageObj_GetType(item))
            {
                case 2:
                    // Mover, tres lados y cerrar: hasta cinco segmentos es un rectángulo o una raya.
                    var (fill, stroke) = Colors(item);
                    objects.Add(new PdfObject(PdfObjectKind.Path, box, Curved: Native.FPDFPath_CountSegments(item) > 5, Fill: fill, Stroke: stroke) { LineWidth = stroke is null ? 0 : LineWidth(item), IsBox = IsBox(item), IsOblique = IsOblique(item) });
                    break;
                case 3 when IsPixel(item):
                    // Un solo píxel estirado no es una foto: así pintan algunos programas las rayas y los fondos.
                    objects.Add(new PdfObject(PdfObjectKind.Path, box, Fill: PixelOf(item)));
                    break;
                case 3:
                    objects.Add(new PdfObject(PdfObjectKind.Image, box, Jpeg(item, box)) { Index = i });
                    break;
                case 5 when !HoldsText(item, box):
                    objects.Add(new PdfObject(PdfObjectKind.Drawing, box));
                    break;
            }
        }

        return objects;
    }

    private static double LineWidth(nint path)
    {
        float width;
        Native.Matrix matrix;
        return Native.FPDFPageObj_GetStrokeWidth(path, &width) != 0 && Native.FPDFPageObj_GetMatrix(path, &matrix) != 0 ? width * Math.Sqrt(Math.Abs((matrix.A * matrix.D) - (matrix.B * matrix.C))) : 0;
    }

    /// <summary>¿Son sus segmentos los cuatro lados de un rectángulo? Cada punto comparte una coordenada con el anterior.</summary>
    private static bool IsBox(nint path)
    {
        var count = Native.FPDFPath_CountSegments(path);
        if (count is < 4 or > 5)
        {
            return false;
        }

        var points = new (float X, float Y)[count];
        for (var i = 0; i < count; i++)
        {
            float x, y;
            if (Native.FPDFPathSegment_GetPoint(Native.FPDFPath_GetPathSegment(path, i), &x, &y) == 0)
            {
                return false;
            }

            points[i] = (x, y);
        }

        return points.Distinct().Count() == 4 && points.Zip([.. points.Skip(1), points[0]]).All(p => Math.Abs(p.First.X - p.Second.X) < 0.01 || Math.Abs(p.First.Y - p.Second.Y) < 0.01);
    }

    /// <summary>¿Va alguna de sus rayas rectas en diagonal? Un trazo puede ser varias rayas derechas sueltas.</summary>
    private static bool IsOblique(nint path)
    {
        const double much = 4; // Menos es el quiebro de una esquina.
        var (count, before) = (Native.FPDFPath_CountSegments(path), default((float X, float Y)));
        for (var i = 0; i < count; i++)
        {
            float x, y;
            var segment = Native.FPDFPath_GetPathSegment(path, i);
            if (Native.FPDFPathSegment_GetPoint(segment, &x, &y) == 0)
            {
                return false;
            }

            if (Native.FPDFPathSegment_GetType(segment) == 0 && Math.Abs(x - before.X) > much && Math.Abs(y - before.Y) > much)
            {
                return true;
            }

            before = (x, y);
        }

        return false;
    }

    private static (string? Fill, string? Stroke) Colors(nint path)
    {
        const uint visible = 13; // De 255: menos de un 5 % no se distingue del papel.
        int fills, strokes;
        uint r, g, b, a;
        if (Native.FPDFPath_GetDrawMode(path, &fills, &strokes) == 0)
        {
            return default;
        }

        var fill = fills != 0 && Native.FPDFPageObj_GetFillColor(path, &r, &g, &b, &a) != 0 && a >= visible ? OnPaper(r, g, b, a) : null;
        var stroke = strokes != 0 && Native.FPDFPageObj_GetStrokeColor(path, &r, &g, &b, &a) != 0 && a >= visible ? OnPaper(r, g, b, a) : null;
        return (fill, stroke);
    }

    /// <summary>Un color con transparencia, como se ve sobre el papel.</summary>
    private static string OnPaper(uint r, uint g, uint b, uint a)
    {
        return $"{Mix(r):X2}{Mix(g):X2}{Mix(b):X2}";

        uint Mix(uint color) => ((color * a) + (255 * (255 - a))) / 255;
    }

    private static bool IsPixel(nint image)
    {
        uint width, height;
        return Native.FPDFImageObj_GetImagePixelSize(image, &width, &height) != 0 && width == 1 && height == 1;
    }

    /// <summary>El color de una imagen de un solo píxel; <c>null</c> si no se puede leer.</summary>
    private string? PixelOf(nint image)
    {
        const int alpha = 4; // BGRA; los demás formatos no tienen transparencia.
        var bitmap = Native.FPDFImageObj_GetRenderedBitmap(_document, _page, image);
        if (bitmap == 0)
        {
            return null;
        }

        try
        {
            var (format, stride) = (Native.FPDFBitmap_GetFormat(bitmap), Native.FPDFBitmap_GetStride(bitmap));
            var (x, y) = (Native.FPDFBitmap_GetWidth(bitmap) / 2, Native.FPDFBitmap_GetHeight(bitmap) / 2);
            var first = Native.FPDFBitmap_GetBuffer(bitmap);
            if (first is null || format is < 2 or > alpha)
            {
                return null;
            }

            var pixel = first + (y * stride) + (x * (format == 2 ? 3 : 4));
            return OnPaper(pixel[2], pixel[1], pixel[0], format == alpha ? pixel[3] : 255u);
        }
        finally
        {
            Native.FPDFBitmap_Destroy(bitmap);
        }
    }

    /// <summary>
    /// ¿Es este objeto agrupado sobre todo texto? Algunos programas meten así la página entera. Una gráfica puede llevar más rótulos
    /// que trazos: se conoce en que ocupa solo una parte y pinta de una vez muchas figuras, como sus barras.
    /// </summary>
    private bool HoldsText(nint form, PdfBox box)
    {
        const int many = 40;
        var isPart = box.Width * box.Height < Width * Height / 2;
        var (texts, others) = (0, 0);
        var count = Math.Min(Native.FPDFFormObj_CountObjects(form), 500);
        for (var i = 0; i < count; i++)
        {
            var item = Native.FPDFFormObj_GetObject(form, new CULong((uint)i));
            var type = Native.FPDFPageObj_GetType(item);
            if (type == 1)
            {
                texts++;
            }
            else if (isPart && type == 2 && Native.FPDFPath_CountSegments(item) > many)
            {
                return false;
            }
            else
            {
                others++;
            }
        }

        return texts > others;
    }

    /// <summary>
    /// Una imagen de la página con sus propios píxeles y su transparencia; <c>null</c> si no se puede leer sola, como una recortada.
    /// </summary>
    public PdfPixels? Pixels(PdfObject picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        const int most = 4000;
        var image = picture.Kind == PdfObjectKind.Image ? Native.FPDFPage_GetObject(_page, picture.Index) : 0;
        uint width, height;
        return image == 0 || _rotation != 0 || IsClipped(image, picture.Box) || Native.FPDFImageObj_GetImagePixelSize(image, &width, &height) == 0 || width == 0 || height == 0
            ? null : Render(image, Math.Min(1, most / (double)Math.Max(width, height)) * width, Math.Min(1, most / (double)Math.Max(width, height)) * height);
    }

    /// <summary>Pinta una imagen a ese tamaño: PDFium usa un píxel por punto, así que se agranda mientras tanto.</summary>
    private PdfPixels? Render(nint image, double width, double height)
    {
        Native.Matrix own;
        if (Native.FPDFPageObj_GetMatrix(image, &own) == 0 || Math.Sqrt((own.A * own.A) + (own.B * own.B)) is not (> 0 and var wide) || Math.Sqrt((own.C * own.C) + (own.D * own.D)) is not (> 0 and var tall))
        {
            return null;
        }

        var (x, y) = ((float)(width / wide), (float)(height / tall));
        var sized = new Native.Matrix { A = own.A * x, B = own.B * x, C = own.C * y, D = own.D * y };
        var bitmap = Native.FPDFPageObj_SetMatrix(image, &sized) == 0 ? 0 : Native.FPDFImageObj_GetRenderedBitmap(_document, _page, image);
        _ = Native.FPDFPageObj_SetMatrix(image, &own);
        if (bitmap == 0)
        {
            return null;
        }

        try
        {
            return Read(bitmap);
        }
        finally
        {
            Native.FPDFBitmap_Destroy(bitmap);
        }
    }

    private static PdfPixels? Read(nint bitmap)
    {
        const int gray = 1, bgr = 2, bgra = 4, premultiplied = 5;
        var first = Native.FPDFBitmap_GetBuffer(bitmap);
        var (format, stride) = (Native.FPDFBitmap_GetFormat(bitmap), Native.FPDFBitmap_GetStride(bitmap));
        var (width, height) = (Native.FPDFBitmap_GetWidth(bitmap), Native.FPDFBitmap_GetHeight(bitmap));
        if (first is null || format is < gray or > premultiplied || width <= 0 || height <= 0)
        {
            return null;
        }

        var size = format switch { gray => 1, bgr => 3, _ => 4 };
        var pixels = new byte[width * height * 4];
        for (var (y, at) = (0, 0); y < height; y++)
        {
            for (var x = 0; x < width; x++, at += 4)
            {
                var pixel = first + (y * stride) + (x * size);
                var alpha = format >= bgra ? pixel[3] : byte.MaxValue;
                byte Own(byte color) => format == premultiplied && alpha > 0 ? (byte)Math.Min(byte.MaxValue, color * byte.MaxValue / alpha) : color;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = format == gray ? (pixel[0], pixel[0], pixel[0], alpha) : (Own(pixel[2]), Own(pixel[1]), Own(pixel[0]), alpha);
            }
        }

        return new PdfPixels(width, height, pixels);
    }

    /// <summary>¿Se ve solo una parte de la imagen? Muchos programas la meten en un recorte de su mismo tamaño, que no quita nada.</summary>
    private bool IsClipped(nint image, PdfBox box)
    {
        const double slack = 1;
        var clip = Native.FPDFPageObj_GetClipPath(image);
        var paths = clip == 0 ? 0 : Native.FPDFClipPath_CountPaths(clip);
        for (var p = 0; p < paths; p++)
        {
            var count = Native.FPDFClipPath_CountPathSegments(clip, p);
            var points = new List<(float X, float Y)>();
            for (var i = 0; i < count; i++)
            {
                float x, y;
                if (Native.FPDFPathSegment_GetPoint(Native.FPDFClipPath_GetPathSegment(clip, p, i), &x, &y) != 0)
                {
                    points.Add((x, y));
                }
            }

            if (points.Count == 0)
            {
                continue;
            }

            var shown = FromUser(new Native.Rect { Left = points.Min(q => q.X), Right = points.Max(q => q.X), Bottom = points.Min(q => q.Y), Top = points.Max(q => q.Y) });
            if (count > 5 || shown.Left > box.Left + slack || shown.Top > box.Top + slack || shown.Right < box.Right - slack || shown.Bottom < box.Bottom - slack)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>¿Tiene transparencia? Va en otra imagen, y sin ella su JPEG se vería con fondo.</summary>
    private bool IsTransparent(nint image) => Render(image, 24, 24) is { } small && small.Rgba.Where((_, i) => i % 4 == 3).Any(a => a < byte.MaxValue);

    /// <summary>El JPEG de una imagen derecha y entera, en gris o RGB: el único caso en el que sus bytes se ven igual fuera del PDF.</summary>
    private byte[]? Jpeg(nint image, PdfBox box)
    {
        Native.ImageMetadata metadata;
        Native.Matrix matrix;
        if (_rotation != 0 || Native.FPDFImageObj_GetImageFilterCount(image) is not (> 0 and var filters)
            || Native.Text((buffer, length) => Native.FPDFImageObj_GetImageFilter(image, filters - 1, buffer, length), Encoding.UTF8) != "DCTDecode"
            || Native.FPDFImageObj_GetImageMetadata(image, _page, &metadata) == 0 || metadata.Colorspace is not (1 or 2 or 4 or 5 or 7) || metadata.BitsPerPixel is not (8 or 24)
            || Native.FPDFPageObj_GetMatrix(image, &matrix) == 0 || matrix.A <= 0 || matrix.D <= 0 || Math.Abs(matrix.B) + Math.Abs(matrix.C) > 0.01 || IsClipped(image, box) || IsTransparent(image))
        {
            return null;
        }

        var size = Native.FPDFImageObj_GetImageDataDecoded(image, null, new CULong(0)).Value;
        var bytes = new byte[size];
        fixed (byte* first = bytes)
        {
            _ = Native.FPDFImageObj_GetImageDataDecoded(image, first, new CULong(size));
        }

        return bytes is [0xFF, 0xD8, ..] ? bytes : null;
    }

    /// <summary>Los vínculos a la web y dónde están.</summary>
    public IReadOnlyList<(PdfBox Box, string Target)> Links()
    {
        const uint openAddress = 3;
        var links = new List<(PdfBox, string)>();
        var position = 0;
        nint link;
        while (Native.FPDFLink_Enumerate(_page, &position, &link) != 0)
        {
            Native.Rect rect;
            var action = Native.FPDFLink_GetAction(link);
            if (action == 0 || Native.FPDFAction_GetType(action).Value != openAddress || Native.FPDFLink_GetAnnotRect(link, &rect) == 0)
            {
                continue;
            }

            if (Native.Text((buffer, length) => Native.FPDFAction_GetURIPath(_document, action, buffer, length), Encoding.UTF8) is { Length: > 0 } target)
            {
                links.Add((FromUser(rect), target));
            }
        }

        return links;
    }

    // ---------------------------------------------------------------- Coordenadas

    /// <summary>De las del archivo (hacia arriba y sin girar) a las de la página como se ve.</summary>
    internal (double X, double Y) Point(double x, double y)
    {
        var (left, right, bottom, top) = (_bounds.Left, _bounds.Right, _bounds.Bottom, _bounds.Top);
        return _rotation switch
        {
            1 => (y - bottom, x - left),
            2 => (right - x, y - bottom),
            3 => (top - y, right - x),
            _ => (x - left, top - y),
        };
    }

    /// <summary>Una dirección, con la vertical hacia arriba, después del giro de la página.</summary>
    private (double X, double Y) Turn(double x, double y) => _rotation switch
    {
        1 => (y, -x),
        2 => (-x, -y),
        3 => (-y, x),
        _ => (x, y),
    };

    internal PdfBox FromUser(Native.Rect rect)
    {
        var (a, b) = (Point(rect.Left, rect.Bottom), Point(rect.Right, rect.Top));
        return new PdfBox(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }

    /// <summary>Un rectángulo de la página como se ve, en las coordenadas del archivo.</summary>
    internal (float Left, float Bottom, float Right, float Top) ToUser(PdfBox box)
    {
        var (a, b) = (ToUser(box.Left, box.Top), ToUser(box.Right, box.Bottom));
        return ((float)Math.Min(a.X, b.X), (float)Math.Min(a.Y, b.Y), (float)Math.Max(a.X, b.X), (float)Math.Max(a.Y, b.Y));
    }

    /// <summary>Un punto de la página como se ve, en las coordenadas del archivo.</summary>
    internal (double X, double Y) ToUser(double x, double y) => _rotation switch
    {
        1 => (y + _bounds.Left, x + _bounds.Bottom),
        2 => (_bounds.Right - x, y + _bounds.Bottom),
        3 => (_bounds.Right - y, _bounds.Top - x),
        _ => (x + _bounds.Left, _bounds.Top - y),
    };

    public void Dispose()
    {
        if (_page != 0)
        {
            Native.FPDF_ClosePage(_page);
            _page = 0;
        }
    }
}
