using System.Runtime.InteropServices;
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
public sealed record PdfFont(string Name, bool Bold, bool Italic, bool Monospaced, bool Serif);

/// <summary>Una letra.</summary>
/// <param name="Baseline">Altura de su línea base.</param>
/// <param name="Size">Tamaño con el que se ve, en puntos.</param>
/// <param name="Color">Color en <c>RRGGBB</c>.</param>
/// <param name="AfterSpace">El archivo tiene un espacio escrito antes; muchos no los escriben y solo dejan el hueco.</param>
public readonly record struct PdfGlyph(string Text, double Left, double Right, double Baseline, double Size, PdfFont Font, string Color, bool AfterSpace = false);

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
}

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
                if (code is >= 0xD800 and < 0xDC00 && i + 1 < count && Native.FPDFText_GetUnicode(text, i + 1) is >= 0xDC00 and < 0xE000 and var low)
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
                glyphs.Add(new PdfGlyph(letter, box.Left, box.Right, Point(x, y).Y, size, FontOf(text, i, fonts), color, afterSpace));
                (afterSpace, isGuessed) = (false, false);
            }

            return glyphs;
        }
        finally
        {
            Native.FPDFText_ClosePage(text);
        }
    }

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
                    objects.Add(new PdfObject(PdfObjectKind.Path, box, Curved: Native.FPDFPath_CountSegments(item) > 5, Fill: fill, Stroke: stroke) { LineWidth = stroke is null ? 0 : LineWidth(item) });
                    break;
                case 3 when IsPixel(item):
                    // Un solo píxel estirado no es una foto: así pintan algunos programas las rayas y los fondos.
                    objects.Add(new PdfObject(PdfObjectKind.Path, box, Fill: PixelOf(item)));
                    break;
                case 3:
                    objects.Add(new PdfObject(PdfObjectKind.Image, box, Jpeg(item)));
                    break;
                case 5 when !HoldsText(item):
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

    /// <summary>¿Es este objeto agrupado sobre todo texto? Algunos programas meten así la página entera.</summary>
    private static bool HoldsText(nint form)
    {
        var (texts, others) = (0, 0);
        var count = Math.Min(Native.FPDFFormObj_CountObjects(form), 500);
        for (var i = 0; i < count; i++)
        {
            if (Native.FPDFPageObj_GetType(Native.FPDFFormObj_GetObject(form, new CULong((uint)i))) == 1)
            {
                texts++;
            }
            else
            {
                others++;
            }
        }

        return texts > others;
    }

    /// <summary>El JPEG de una imagen derecha, en gris o RGB y sin más filtros: el único caso en el que sus bytes se ven igual fuera del PDF.</summary>
    private byte[]? Jpeg(nint image)
    {
        Native.ImageMetadata metadata;
        Native.Matrix matrix;
        if (_rotation != 0 || Native.FPDFImageObj_GetImageFilterCount(image) != 1
            || Native.Text((buffer, length) => Native.FPDFImageObj_GetImageFilter(image, 0, buffer, length), Encoding.UTF8) != "DCTDecode"
            || Native.FPDFImageObj_GetImageMetadata(image, _page, &metadata) == 0 || metadata.Colorspace is not (1 or 2 or 4 or 5 or 7) || metadata.BitsPerPixel is not (8 or 24)
            || Native.FPDFPageObj_GetMatrix(image, &matrix) == 0 || matrix.A <= 0 || matrix.D <= 0 || Math.Abs(matrix.B) + Math.Abs(matrix.C) > 0.01)
        {
            return null;
        }

        var size = Native.FPDFImageObj_GetImageDataRaw(image, null, new CULong(0)).Value;
        var bytes = new byte[size];
        fixed (byte* first = bytes)
        {
            _ = Native.FPDFImageObj_GetImageDataRaw(image, first, new CULong(size));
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
