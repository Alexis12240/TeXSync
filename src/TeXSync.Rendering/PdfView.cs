using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>Lo que hace el ratón sobre un PDF; sin herramienta, selecciona texto y llena campos.</summary>
public enum PdfTool
{
    None,
    Highlight,
    Note,
    Correct,
    Text,
    Picture,
    Ink,
    Check,
}

/// <summary>Una nota de un PDF, sola o sobre un resaltado.</summary>
/// <param name="Page">Su página, desde 1.</param>
/// <param name="Quote">El texto que resalta; vacío si es una nota sola.</param>
public sealed record PdfNote(string Id, int Page, string Quote, string Text, string Author, DateTimeOffset? Date, bool Done);

/// <summary>
/// Un PDF tal cual es, sin convertirlo: se lee, se busca, se copia, se llena, se marca y se corrige sobre sus páginas (ADR-0037). Solo se
/// dibujan las que se ven, y fuera del hilo de la interfaz. Las páginas se cuentan desde 1.
/// </summary>
public sealed partial class PdfView : UserControl, IDisposable
{
    private const double Gap = 24;

    /// <summary>Los puntos de un PDF en los de la pantalla, a tamaño real.</summary>
    private const double PointScale = 96.0 / 72;

    /// <summary>Con más píxeles se dibuja la página a este tamaño y, encima, solo el trozo que se ve.</summary>
    private const double MaxPixels = 12_000_000;

    private static readonly BoxShadows PaperShadow = BoxShadows.Parse("0 2 8 0 #40000000");
    private static readonly IBrush SelectionBrush = new ImmutableSolidColorBrush(Color.Parse("#4D2563EB"));
    private static readonly IBrush MatchBrush = new ImmutableSolidColorBrush(Color.Parse("#66FFD400"));
    private static readonly IBrush CurrentMatchBrush = new ImmutableSolidColorBrush(Color.Parse("#80FF8A00"));
    private static readonly IBrush FieldBrush = new ImmutableSolidColorBrush(Color.Parse("#262563EB"));
    private static readonly IPen MarkPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#2563EB")), 1.5, new ImmutableDashStyle([3, 2], 0));

    private PdfEditor _file;
    private readonly ScrollViewer _scroll;
    private readonly Sheets _sheets;
    private readonly Dictionary<int, Drawn> _pictures = [];
    private readonly Dictionary<int, ImmutableArray<PdfField>> _fields = [];
    private readonly Dictionary<int, ImmutableArray<PdfMark>> _marks = [];
    private readonly DispatcherTimer _detailTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    /// <summary>El tamaño de cada página en puntos, y dónde va con el zoom de ahora.</summary>
    private (double Width, double Height)[] _sizes = [];
    private SheetRows _rows = new([], default, Gap);
    private double _zoom = 1;
    private int _savedVersion;

    /// <summary>Cuántos cambios lleva cada página: una imagen de antes sirve mientras llega la de ahora.</summary>
    private int[] _stamps = [];
    private bool _drawing;
    private int _renewals;
    private bool _disposed;
    private int _shown = 1;

    /// <summary>El trozo que se ve de una página muy ampliada, a toda resolución.</summary>
    private (int Page, int Stamp, double Zoom, Rect Area, WriteableBitmap Bitmap)? _detail;

    private sealed record Drawn(WriteableBitmap Bitmap, int Width, int Stamp, bool Marks);

    private PdfView(PdfEditor file)
    {
        _file = file;
        _sheets = new Sheets(this);
        _scroll = new ScrollViewer { Content = _sheets, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = _scroll;
        Focusable = true;
        AutomationProperties.SetName(this, "Páginas del PDF");
        _scroll.ScrollChanged += (_, _) => ShowPages();
        _scroll.SizeChanged += (_, _) =>
        {
            Arrange();
            _sheets.InvalidateMeasure();
            if (Fits)
            {
                Dispatcher.UIThread.Post(Fit, DispatcherPriority.Loaded);
            }
        };
        _detailTimer.Tick += (_, _) =>
        {
            _detailTimer.Stop();
            DrawNext();
        };
        _file.Changed += OnFileChanged;
        _searchTimer.Tick += (_, _) => FindAll();
        ReadSizes();
        _stamps = new int[_sizes.Length];
        _sheets.PointerPressed += OnPress;
        _sheets.PointerMoved += OnMove;
        _sheets.PointerReleased += OnRelease;
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        SetTool(PdfTool.None);
    }

    /// <summary>Abre un PDF; <c>null</c> si está dañado o pide contraseña (<paramref name="locked"/>).</summary>
    public static PdfView? Open(ReadOnlyMemory<byte> bytes, out bool locked, bool readOnly = false) => PdfEditor.Open(bytes, out locked) is { } file ? new PdfView(file) { ReadOnly = readOnly } : null;

    /// <summary>Si se puede abrir. No necesita el hilo de la interfaz.</summary>
    public static bool CanOpen(ReadOnlyMemory<byte> bytes)
    {
        using var file = PdfEditor.Open(bytes, out _);
        return file?.PageCount > 0;
    }

    /// <summary>
    /// Cambia el archivo por otra versión suya sin que se note: sigue en el mismo sitio y con el mismo zoom, y cada página se ve como
    /// estaba hasta que la nueva está dibujada.
    /// </summary>
    /// <returns><c>false</c> si no se pudo leer: se queda el de antes.</returns>
    public async Task<bool> RenewAsync(ReadOnlyMemory<byte> bytes)
    {
        var turn = ++_renewals;
        var file = await Task.Run(() => PdfEditor.Open(bytes, out _));
        if (file is not null && turn != _renewals)
        {
            file.Dispose(); // Ya se pidió otra, que es más nueva.
            return true;
        }

        if (file is null || file.PageCount == 0 || _disposed)
        {
            file?.Dispose();
            return false;
        }

        CloseOverlay(save: false);
        var (old, stamps, shown) = (_file, _stamps, _shown);
        old.Changed -= OnFileChanged;
        _file = file;
        _file.Changed += OnFileChanged;
        _savedVersion = file.Version;
        old.Dispose();
        ReadSizes();
        _stamps = [.. Enumerable.Range(0, _sizes.Length).Select(i => stamps.ElementAtOrDefault(i) + 1)];
        foreach (var gone in _pictures.Keys.Where(p => p >= _sizes.Length).ToList())
        {
            _pictures.Remove(gone);
        }

        if (_detail?.Page >= _sizes.Length)
        {
            _detail = null;
        }

        _letters.Clear();
        _fields.Clear();
        _marks.Clear();
        (_anchor, _caret, _chosen) = (null, null, null);
        _shown = Math.Clamp(_shown, 1, PageCount);
        _sheets.InvalidateMeasure();
        ShowPages();
        if (_query.Length > 0)
        {
            _searchTimer.Stop();
            _searchTimer.Start();
        }

        if (shown != _shown)
        {
            ShownPageChanged?.Invoke();
        }

        return true;
    }

    /// <summary>Se produce tras cada cambio del archivo, también al deshacer.</summary>
    public event Action? Changed;

    public event Action? ZoomChanged;

    public event Action? ShownPageChanged;

    /// <summary>Hay algo que contar a quien lo usa.</summary>
    public event Action<string>? Said;

    /// <summary>Solo se mira: se puede desplazar, buscar, seleccionar y copiar, sin llenar campos ni cambiar nada.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Quien firma las notas.</summary>
    public string Author { get; set; } = string.Empty;

    public int PageCount => _sizes.Length;

    /// <summary>La página que se ve, desde 1.</summary>
    public int ShownPage => _shown;

    /// <summary>El sitio de una página, desde 1, en la vista; <c>null</c> si no existe.</summary>
    public Rect? PlaceOf(int page) => page < 1 || page > _rows.Count ? null : PageRect(page - 1).Translate(-(Vector)_scroll.Offset);

    public bool IsEdited => _file.Version != _savedVersion;

    public bool IsSigned => _file.IsSigned;

    public bool HasForm => _file.HasForm && !ReadOnly;

    public bool CanUndo => _file.CanUndo;

    public bool CanRedo => _file.CanRedo;

    public void Undo() => Step(_file.Undo);

    public void Redo() => Step(_file.Redo);

    private void Step(Action step)
    {
        CloseOverlay(save: false);
        step();
    }

    /// <summary>El archivo como está ahora, para escribirlo; lo que se esté escribiendo en un campo también va.</summary>
    public byte[] Save()
    {
        CloseOverlay(save: true);
        return _file.Save();
    }

    /// <summary>Lo escrito es lo que hay en el disco.</summary>
    public void MarkSaved() => _savedVersion = _file.Version;

    /// <summary>Hay cambios que no están en el disco, aunque no se hicieran aquí.</summary>
    public void MarkEdited() => _savedVersion = -1;

    /// <summary>El primer archivo que lleva dentro con esa extensión.</summary>
    public (string Name, byte[] Content)? Attachment(string extension) => _file.Attachment(extension);

    /// <summary>Un PDF con un archivo dentro en lugar de los que tuviera de su clase; con <paramref name="content"/> vacío, solo los quita.</summary>
    public static byte[] WithAttachment(byte[] pdf, string name, byte[] content) => PdfEditor.WithAttachment(pdf, name, content);

    /// <summary>¿Lleva notas, resaltados o dibujos?</summary>
    public bool HasMarks => Enumerable.Range(0, PageCount).Any(p => !_file.Marks(p).IsEmpty);

    /// <summary>No enseña las notas, los resaltados ni los dibujos.</summary>
    public bool HidesMarks
    {
        get;
        set
        {
            field = value;
            _chosen = null;
            ShowPages();
        }
    }

    // ---- Zoom y desplazamiento ----

    public double Zoom
    {
        get => _zoom;
        set => ZoomAround(value, new Point(_scroll.Viewport.Width / 2, _scroll.Viewport.Height / 2));
    }

    /// <summary>La página se ajusta al sitio que haya, sin pasar de su tamaño real, hasta que alguien elija un zoom.</summary>
    public bool Fits { get; private set; } = true;

    public void Fit()
    {
        if (_scroll.Viewport.Width > 0 && !_disposed)
        {
            Zoom = Math.Min(1, WidthZoom);
            Fits = true;
        }
    }

    private double WidthZoom => (_scroll.Viewport.Width - 48) / (_sizes.Max(s => s.Width) * PointScale);

    public void ZoomToWidth()
    {
        if (_scroll.Viewport.Width > 0)
        {
            Zoom = WidthZoom;
        }
    }

    public void ZoomToPage()
    {
        if (_scroll.Viewport.Width > 0)
        {
            var (width, height) = _sizes[_shown - 1];
            var page = _shown;
            Zoom = Math.Min((_scroll.Viewport.Width - 48) / (width * PointScale), (_scroll.Viewport.Height - (Gap * 2)) / (height * PointScale));
            GoToPage(page);
        }
    }

    private void ZoomAround(double zoom, Point anchor)
    {
        Fits = false;
        zoom = Math.Clamp(double.IsFinite(zoom) ? zoom : 1, DocumentView.MinZoom, DocumentView.MaxZoom);
        var ratio = zoom / _zoom;
        if (Math.Abs(ratio - 1) < 1e-9)
        {
            return;
        }

        // El hueco entre páginas no crece con ellas: se guarda qué punto de qué página está en el ancla.
        var (page, x, y) = PageAt(new Point(_scroll.Offset.X + anchor.X, _scroll.Offset.Y + anchor.Y));
        _zoom = zoom;
        Arrange();
        _sheets.InvalidateMeasure();
        _scroll.UpdateLayout();
        var rect = PageRect(page);
        _scroll.Offset = new Vector(rect.X + (x * Scale) - anchor.X, rect.Y + (y * Scale) - anchor.Y);
        ShowPages();
        ZoomChanged?.Invoke();
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Delta.Y != 0)
        {
            ZoomAround((Math.Round(Zoom * 10) + (e.Delta.Y > 0 ? 1 : -1)) / 10, e.GetPosition(_scroll));
            e.Handled = true;
        }
    }

    /// <summary>Los marcadores del archivo: nivel, título y página, los dos desde 1.</summary>
    public List<(int Level, string Title, int Page)> Outline() => _file.Outline();

    /// <summary>Pone una página arriba.</summary>
    public void GoToPage(int page)
    {
        page = Math.Clamp(page, 1, PageCount);
        _scroll.UpdateLayout();
        _scroll.Offset = new Vector(_scroll.Offset.X, PageRect(page - 1).Y - (Gap / 2));
        ShowPages();
        if (_shown != page)
        {
            // Al final del archivo no cabe arriba: aun así es la elegida.
            _shown = page;
            ShownPageChanged?.Invoke();
        }
    }

    /// <summary>Trae a la vista un sitio de una página, si no se ve.</summary>
    private void Reveal(int page, PdfBox box)
    {
        _scroll.UpdateLayout();
        var (rect, view) = (OnSheets(page, box), new Rect(new Point(_scroll.Offset.X, _scroll.Offset.Y), _scroll.Viewport));
        if (!view.Contains(rect))
        {
            _scroll.Offset = new Vector(rect.X < view.X || rect.Right > view.Right ? Math.Max(0, rect.X - 40) : view.X, Math.Max(0, rect.Y - (view.Height / 3)));
        }

        ShowPages();
    }

    // ---- Dónde va cada página ----

    private double Scale => _zoom * PointScale;

    private void ReadSizes()
    {
        _sizes = [.. Enumerable.Range(0, _file.PageCount).Select(_file.SizeOf)];
        Arrange();
    }

    private void Arrange()
    {
        var (old, top) = (_rows, _scroll.Offset.Y);
        _rows = new SheetRows([.. _sizes.Select(s => new Size(s.Width * Scale, s.Height * Scale))], _scroll.Viewport, Gap);
        if (old.Columns != _rows.Columns && old.Count == _rows.Count && _sheets.IsArrangeValid)
        {
            // Con otras hojas por fila, la primera que se veía sigue arriba.
            var held = old.RowAt(top);
            _sheets.InvalidateMeasure();
            _scroll.UpdateLayout();
            _scroll.Offset = new Vector(_scroll.Offset.X, top <= Gap ? 0 : _rows.Place(held, 0).Y + top - old.Place(held, 0).Y);
        }
    }

    private Rect PageRect(int page) => _rows.Place(page, _sheets.Bounds.Width);

    private Rect OnSheets(int page, PdfBox box)
    {
        var rect = PageRect(page);
        return new Rect(rect.X + (box.Left * Scale), rect.Y + (box.Top * Scale), Math.Max(0, box.Width * Scale), Math.Max(0, box.Height * Scale));
    }

    /// <summary>La página más cercana a un punto, y el punto en ella.</summary>
    private (int Page, double X, double Y) PageAt(Point point)
    {
        var page = _rows.Nearest(point, _sheets.Bounds.Width);
        var rect = PageRect(page);
        return (page, (point.X - rect.X) / Scale, (point.Y - rect.Y) / Scale);
    }

    private (int First, int Last) Visible() => _rows.Between(_scroll.Offset.Y, _scroll.Offset.Y + Math.Max(_scroll.Viewport.Height, 1));

    /// <summary>Al moverse, cambiar el zoom o el archivo: vuelve a dibujar y mira qué página se ve.</summary>
    private void ShowPages()
    {
        if (_disposed)
        {
            return;
        }

        var middle = _scroll.Offset.Y + (_scroll.Viewport.Height * 0.4);
        var shown = _rows.RowAt(middle) + 1;
        if (_scroll.Offset.Y <= 1)
        {
            shown = 1;
        }

        if (shown != _shown)
        {
            _shown = shown;
            ShownPageChanged?.Invoke();
        }

        _sheets.Redraw();
        DrawNext();
    }

    private void OnFileChanged(int? page)
    {
        CloseOverlay(save: false);
        if (page is { } one)
        {
            _stamps[one]++;
            _letters.Remove(one);
            _fields.Remove(one);
            _marks.Remove(one);
        }
        else
        {
            var count = _sizes.Length;
            ReadSizes();
            _stamps = [.. Enumerable.Range(0, _sizes.Length).Select(i => _stamps.ElementAtOrDefault(i) + 1)];
            _letters.Clear();
            _fields.Clear();
            _marks.Clear();
            _detail = null;
            if (count != _sizes.Length)
            {
                _pictures.Clear(); // Cada imagen es de otra página.
            }

            _shown = Math.Clamp(_shown, 1, PageCount);
        }

        (_anchor, _caret, _chosen) = (null, null, null);
        _sheets.InvalidateMeasure();
        ShowPages();
        if (_query.Length > 0)
        {
            _searchTimer.Stop();
            _searchTimer.Start();
        }

        Changed?.Invoke();
    }

    // ---- Dibujar ----

    private double Dpi => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    private int Stamp(int page) => _stamps[page];

    private (int Width, int Height) PixelsOf(int page)
    {
        var (width, height) = (_sizes[page].Width * Scale * Dpi, _sizes[page].Height * Scale * Dpi);
        var shrink = Math.Min(1, Math.Sqrt(MaxPixels / (width * height)));
        return (Math.Max(1, (int)Math.Round(width * shrink)), Math.Max(1, (int)Math.Round(height * shrink)));
    }

    /// <summary>Dibuja, de una en una y fuera del hilo de la interfaz, las páginas que se ven y aún no están.</summary>
    private async void DrawNext()
    {
        if (_drawing || _disposed || !this.IsAttachedToVisualTree())
        {
            return;
        }

        _drawing = true;
        try
        {
            while (!_disposed)
            {
                var (first, last) = Visible();
                foreach (var far in _pictures.Keys.Where(p => p < first - 3 || p > last + 3).ToList())
                {
                    _pictures.Remove(far);
                }

                // Las que se ven y, después, la de abajo y la de arriba, que son las siguientes que se verán.
                var next = Enumerable.Range(first, last - first + 1).Concat([last + 1, first - 1]).FirstOrDefault(p => p >= 0 && p < PageCount && !IsDrawn(p), -1);
                if (next < 0)
                {
                    break;
                }

                var (size, stamp, marks) = (PixelsOf(next), Stamp(next), !HidesMarks);
                var bitmap = await Task.Run(() => Draw(next, size.Width, size.Height, 0, 0, size.Width, size.Height, marks));
                if (next < PageCount && !_disposed && (stamp == Stamp(next) || !_pictures.ContainsKey(next)))
                {
                    _pictures[next] = new Drawn(bitmap, size.Width, stamp, marks);
                    _sheets.Redraw();
                }
            }

            await DrawDetail();
        }
        finally
        {
            _drawing = false;
        }

        bool IsDrawn(int page) => _pictures.TryGetValue(page, out var picture) && picture.Stamp == Stamp(page) && picture.Width == PixelsOf(page).Width && picture.Marks != HidesMarks;
    }

    /// <summary>De una página muy ampliada, el trozo que se ve, cuando se deja de mover.</summary>
    private async Task DrawDetail()
    {
        var page = _shown - 1;
        var full = new Size(_sizes[page].Width * Scale * Dpi, _sizes[page].Height * Scale * Dpi);
        if (full.Width * full.Height <= MaxPixels)
        {
            _detail = null;
            return;
        }

        var rect = PageRect(page);
        var area = new Rect(new Point(_scroll.Offset.X, _scroll.Offset.Y), _scroll.Viewport).Intersect(rect).Translate(-rect.Position);
        if (area.Width < 1 || area.Height < 1 || (_detail is { } known && known.Page == page && known.Stamp == Stamp(page) && Math.Abs(known.Zoom - _zoom) < 1e-9 && known.Area.Contains(area)))
        {
            return;
        }

        if (!_detailTimer.IsEnabled && _wantedArea != area)
        {
            _wantedArea = area;
            _detailTimer.Start();
            return;
        }

        var (stamp, zoom, marks) = (Stamp(page), _zoom, !HidesMarks);
        var (left, top) = ((int)(area.X * Dpi), (int)(area.Y * Dpi));
        var (width, height) = (Math.Max(1, (int)Math.Ceiling(area.Width * Dpi)), Math.Max(1, (int)Math.Ceiling(area.Height * Dpi)));
        var scale = Dpi;
        var bitmap = await Task.Run(() => Draw(page, width, height, left, top, (int)Math.Round(full.Width), (int)Math.Round(full.Height), marks));
        if (page >= PageCount || stamp != Stamp(page))
        {
            return; // Cambió mientras: ya se dibuja otra vez.
        }

        _detail = (page, stamp, zoom, new Rect(left / scale, top / scale, width / scale, height / scale), bitmap);
        _sheets.Redraw();
    }

    private Rect _wantedArea;

    private unsafe WriteableBitmap Draw(int page, int width, int height, int left, int top, int pageWidth, int pageHeight, bool marks)
    {
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var pixels = bitmap.Lock();
        if (pixels.RowBytes == width * 4)
        {
            _file.Draw(page, (byte*)pixels.Address, width, height, left, top, pageWidth, pageHeight, marks);
        }

        return bitmap;
    }

    /// <summary>Una página en pequeño, para la lista de páginas; se dibuja fuera del hilo de la interfaz.</summary>
    public async Task<Bitmap> ThumbnailAsync(int page, double width)
    {
        var (own, pixels) = (_sizes[Math.Clamp(page, 1, PageCount) - 1], (int)Math.Max(1, width * Dpi));
        var height = Math.Max(1, (int)(pixels * own.Height / own.Width));
        return await Task.Run(() => Draw(page - 1, pixels, height, 0, 0, pixels, height, marks: true));
    }

    /// <summary>Sus páginas para la vista previa de la impresión y para varias por hoja, a 150 puntos por pulgada; cada una se dibuja cuando hace falta.</summary>
    internal ImmutableArray<LaidOutPage> AsPages() =>
    [
        .. _sizes.Select((size, page) =>
        {
            var paper = new Rect(0, 0, size.Width * PointScale, size.Height * PointScale);
            var (width, height) = ((int)(size.Width * 150 / 72), (int)(size.Height * 150 / 72));
            return new LaidOutPage(paper.Size, paper, [new PagePicture(new Lazy<Bitmap>(() => Draw(page, width, height, 0, 0, width, height, marks: true)), paper)]);
        }),
    ];

    private sealed record PagePicture(Lazy<Bitmap> Picture, Rect Box) : Primitive
    {
        public override Rect Bounds => Box;

        public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

        public override void Draw(DrawingContext context)
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            {
                context.DrawImage(Picture.Value, new Rect(Picture.Value.Size), Box);
            }
        }
    }

    /// <summary>Cuánto ha cambiado una página, para saber si su miniatura sigue valiendo.</summary>
    public int StampOf(int page) => Stamp(page - 1);

    /// <summary>El alto de una página entre su ancho.</summary>
    public double RatioOf(int page) => _sizes[page - 1].Height / _sizes[page - 1].Width;

    private ImmutableArray<PdfField> FieldsOf(int page) => _fields.TryGetValue(page, out var known) ? known : _fields[page] = _file.Fields(page);

    private ImmutableArray<PdfMark> MarksOf(int page) => HidesMarks ? [] : _marks.TryGetValue(page, out var known) ? known : _marks[page] = _file.Marks(page);

    private void DrawPages(DrawingContext context)
    {
        if (_disposed || _sizes.Length == 0)
        {
            return;
        }

        var (first, last) = Visible();
        for (var page = first; page <= last; page++)
        {
            var rect = PageRect(page);
            context.DrawRectangle(Brushes.White, null, rect, 0, 0, PaperShadow);
            if (_pictures.TryGetValue(page, out var picture))
            {
                context.DrawImage(picture.Bitmap, new Rect(picture.Bitmap.Size), rect);
            }

            if (_detail is { } detail && detail.Page == page && Math.Abs(detail.Zoom - _zoom) < 1e-9)
            {
                context.DrawImage(detail.Bitmap, new Rect(detail.Bitmap.Size), detail.Area.Translate(rect.Position));
            }

            if (HasForm)
            {
                foreach (var field in FieldsOf(page).Where(f => !f.IsReadOnly && f.Kind != PdfFieldKind.Other))
                {
                    context.FillRectangle(FieldBrush, OnSheets(page, field.Box), 2);
                }
            }

            RenderText(context, page);
            if (_chosen is { } chosen && MarksOf(page).FirstOrDefault(m => m.Id == chosen) is { } mark)
            {
                context.DrawRectangle(null, MarkPen, OnSheets(page, mark.Box).Inflate(3), 3, 3);
            }
        }

        RenderDrag(context);
    }

    public void Dispose()
    {
        _disposed = true;
        _searchTimer.Stop();
        _detailTimer.Stop();
        _file.Dispose();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowPages();
    }

    /// <summary>Las hojas, una debajo de otra, y el cuadro donde se escribe encima de ellas.</summary>
    private sealed class Sheets : Panel
    {
        private readonly PdfView _view;
        private readonly Paper _paper;

        public Sheets(PdfView view)
        {
            (_view, _paper) = (view, new Paper(view) { IsHitTestVisible = false });
            Background = Brushes.Transparent;
            Children.Add(_paper);
        }

        public void Redraw() => _paper.InvalidateVisual();

        /// <summary>El cuadro de escribir, y dónde va.</summary>
        public (Control Control, int Page, PdfBox Box)? Overlay { get; private set; }

        public void Put(Control? control, int page = 0, PdfBox box = default)
        {
            if (Overlay is { } old)
            {
                Children.Remove(old.Control);
            }

            Overlay = control is null ? null : (control, page, box);
            if (control is not null)
            {
                Children.Add(control);
            }

            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            Overlay?.Control.Measure(Size.Infinity);

            var extent = _view._rows.Extent;
            var view = _view._scroll.Viewport;
            return new Size(Math.Max(extent.Width + 48, view.Width), Math.Max(extent.Height, view.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _paper.Arrange(new Rect(finalSize));
            if (Overlay is { } overlay)
            {
                var rect = _view._sizes.Length == 0 ? default : _view.OnSheets(overlay.Page, overlay.Box);
                overlay.Control.Arrange(new Rect(rect.Position, new Size(Math.Max(rect.Width, overlay.Control.DesiredSize.Width), Math.Max(rect.Height, overlay.Control.DesiredSize.Height))));
            }

            return finalSize;
        }
    }

    private sealed class Paper(PdfView view) : Control
    {
        public override void Render(DrawingContext context) => view.DrawPages(context);
    }
}
