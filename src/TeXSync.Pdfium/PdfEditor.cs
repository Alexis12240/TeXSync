using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace TeXSync.Pdfium;

/// <summary>Una letra de una página, en el orden de lectura del archivo; un fin de línea es <c>\n</c> y no ocupa sitio.</summary>
public readonly record struct PdfLetter(string Text, PdfBox Box);

public enum PdfMarkKind
{
    Note,
    Highlight,
    Ink,
    Other,
}

/// <summary>Algo puesto encima de la página, que no es parte de ella.</summary>
/// <param name="Index">Su lugar entre los de su página; cambia al quitar otro.</param>
/// <param name="Id">Lo que la distingue mientras el archivo no la cambie.</param>
/// <param name="Date">Cuándo se cambió, en el formato de los PDF (<c>D:20261224…</c>).</param>
/// <param name="IsDone">Resuelta; solo TeXSync lo entiende, los demás programas la siguen enseñando.</param>
public sealed record PdfMark(int Page, int Index, string Id, PdfMarkKind Kind, PdfBox Box, string Text, string Author, string Date, bool IsDone)
{
    public DateTimeOffset? Changed =>
        Date.Length >= 16 && DateTime.TryParseExact(Date.AsSpan(2, 14), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? new DateTimeOffset(time, Date[16] is '+' or '-' && int.TryParse(Date.AsSpan(16, Math.Min(3, Date.Length - 16)), CultureInfo.InvariantCulture, out var hours) && Math.Abs(hours) < 15 ? TimeSpan.FromHours(hours) : TimeSpan.Zero) : null;
}

public enum PdfFieldKind
{
    Text,
    Check,
    Radio,
    Choice,
    Other,
}

/// <summary>Un campo de un formulario.</summary>
public sealed record PdfField(int Page, int Index, PdfFieldKind Kind, PdfBox Box, string Name, string Value, bool IsChecked, bool IsReadOnly, bool IsMultiline, ImmutableArray<string> Options);

/// <summary>Una línea de texto que se puede corregir.</summary>
/// <param name="First">Su primera letra entre las del archivo.</param>
public sealed record PdfLine(int Page, int First, int Last, string Text, PdfBox Box, double Size, string Color, PdfFont Font);

/// <summary>
/// Un PDF abierto para cambiarlo tal cual es: notas, resaltados, formularios, páginas y líneas de texto. Cada orden toma la
/// biblioteca solo mientras dura, así que se puede tener abierto y dibujar desde otro hilo. Deshacer vuelve a los bytes de
/// antes de cada cambio. Las páginas se cuentan desde 0.
/// </summary>
public sealed unsafe class PdfEditor : IDisposable
{
    private const int NoteKind = 1, HighlightKind = 9, InkKind = 15, WidgetKind = 20, LinkKind = 2, PopupKind = 16;
    private const int DrawMarks = 1;
    private const string DoneKey = "TeXSyncDone";

    /// <summary>Lo que pueden pesar juntos los pasos para deshacer.</summary>
    private const long MaxHistory = 300_000_000;

    private readonly Dictionary<int, PdfPage> _pages = [];
    private readonly List<byte[]> _undo = [];
    private readonly List<byte[]> _redo = [];
    private ReadOnlyMemory<byte> _bytes;
    private MemoryHandle _pinned;

    /// <summary>El archivo ya escrito por un cambio que no podía dejarlo para después.</summary>
    private byte[]? _written;
    private nint _document;
    private nint _form;
    private Native.FormInfo* _info;

    private PdfEditor()
    {
    }

    /// <summary>Se produce tras cada cambio, también al deshacer, con la página que cambió o <c>null</c> si pueden ser todas.</summary>
    public event Action<int?>? Changed;

    /// <summary>Los marcadores del archivo, en orden: su nivel, desde 1, su título y su página, desde 1.</summary>
    public List<(int Level, string Title, int Page)> Outline()
    {
        const int Most = 5000; // Un archivo dañado puede dar vueltas.
        var found = new List<(int, string, int)>();
        lock (PdfFile.Gate)
        {
            if (_document != 0)
            {
                Add(0, 1);
            }
        }

        return found;

        void Add(nint parent, int level)
        {
            for (var item = Native.FPDFBookmark_GetFirstChild(_document, parent); item != 0 && found.Count < Most && level <= 9; item = Native.FPDFBookmark_GetNextSibling(_document, item))
            {
                var place = Native.FPDFBookmark_GetDest(_document, item);
                if (place == 0 && Native.FPDFBookmark_GetAction(item) is not 0 and var action)
                {
                    place = Native.FPDFAction_GetDest(_document, action);
                }

                var mark = item;
                var title = Native.Text((buffer, length) => Native.FPDFBookmark_GetTitle(mark, buffer, length), Encoding.Unicode).Trim();
                var page = place == 0 ? -1 : Native.FPDFDest_GetDestPageIndex(_document, place);
                if (title.Length > 0 && page >= 0)
                {
                    found.Add((level, title, page + 1));
                }

                Add(item, level + 1);
            }
        }
    }

    /// <summary>Abre un PDF; <c>null</c> si está dañado o pide contraseña (<paramref name="locked"/>).</summary>
    public static PdfEditor? Open(ReadOnlyMemory<byte> bytes, out bool locked)
    {
        lock (PdfFile.Gate)
        {
            PdfFile.Start();
            var editor = new PdfEditor();
            if (editor.Load(bytes))
            {
                locked = false;
                return editor;
            }

            locked = Native.FPDF_GetLastError().Value == 4;
            return null;
        }
    }

    public int PageCount { get; private set; }

    /// <summary>Cuántos cambios lleva; al deshacer vuelve al de antes, así que sirve para saber si está guardado.</summary>
    public int Version { get; private set; }

    private int _lastVersion;
    private readonly Stack<int> _versionsBefore = [];
    private readonly Stack<int> _versionsAfter = [];

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>Tiene campos para llenar.</summary>
    public bool HasForm { get; private set; }

    /// <summary>Está firmado: cualquier cambio rompe la firma.</summary>
    public bool IsSigned { get; private set; }

    /// <summary>El archivo como está ahora.</summary>
    public byte[] Save()
    {
        lock (PdfFile.Gate)
        {
            return _undo.Count == 0 && Version == 0 ? _bytes.ToArray() : PdfFile.Save(_document) ?? throw new IOException("No se pudo escribir el PDF.");
        }
    }

    /// <summary>El tamaño con el que se ve una página, en puntos.</summary>
    public (double Width, double Height) SizeOf(int page)
    {
        lock (PdfFile.Gate)
        {
            Native.Size size;
            return _document != 0 && Native.FPDF_GetPageSizeByIndexF(_document, page, &size) != 0 && size is { Width: > 0, Height: > 0 } ? (size.Width, size.Height) : (612, 792);
        }
    }

    /// <summary>
    /// Dibuja sobre blanco, en unos píxeles BGRA, el trozo que empieza en (<paramref name="left"/>, <paramref name="top"/>) de una
    /// página que entera mediría <paramref name="pageWidth"/> por <paramref name="pageHeight"/>, con sus campos y, si se pide, sus marcas.
    /// </summary>
    public bool Draw(int page, byte* pixels, int width, int height, int left, int top, int pageWidth, int pageHeight, bool marks = true)
    {
        lock (PdfFile.Gate)
        {
            if (_document == 0 || Page(page) is not { } found)
            {
                return false;
            }

            new Span<byte>(pixels, checked(width * height * 4)).Fill(255);
            var target = Native.FPDFBitmap_CreateEx(width, height, 4, pixels, width * 4);
            if (target == 0)
            {
                return false;
            }

            Native.FPDF_RenderPageBitmap(target, found.Handle, -left, -top, pageWidth, pageHeight, 0, marks ? DrawMarks : 0);
            if (_form != 0)
            {
                Native.FPDF_FFLDraw(_form, target, found.Handle, -left, -top, pageWidth, pageHeight, 0, marks ? DrawMarks : 0);
            }

            Native.FPDFBitmap_Destroy(target);
            return true;
        }
    }

    // ---- Texto ----

    public ImmutableArray<PdfLetter> Letters(int page)
    {
        lock (PdfFile.Gate)
        {
            return [.. Read<PdfLetter[]>(page, (found, text) => [.. Enumerable.Range(0, Native.FPDFText_CountChars(text)).Select(i => Letter(found, text, i))]) ?? []];
        }
    }

    private static PdfLetter Letter(PdfPage page, nint text, int index)
    {
        var code = Native.FPDFText_GetUnicode(text, index);
        Native.Rect box;
        var letter = code switch
        {
            '\r' => string.Empty,
            '\n' => "\n",
            2 or 0xFFFE => "-",
            >= 0xD800 and < 0xE000 => ((char)code).ToString(),
            _ => Rune.TryCreate(code, out var rune) && !Rune.IsControl(rune) ? rune.ToString() : string.Empty,
        };
        return new PdfLetter(letter, Native.FPDFText_GetLooseCharBox(text, index, &box) != 0 ? page.FromUser(box) : default);
    }

    /// <summary>La línea de texto que hay en un punto; <c>null</c> si no hay, está girada o es de un dibujo que no se puede tocar.</summary>
    public PdfLine? LineAt(int page, double x, double y)
    {
        lock (PdfFile.Gate)
        {
            return Read(page, (found, text) =>
            {
                var count = Native.FPDFText_CountChars(text);
                var letters = Enumerable.Range(0, count).Select(i => Letter(found, text, i)).ToArray();
                var at = Array.FindIndex(letters, l => l.Text.Length > 0 && l.Text != "\n" && l.Box.Width > 0 && l.Box.Contains(x, y));
                if (at < 0)
                {
                    return null;
                }

                // Hasta el fin de línea, sin saltar a otra columna ni a otro renglón.
                var size = SizeAt(found, text, at);
                bool Follows(int left, int right) => letters[left].Text != "\n" && letters[right].Text != "\n"
                    && (letters[left].Text.Length == 0 || letters[right].Text.Length == 0 || letters[left].Box.Width == 0 || letters[right].Box.Width == 0
                        || (Math.Abs(letters[left].Box.Bottom - letters[right].Box.Bottom) < size * 0.6 && letters[right].Box.Left - letters[left].Box.Right < size * 2.5 && letters[right].Box.Left > letters[left].Box.Left - 1));
                var (first, last) = (at, at);
                while (first > 0 && Follows(first - 1, first))
                {
                    first--;
                }

                while (last < count - 1 && Follows(last, last + 1))
                {
                    last++;
                }

                while (first < at && string.IsNullOrWhiteSpace(letters[first].Text))
                {
                    first++;
                }

                while (last > at && string.IsNullOrWhiteSpace(letters[last].Text))
                {
                    last--;
                }

                if (Objects(found, text, first, last) is null)
                {
                    return null;
                }

                var line = letters[first..(last + 1)];
                var box = line.Where(l => l.Box.Width > 0).Select(l => l.Box).Aggregate((a, b) => a.Union(b));
                var glyph = found.Glyphs().FirstOrDefault(g => Math.Abs(g.Left - letters[at].Box.Left) < 1.5 && g.Baseline > letters[at].Box.Top && g.Baseline <= letters[at].Box.Bottom + 1);
                return glyph.Font is null ? null : new PdfLine(page, first, last, string.Concat(line.Select(l => l.Text)), box, glyph.Size, glyph.Color, glyph.Font);
            });
        }
    }

    private static double SizeAt(PdfPage page, nint text, int index)
    {
        Native.Rect box;
        return Native.FPDFText_GetLooseCharBox(text, index, &box) != 0 ? Math.Max(page.FromUser(box).Height, 1) : 10;
    }

    /// <summary>Los objetos de texto de unas letras seguidas, con las suyas; <c>null</c> si alguno también tiene otras o no es de la página.</summary>
    private static List<(nint Item, int First, int Last)>? Objects(PdfPage page, nint text, int first, int last)
    {
        var found = new List<(nint Item, int First, int Last)>();
        for (var i = first; i <= last; i++)
        {
            var item = Native.FPDFText_IsGenerated(text, i) == 1 ? 0 : Native.FPDFText_GetTextObject(text, i);
            if (item == 0)
            {
                continue;
            }

            if (found.Count > 0 && found[^1].Item == item)
            {
                found[^1] = found[^1] with { Last = i };
            }
            else if (found.Exists(f => f.Item == item))
            {
                return null;
            }
            else
            {
                found.Add((item, i, i));
            }
        }

        // En un formulario anidado no se pueden cambiar: solo valen los de la página.
        var own = new HashSet<nint>(Enumerable.Range(0, Native.FPDFPage_CountObjects(page.Handle)).Select(i => Native.FPDFPage_GetObject(page.Handle, i)));
        var count = Native.FPDFText_CountChars(text);
        bool Outside(int i) => i >= 0 && i < count && Native.FPDFText_IsGenerated(text, i) != 1 && found.Exists(f => f.Item == Native.FPDFText_GetTextObject(text, i)) && Native.FPDFText_GetUnicode(text, i) > ' ';
        return found.Count == 0 || !found.TrueForAll(f => own.Contains(f.Item)) || Outside(first - 1) || Outside(last + 1) ? null : found;
    }

    /// <summary>
    /// Escribe <paramref name="replacement"/> en lugar de una línea. Solo se rehacen los trozos distintos, con su misma letra si tiene
    /// todos los signos que hacen falta y, si no, con la más parecida de las que todo lector de PDF trae.
    /// </summary>
    public bool CorrectLine(PdfLine line, string replacement) => Change(() =>
    {
        ArgumentNullException.ThrowIfNull(line);
        var page = Page(line.Page);
        var text = page is null ? 0 : Native.FPDFText_LoadPage(page.Handle);
        if (page is null || text == 0)
        {
            return false;
        }

        try
        {
            if (Objects(page, text, line.First, line.Last) is not { } objects)
            {
                return false;
            }

            var letters = Enumerable.Range(line.First, line.Last - line.First + 1).Select(i => Letter(page, text, i).Text).ToArray();
            var old = string.Concat(letters);
            var same = 0;
            while (same < Math.Min(old.Length, replacement.Length) && old[same] == replacement[same])
            {
                same++;
            }

            var tail = 0;
            while (tail < Math.Min(old.Length, replacement.Length) - same && old[^(tail + 1)] == replacement[^(tail + 1)])
            {
                tail++;
            }

            // Dónde empieza cada objeto en el texto de la línea.
            var starts = new int[letters.Length + 1];
            for (var i = 0; i < letters.Length; i++)
            {
                starts[i + 1] = starts[i] + letters[i].Length;
            }

            int From(int k) => starts[objects[k].First - line.First];
            int To(int k) => starts[objects[k].Last - line.First + 1];
            var a = Math.Max(0, Enumerable.Range(0, objects.Count).LastOrDefault(k => From(k) <= Math.Max(0, same - (same == old.Length ? 1 : 0))));
            var b = Math.Max(a, Enumerable.Range(0, objects.Count).FirstOrDefault(k => To(k) >= old.Length - tail, objects.Count - 1));
            var piece = replacement[From(a)..(replacement.Length - (old.Length - To(b)))];
            var first = objects[a].Item;
            Native.Matrix matrix;
            float size;
            uint red, green, blue, alpha;
            if (Native.FPDFPageObj_GetMatrix(first, &matrix) == 0 || Native.FPDFTextObj_GetFontSize(first, &size) == 0)
            {
                return false;
            }

            _ = Native.FPDFPageObj_GetFillColor(first, &red, &green, &blue, &alpha);
            var width = Edge(objects[b].Item, right: true) - Edge(first, right: false);
            var added = (nint)0;
            if (piece.Length > 0)
            {
                var font = Native.FPDFTextObj_GetFont(first);
                var known = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < Native.FPDFText_CountChars(text); i++)
                {
                    if (Native.FPDFText_GetTextObject(text, i) is var item && item != 0 && Native.FPDFTextObj_GetFont(item) == font)
                    {
                        known.Add(Letter(page, text, i).Text);
                    }
                }

                var standard = piece.EnumerateRunes().Any(r => !known.Contains(r.ToString()) && r.Value != ' ') || (piece.Contains(' ', StringComparison.Ordinal) && !known.Contains(" "));
                added = Write(font, standard ? StandardName(line.Font) : null, piece, size, matrix, (red, green, blue, alpha));
                if (added == 0)
                {
                    return false;
                }
            }

            // Lo que sigue en la línea se corre lo que cambió el ancho.
            Native.FPDFText_ClosePage(text);
            text = 0;
            for (var k = a; k <= b; k++)
            {
                if (Native.FPDFPage_RemoveObject(page.Handle, objects[k].Item) != 0)
                {
                    Native.FPDFPageObj_Destroy(objects[k].Item);
                }
            }

            var shift = -width;
            if (added != 0)
            {
                _ = Native.FPDFPage_InsertObject(page.Handle, added);
                shift += Edge(added, right: true) - Edge(added, right: false);
            }

            foreach (var (item, _, _) in objects.Skip(b + 1))
            {
                Native.Matrix own;
                if (Native.FPDFPageObj_GetMatrix(item, &own) != 0)
                {
                    own.E += (float)shift;
                    _ = Native.FPDFPageObj_SetMatrix(item, &own);
                }
            }

            return Native.FPDFPage_GenerateContent(page.Handle) != 0;
        }
        finally
        {
            if (text != 0)
            {
                Native.FPDFText_ClosePage(text);
            }
        }
    }, line.Page);

    private static double Edge(nint item, bool right)
    {
        float left, bottom, end, top;
        return Native.FPDFPageObj_GetBounds(item, &left, &bottom, &end, &top) != 0 ? right ? end : left : 0;
    }

    private static string StandardName(PdfFont font)
    {
        var (family, slanted, plain) = font.Monospaced ? ("Courier", "Oblique", string.Empty) : font.Serif ? ("Times", "Italic", "-Roman") : ("Helvetica", "Oblique", string.Empty);
        return (font.Bold, font.Italic) switch { (true, true) => $"{family}-Bold{slanted}", (true, false) => $"{family}-Bold", (false, true) => $"{family}-{slanted}", _ => family + plain };
    }

    /// <summary>Un objeto de texto nuevo, aún sin poner; 0 si la letra no sabe escribirlo.</summary>
    private nint Write(nint font, string? standard, string text, float size, Native.Matrix matrix, (uint Red, uint Green, uint Blue, uint Alpha) color)
    {
        if (standard is not null)
        {
            font = Native.FPDFText_LoadStandardFont(_document, standard);
        }

        var item = font == 0 ? 0 : Native.FPDFPageObj_CreateTextObj(_document, font, size);
        if (item != 0 && (Native.FPDFText_SetText(item, text) == 0 || Native.FPDFPageObj_SetMatrix(item, &matrix) == 0))
        {
            Native.FPDFPageObj_Destroy(item);
            item = 0;
        }

        if (item != 0)
        {
            _ = Native.FPDFPageObj_SetFillColor(item, color.Red, color.Green, color.Blue, color.Alpha);
        }

        if (standard is not null && font != 0)
        {
            Native.FPDFFont_Close(font);
        }

        return item;
    }

    /// <summary>Escribe texto en la página, con la línea base de su primer renglón en <paramref name="y"/>. Falso si tiene signos que las letras corrientes no tienen.</summary>
    public bool AddText(int page, double x, double y, string text, double size, string color = "000000") => text.All(IsPlain) && Change(() =>
    {
        if (Page(page) is not { } found)
        {
            return false;
        }

        var rgb = uint.Parse(color, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        foreach (var (row, i) in text.ReplaceLineEndings("\n").Split('\n').Select((r, i) => (r, i)))
        {
            if (row.Length > 0)
            {
                var item = Write(0, "Helvetica", row, (float)size, Frame(found, x, y + (i * size * 1.2), 1, 1), (rgb >> 16, (rgb >> 8) & 255, rgb & 255, 255));
                if (item == 0)
                {
                    return false;
                }

                _ = Native.FPDFPage_InsertObject(found.Handle, item);
            }
        }

        return Native.FPDFPage_GenerateContent(found.Handle) != 0;
    }, page);

    /// <summary>¿La tienen las letras que todo lector trae? Son las del alfabeto latino de Windows.</summary>
    public static bool IsPlain(char c) => c is '\n' or '\r' or (>= ' ' and <= '~') or (>= '\u00A1' and <= '\u00FF') or '–' or '—' or '‘' or '’' or '“' or '”' or '•' or '…' or '€' or '™';

    /// <summary>Pone una imagen, en píxeles BGRA, en un sitio de la página.</summary>
    public bool AddPicture(int page, PdfBox box, byte[] pixels, int width, int height) => Change(() =>
    {
        var item = Page(page) is null ? 0 : Native.FPDFPageObj_NewImageObj(_document);
        if (item == 0)
        {
            return false;
        }

        var found = Page(page)!;
        fixed (byte* first = pixels)
        {
            var bitmap = Native.FPDFBitmap_CreateEx(width, height, 4, first, width * 4);
            var set = bitmap != 0 && Native.FPDFImageObj_SetBitmap(null, 0, item, bitmap) != 0;
            if (bitmap != 0)
            {
                Native.FPDFBitmap_Destroy(bitmap);
            }

            var matrix = Frame(found, box.Left, box.Bottom, box.Width, box.Height);
            if (!set || Native.FPDFPageObj_SetMatrix(item, &matrix) == 0)
            {
                Native.FPDFPageObj_Destroy(item);
                return false;
            }
        }

        _ = Native.FPDFPage_InsertObject(found.Handle, item);
        return Native.FPDFPage_GenerateContent(found.Handle) != 0;
    }, page);

    /// <summary>Lo que lleva un cuadro de lado 1 a un sitio de la página como se ve, aunque esté girada.</summary>
    private static Native.Matrix Frame(PdfPage page, double left, double bottom, double width, double height)
    {
        var (origin, right, up) = (page.ToUser(left, bottom), page.ToUser(left + 1, bottom), page.ToUser(left, bottom - 1));
        return new Native.Matrix
        {
            A = (float)((right.X - origin.X) * width),
            B = (float)((right.Y - origin.Y) * width),
            C = (float)((up.X - origin.X) * height),
            D = (float)((up.Y - origin.Y) * height),
            E = (float)origin.X,
            F = (float)origin.Y,
        };
    }

    // ---- Marcas ----

    /// <summary>Las notas, resaltados y dibujos de una página; los vínculos y los campos no cuentan.</summary>
    public ImmutableArray<PdfMark> Marks(int page)
    {
        lock (PdfFile.Gate)
        {
            return Annotations(page, (found, mark, index) => Native.FPDFAnnot_GetSubtype(mark) is var kind && kind is LinkKind or WidgetKind or PopupKind ? null : new PdfMark(
                page, index, Value(mark, "NM") is { Length: > 0 } id ? id : $"{page}:{index}",
                kind switch { NoteKind => PdfMarkKind.Note, HighlightKind => PdfMarkKind.Highlight, InkKind => PdfMarkKind.Ink, _ => PdfMarkKind.Other },
                BoxOf(found, mark), Value(mark, "Contents"), Value(mark, "T"), Value(mark, "M"), Value(mark, DoneKey) == "1"));
        }
    }

    public string? AddNote(int page, double x, double y, string text, string author)
    {
        var id = Guid.NewGuid().ToString("N");
        return Mark(page, NoteKind, new PdfBox(x, y, x + 20, y + 20), 0xFFC83D, (_, mark) => Describe(mark, id, text, author)) ? id : null;
    }

    /// <summary>Resalta unos renglones, con una nota si <paramref name="text"/> no está vacío; devuelve cuál es.</summary>
    public string? Highlight(int page, IReadOnlyList<PdfBox> rows, string color, string author, string text = "")
    {
        ArgumentNullException.ThrowIfNull(rows);
        var id = Guid.NewGuid().ToString("N");
        return rows.Count > 0 && Mark(page, HighlightKind, rows.Aggregate((a, b) => a.Union(b)), uint.Parse(color, NumberStyles.HexNumber, CultureInfo.InvariantCulture), (found, mark) =>
        {
            Describe(mark, id, text, author);
            foreach (var row in rows)
            {
                Native.Point At(double x, double y)
                {
                    var (userX, userY) = found.ToUser(x, y);
                    return new Native.Point { X = (float)userX, Y = (float)userY };
                }

                var quad = new Native.Quad { TopLeft = At(row.Left, row.Top), TopRight = At(row.Right, row.Top), BottomLeft = At(row.Left, row.Bottom), BottomRight = At(row.Right, row.Bottom) };
                _ = Native.FPDFAnnot_AppendAttachmentPoints(mark, &quad);
            }
        }) ? id : null;
    }

    /// <summary>Dibuja un trazo a mano alzada.</summary>
    public bool AddInk(int page, IReadOnlyList<(double X, double Y)> points, double width, string color, string author)
    {
        ArgumentNullException.ThrowIfNull(points);
        return points.Count > 1 && Mark(page, InkKind, new PdfBox(points.Min(p => p.X) - width, points.Min(p => p.Y) - width, points.Max(p => p.X) + width, points.Max(p => p.Y) + width), uint.Parse(color, NumberStyles.HexNumber, CultureInfo.InvariantCulture), (found, mark) =>
        {
            Describe(mark, Guid.NewGuid().ToString("N"), string.Empty, author);
            var stroke = points.Select(p => found.ToUser(p.X, p.Y)).Select(p => new Native.Point { X = (float)p.X, Y = (float)p.Y }).ToArray();
            fixed (Native.Point* first = stroke)
            {
                _ = Native.FPDFAnnot_AddInkStroke(mark, first, (nuint)stroke.Length);
            }

            _ = Native.FPDFAnnot_SetBorder(mark, 0, 0, (float)width);
        });
    }

    public bool ChangeNote(int page, string id, string text) => WithMark(page, id, (_, mark, _) =>
    {
        Put(mark, "Contents", text);
        Put(mark, "M", Now);
        return true;
    });

    public bool ResolveNote(int page, string id, bool done) => WithMark(page, id, (_, mark, _) =>
    {
        Put(mark, DoneKey, done ? "1" : "0");
        return true;
    });

    public bool RemoveMark(int page, string id) => WithMark(page, id, (found, _, index) => Native.FPDFPage_RemoveAnnot(found.Handle, index) != 0);

    private bool WithMark(int page, string id, Func<PdfPage, nint, int, bool> change) => Change(() =>
    {
        if (Page(page) is not { } found || Marks(page).FirstOrDefault(m => m.Id == id) is not { } known)
        {
            return false;
        }

        var mark = Native.FPDFPage_GetAnnot(found.Handle, known.Index);
        try
        {
            return mark != 0 && change(found, mark, known.Index);
        }
        finally
        {
            Native.FPDFPage_CloseAnnot(mark);
        }
    }, page);

    private bool Mark(int page, int kind, PdfBox box, uint color, Action<PdfPage, nint> fill) => Change(() =>
    {
        var mark = Page(page) is { } found ? Native.FPDFPage_CreateAnnot(found.Handle, kind) : 0;
        if (mark == 0)
        {
            return false;
        }

        var (left, bottom, right, top) = Page(page)!.ToUser(box);
        var rect = new Native.Rect { Left = left, Bottom = bottom, Right = right, Top = top };
        _ = Native.FPDFAnnot_SetRect(mark, &rect);
        _ = Native.FPDFAnnot_SetColor(mark, 0, color >> 16, (color >> 8) & 255, color & 255, 255);
        _ = Native.FPDFAnnot_SetFlags(mark, 4); // También al imprimir.
        fill(Page(page)!, mark);
        Native.FPDFPage_CloseAnnot(mark);
        return true;
    }, page);

    private static string Now => $"D:{DateTimeOffset.Now:yyyyMMddHHmmss}{(DateTimeOffset.Now.Offset < TimeSpan.Zero ? '-' : '+')}{DateTimeOffset.Now.Offset:hh\\'mm\\'}";

    private static void Describe(nint mark, string id, string text, string author)
    {
        Put(mark, "NM", id);
        Put(mark, "Contents", text);
        Put(mark, "T", author);
        Put(mark, "M", Now);
    }

    private static void Put(nint mark, string key, string value)
    {
        fixed (byte* name = Encoding.ASCII.GetBytes(key + '\0'))
        {
            _ = Native.FPDFAnnot_SetStringValue(mark, name, value);
        }
    }

    private static string Value(nint mark, string key)
    {
        fixed (byte* name = Encoding.ASCII.GetBytes(key + '\0'))
        {
            var pointer = name;
            return Native.Text((buffer, length) => Native.FPDFAnnot_GetStringValue(mark, pointer, buffer, length), Encoding.Unicode);
        }
    }

    private static PdfBox BoxOf(PdfPage page, nint mark)
    {
        Native.Rect rect;
        return Native.FPDFAnnot_GetRect(mark, &rect) != 0 ? page.FromUser(rect) : default;
    }

    private ImmutableArray<T> Annotations<T>(int page, Func<PdfPage, nint, int, T?> read)
        where T : class
    {
        var found = ImmutableArray.CreateBuilder<T>();
        if (Page(page) is { } open)
        {
            for (var i = 0; i < Native.FPDFPage_GetAnnotCount(open.Handle); i++)
            {
                var mark = Native.FPDFPage_GetAnnot(open.Handle, i);
                if (mark != 0)
                {
                    if (read(open, mark, i) is { } value)
                    {
                        found.Add(value);
                    }

                    Native.FPDFPage_CloseAnnot(mark);
                }
            }
        }

        return found.ToImmutable();
    }

    // ---- Formularios ----

    public ImmutableArray<PdfField> Fields(int page)
    {
        lock (PdfFile.Gate)
        {
            return !HasForm || _form == 0 ? [] : Annotations(page, (found, mark, index) =>
            {
                if (Native.FPDFAnnot_GetSubtype(mark) != WidgetKind)
                {
                    return null;
                }

                var kind = Native.FPDFAnnot_GetFormFieldType(_form, mark) switch { 2 => PdfFieldKind.Check, 3 => PdfFieldKind.Radio, 4 or 5 => PdfFieldKind.Choice, 6 => PdfFieldKind.Text, _ => PdfFieldKind.Other };
                var flags = Native.FPDFAnnot_GetFormFieldFlags(_form, mark);
                return new PdfField(page, index, kind, BoxOf(found, mark),
                    Native.Text((b, l) => Native.FPDFAnnot_GetFormFieldName(_form, mark, b, l), Encoding.Unicode), Native.Text((b, l) => Native.FPDFAnnot_GetFormFieldValue(_form, mark, b, l), Encoding.Unicode),
                    kind is PdfFieldKind.Check or PdfFieldKind.Radio && Native.FPDFAnnot_IsChecked(_form, mark) != 0, (flags & 1) != 0, kind == PdfFieldKind.Text && (flags & (1 << 12)) != 0,
                    kind == PdfFieldKind.Choice ? [.. Enumerable.Range(0, Math.Max(0, Native.FPDFAnnot_GetOptionCount(_form, mark))).Select(o => Native.Text((b, l) => Native.FPDFAnnot_GetOptionLabel(_form, mark, o, b, l), Encoding.Unicode))] : []);
            });
        }
    }

    /// <summary>Llena un campo de texto o elige una opción.</summary>
    public bool Fill(PdfField field, string value) => value != field.Value && Change(() => Set(field, value), field.Page);

    /// <summary>Marca una casilla o elige un botón; si la casilla ya estaba marcada, la desmarca.</summary>
    public bool Toggle(PdfField field) => Change(() => Press(field), field.Page);

    /// <summary>Vacía todos los campos.</summary>
    public bool ClearForm() => Change(() =>
    {
        var changed = false;
        for (var page = 0; page < PageCount; page++)
        {
            foreach (var field in Fields(page).Where(f => !f.IsReadOnly))
            {
                changed |= field switch
                {
                    { Kind: PdfFieldKind.Text, Value.Length: > 0 } => Set(field, string.Empty),
                    { Kind: PdfFieldKind.Check, IsChecked: true } => Press(field),
                    _ => false,
                };
            }
        }

        return changed;
    });

    private bool Set(PdfField field, string value)
    {
        if (_form == 0 || Page(field.Page) is not { } page)
        {
            return false;
        }

        var mark = Native.FPDFPage_GetAnnot(page.Handle, field.Index);
        var focused = mark != 0 && Native.FORM_SetFocusedAnnot(_form, mark) != 0;
        if (focused)
        {
            if (field.Kind == PdfFieldKind.Choice && field.Options.IndexOf(value) is >= 0 and var option)
            {
                _ = Native.FORM_SetIndexSelected(_form, page.Handle, option, 1);
            }
            else
            {
                _ = Native.FORM_SelectAllText(_form, page.Handle);
                Native.FORM_ReplaceSelection(_form, page.Handle, value);
            }

            _ = Native.FORM_ForceToKillFocus(_form);
        }

        Native.FPDFPage_CloseAnnot(mark);
        return focused;
    }

    private bool Press(PdfField field)
    {
        if (_form == 0 || Page(field.Page) is not { } page)
        {
            return false;
        }

        var (x, y) = page.ToUser((field.Box.Left + field.Box.Right) / 2, (field.Box.Top + field.Box.Bottom) / 2);
        _ = Native.FORM_OnLButtonDown(_form, page.Handle, 0, x, y);
        _ = Native.FORM_OnLButtonUp(_form, page.Handle, 0, x, y);
        _ = Native.FORM_ForceToKillFocus(_form);
        return true;
    }

    // ---- Páginas ----

    /// <summary>Gira una página un cuarto de vuelta a la derecha.</summary>
    public bool Rotate(int page, int turns = 1) => Change(() =>
    {
        if (Page(page) is not { } found)
        {
            return false;
        }

        Native.FPDFPage_SetRotation(found.Handle, (Native.FPDFPage_GetRotation(found.Handle) + turns) % 4);
        ClosePages();
        return true;
    });

    public bool MovePage(int page, int target) => page != target && target >= 0 && target < PageCount && Change(() =>
    {
        ClosePages();
        var moved = page;
        return Native.FPDF_MovePages(_document, &moved, new CULong(1), target) != 0;
    });

    /// <summary>Quita una página; la última no, porque un PDF sin páginas no se puede abrir.</summary>
    public bool RemovePage(int page) => PageCount > 1 && Change(() =>
    {
        ClosePages();
        Native.FPDFPage_Delete(_document, page);
        return true;
    });

    /// <summary>Una página en blanco en ese lugar, del tamaño de la de antes.</summary>
    public bool AddBlankPage(int at) => Change(() =>
    {
        var (width, height) = SizeOf(Math.Clamp(at - 1, 0, PageCount - 1));
        ClosePages();
        var page = Native.FPDFPage_New(_document, at, width, height);
        if (page == 0)
        {
            return false;
        }

        _ = Native.FPDFPage_GenerateContent(page);
        Native.FPDF_ClosePage(page);
        return true;
    });

    /// <summary>Añade las páginas de otro PDF en ese lugar; dice cuántas, o <c>null</c> si no se puede abrir.</summary>
    public int? AddPages(byte[] other, int at)
    {
        var added = 0;
        return Change(() =>
        {
            fixed (byte* first = other)
            {
                var source = Native.FPDF_LoadMemDocument64(first, (nuint)other.Length, 0);
                if (source == 0)
                {
                    return false;
                }

                ClosePages();
                added = Native.FPDF_GetPageCount(source);

                // Lo copiado sigue leyendo del otro archivo: se escribe antes de cerrarlo.
                _written = Native.FPDF_ImportPagesByIndex(_document, source, null, new CULong(0), at) != 0 ? PdfFile.Save(_document) : null;
                Unload();
                Native.FPDF_CloseDocument(source);
                return _written is not null;
            }
        }) ? added : null;
    }

    /// <summary>Un PDF aparte con algunas páginas; <c>null</c> si no se puede.</summary>
    public byte[]? Extract(IReadOnlyList<int> pages)
    {
        lock (PdfFile.Gate)
        {
            var copy = Native.FPDF_CreateNewDocument();
            try
            {
                fixed (int* first = pages.ToArray())
                {
                    return copy != 0 && Native.FPDF_ImportPagesByIndex(copy, _document, first, new CULong((uint)pages.Count), 0) != 0 ? PdfFile.Save(copy) : null;
                }
            }
            finally
            {
                Native.FPDF_CloseDocument(copy);
            }
        }
    }

    // ---- Lo que lleva dentro ----

    /// <summary>El primer archivo que el PDF lleva dentro con esa extensión; <c>null</c> si no hay.</summary>
    public (string Name, byte[] Content)? Attachment(string extension)
    {
        lock (PdfFile.Gate)
        {
            for (var i = 0; i < Native.FPDFDoc_GetAttachmentCount(_document); i++)
            {
                var file = Native.FPDFDoc_GetAttachment(_document, i);
                var name = file == 0 ? string.Empty : Native.Text((b, l) => Native.FPDFAttachment_GetName(file, b, l), Encoding.Unicode);
                CULong size;
                if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && Native.FPDFAttachment_GetFile(file, null, new CULong(0), &size) != 0)
                {
                    var content = new byte[checked((int)size.Value)];
                    fixed (byte* first = content)
                    {
                        if (Native.FPDFAttachment_GetFile(file, first, size, &size) != 0)
                        {
                            return (name, content);
                        }
                    }
                }
            }

            return null;
        }
    }

    /// <summary>Un PDF con un archivo dentro, y sin los que tuviera de esa extensión; con <paramref name="content"/> vacío, solo los quita.</summary>
    public static byte[] WithAttachment(byte[] pdf, string name, ReadOnlySpan<byte> content)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        lock (PdfFile.Gate)
        {
            PdfFile.Start();
            fixed (byte* first = pdf)
            fixed (byte* data = content)
            {
                var document = Native.FPDF_LoadMemDocument64(first, (nuint)pdf.Length, 0);
                if (document == 0)
                {
                    throw new IOException("No se pudo volver a leer el PDF.");
                }

                try
                {
                    for (var i = Native.FPDFDoc_GetAttachmentCount(document) - 1; i >= 0; i--)
                    {
                        var old = Native.FPDFDoc_GetAttachment(document, i);
                        if (Native.Text((b, l) => Native.FPDFAttachment_GetName(old, b, l), Encoding.Unicode).EndsWith(Path.GetExtension(name), StringComparison.OrdinalIgnoreCase))
                        {
                            _ = Native.FPDFDoc_DeleteAttachment(document, i);
                        }
                    }

                    if (content.Length > 0)
                    {
                        var file = Native.FPDFDoc_AddAttachment(document, name);
                        if (file == 0 || Native.FPDFAttachment_SetFile(file, document, data, new CULong((uint)content.Length)) == 0)
                        {
                            throw new IOException("No se pudo guardar el original dentro del PDF.");
                        }
                    }

                    return PdfFile.Save(document) ?? throw new IOException("No se pudo escribir el PDF.");
                }
                finally
                {
                    Native.FPDF_CloseDocument(document);
                }
            }
        }
    }

    // ---- Deshacer ----

    public void Undo() => Step(_undo, _redo, _versionsBefore, _versionsAfter);

    public void Redo() => Step(_redo, _undo, _versionsAfter, _versionsBefore);

    private void Step(List<byte[]> from, List<byte[]> to, Stack<int> before, Stack<int> after)
    {
        lock (PdfFile.Gate)
        {
            if (from.Count == 0 || PdfFile.Save(_document) is not { } now)
            {
                return;
            }

            to.Add(now);
            after.Push(Version);
            var bytes = from[^1];
            from.RemoveAt(from.Count - 1);
            Unload();
            _ = Load(bytes);
            Version = before.Pop();
        }

        Changed?.Invoke(null);
    }

    /// <summary>Un cambio que se puede deshacer. Si no sale, todo queda como estaba.</summary>
    /// <param name="page">La única página que cambia, para no volver a leer las demás.</param>
    private bool Change(Func<bool> change, int? page = null)
    {
        lock (PdfFile.Gate)
        {
            if (PdfFile.Save(_document) is not { } before)
            {
                return false;
            }

            if (!change())
            {
                Unload();
                _ = Load(before);
                return false;
            }

            _undo.Add(before);
            _versionsBefore.Push(Version);
            Version = ++_lastVersion;
            _redo.Clear();
            _versionsAfter.Clear();
            while (_undo.Count > 1 && _undo.Sum(b => (long)b.Length) > MaxHistory)
            {
                _undo.RemoveAt(0);
            }

            // Los campos y las páginas abiertas son de las páginas de antes: se vuelve a leer todo.
            if (page is null && (_written ?? PdfFile.Save(_document)) is { } after)
            {
                _written = null;
                Unload();
                _ = Load(after);
            }
        }

        Changed?.Invoke(page);
        return true;
    }

    // ---- El archivo abierto ----

    private PdfPage? Page(int index)
    {
        if (_pages.TryGetValue(index, out var open))
        {
            return open;
        }

        var page = index < 0 || _document == 0 ? 0 : Native.FPDF_LoadPage(_document, index);
        if (page == 0)
        {
            return null;
        }

        if (_pages.Count > 24)
        {
            ClosePages();
        }

        _pages[index] = open = new PdfPage(_document, page);
        if (_form != 0)
        {
            Native.FORM_OnAfterLoadPage(page, _form);
        }

        return open;
    }

    private void ClosePages()
    {
        foreach (var page in _pages.Values)
        {
            if (_form != 0)
            {
                Native.FORM_OnBeforeClosePage(page.Handle, _form);
            }

            page.Dispose();
        }

        _pages.Clear();
    }

    private T? Read<T>(int page, Func<PdfPage, nint, T?> read)
    {
        if (_document == 0 || Page(page) is not { } found)
        {
            return default;
        }

        var text = Native.FPDFText_LoadPage(found.Handle);
        if (text == 0)
        {
            return default;
        }

        try
        {
            return read(found, text);
        }
        finally
        {
            Native.FPDFText_ClosePage(text);
        }
    }

    private bool Load(ReadOnlyMemory<byte> bytes)
    {
        _bytes = bytes;
        _pinned = bytes.Pin();
        _document = Native.FPDF_LoadMemDocument64((byte*)_pinned.Pointer, (nuint)bytes.Length, 0);
        if (_document == 0)
        {
            _pinned.Dispose();
            return false;
        }

        PageCount = Native.FPDF_GetPageCount(_document);
        IsSigned = Native.FPDF_GetSignatureCount(_document) > 0;
        HasForm = Native.FPDF_GetFormType(_document) != 0;
        _info = (Native.FormInfo*)NativeMemory.AllocZeroed((nuint)sizeof(Native.FormInfo));
        *_info = new Native.FormInfo
        {
            Version = 1,
            Invalidate = &IgnoreArea,
            OutputSelectedRect = &IgnoreArea,
            SetCursor = &IgnoreNumber,
            SetTimer = &NoTimer,
            KillTimer = &IgnoreNumber,
            GetLocalTime = &LocalTime,
            OnChange = &Ignore,
            GetPage = &NoPage,
            GetCurrentPage = &NoCurrentPage,
            GetRotation = &NoRotation,
            ExecuteNamedAction = &IgnoreText,
            SetTextFieldFocus = &IgnoreFocus,
            DoUriAction = &IgnoreText,
            DoGoToAction = &IgnoreGoTo,
        };
        _form = Native.FPDFDOC_InitFormFillEnvironment(_document, _info);
        if (_form != 0)
        {
            Native.FPDF_SetFormFieldHighlightAlpha(_form, 0);
        }

        return true;
    }

    private void Unload()
    {
        if (_document == 0)
        {
            return;
        }

        ClosePages();
        if (_form != 0)
        {
            Native.FPDFDOC_ExitFormFillEnvironment(_form);
            _form = 0;
        }

        Native.FPDF_CloseDocument(_document);
        _document = 0;
        NativeMemory.Free(_info);
        _info = null;
        _pinned.Dispose();
    }

    public void Dispose()
    {
        lock (PdfFile.Gate)
        {
            Unload();
            _undo.Clear();
            _redo.Clear();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Ignore(Native.FormInfo* info)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void IgnoreArea(Native.FormInfo* info, nint page, double left, double top, double right, double bottom)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void IgnoreNumber(Native.FormInfo* info, int number)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NoTimer(Native.FormInfo* info, int elapse, nint callback) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static Native.SystemTime LocalTime(Native.FormInfo* info)
    {
        var now = DateTime.Now;
        return new Native.SystemTime { Year = (ushort)now.Year, Month = (ushort)now.Month, DayOfWeek = (ushort)now.DayOfWeek, Day = (ushort)now.Day, Hour = (ushort)now.Hour, Minute = (ushort)now.Minute, Second = (ushort)now.Second };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint NoPage(Native.FormInfo* info, nint document, int index) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint NoCurrentPage(Native.FormInfo* info, nint document) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NoRotation(Native.FormInfo* info, nint page) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void IgnoreText(Native.FormInfo* info, byte* text)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void IgnoreFocus(Native.FormInfo* info, char* value, uint length, int focused)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void IgnoreGoTo(Native.FormInfo* info, int page, int zoom, float* place, int length)
    {
    }
}
