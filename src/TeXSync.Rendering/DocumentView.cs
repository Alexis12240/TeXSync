using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Muestra un documento como páginas de papel a tamaño real y permite editarlo sobre ellas: cursor, selección
/// con ratón y teclado, escritura, deshacer y rehacer, formato rápido y mover o redimensionar imágenes. Solo se
/// crean los controles de las páginas visibles, así que un documento de mil páginas se desplaza con fluidez.
/// </summary>
public sealed partial class DocumentView : UserControl
{
    private static readonly BoxShadows PaperShadow = BoxShadows.Parse("0 2 8 0 #40000000");

    /// <summary>Límites del zoom, como en Word: del 10 % al 500 %.</summary>
    public const double MinZoom = 0.1;

    public const double MaxZoom = 5;

    private readonly ItemsControl _pages;
    private readonly ScrollViewer _scroll;
    private readonly Ruler _ruler;
    private readonly ObservableCollection<PageSlot> _slots = [];
    private ScaleTransform _scale = new(1, 1);
    private readonly DispatcherTimer _blink;
    private DocumentEditor? _editor;
    private readonly DocumentInputClient _input;
    private bool _caretOn = true;
    private bool _pressed;
    private string _preedit = string.Empty;

    public DocumentView()
    {
        _pages = new ItemsControl
        {
            ItemsSource = _slots,
            ItemsPanel = new FuncTemplate<Panel?>(() => new SheetsPanel(this)),
            // Al reciclar contenedores durante el desplazamiento, Avalonia construye la plantilla con null.
            ItemTemplate = new FuncDataTemplate<PageSlot?>((slot, _) => slot is null ? null : new Avalonia.Controls.Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                BoxShadow = PaperShadow,
                Child = new LayoutTransformControl { LayoutTransform = _scale, Child = new PageView(this, slot) },
            }),
        };
        Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xEC));
        _scroll = new ScrollViewer { Content = _pages, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        _ruler = new Ruler(this) { IsVisible = false };
        DockPanel.SetDock(_ruler, Dock.Top);
        Content = new DockPanel { Children = { _ruler, _scroll } };
        _scroll.ScrollChanged += (_, e) =>
        {
            _ruler.InvalidateVisual();
            OnScrolled(e);
            Scrolled?.Invoke(this, EventArgs.Empty);
        };
        BuildOneSlide();
        LayoutUpdated += (_, _) => _ruler.InvalidateVisual();
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);

        // Sin arrancar: el constructor que recibe qué hacer lo pone en marcha ya, y una vista sin foco parpadearía siempre.
        _blink = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(530) };
        _blink.Tick += (_, _) =>
        {
            _caretOn = !_caretOn;
            InvalidateCaretPage();
        };

        // El método de entrada del sistema (IME) pide su cliente cuando la vista recibe el foco.
        _input = new DocumentInputClient(this);
        AddHandler(TextInputMethodClientRequestedEvent, (_, e) => e.Client = _input);

        AddHandler(PointerPressedEvent, OnPress, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnMove, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnRelease, RoutingStrategies.Bubble, handledEventsToo: true);

        // Ctrl + rueda acerca o aleja, como en Word; se atrapa antes de que el desplazamiento la consuma.
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
    }

    /// <summary>Escala de las páginas: 1 es tamaño real. Se limita a <see cref="MinZoom"/>–<see cref="MaxZoom"/>.</summary>
    public double Zoom
    {
        get => _scale.ScaleX;
        set => ZoomAround(value, new Point(_scroll.Viewport.Width / 2, _scroll.Viewport.Height / 2));
    }

    /// <summary>Se produce al cambiar el zoom.</summary>
    public event EventHandler? ZoomChanged;

    /// <summary>Ajusta el zoom para que la página más ancha ocupe el ancho de la ventana.</summary>
    public void ZoomToWidth()
    {
        if (_slots.Count > 0)
        {
            // Desde arriba: lo que se lee sigue en su sitio, aunque la hoja crezca mucho.
            ZoomAround((_scroll.Viewport.Width - 32) / _slots.Max(s => s.Page.Size.Width), new Point(_scroll.Viewport.Width / 2, 0));
        }
    }

    /// <summary>Ajusta el zoom para que la página del cursor se vea entera.</summary>
    public void ZoomToPage()
    {
        if (_slots.Count == 0)
        {
            return;
        }

        var page = _slots[Math.Clamp(CaretPage - 1, 0, _slots.Count - 1)];
        Zoom = Math.Min((_scroll.Viewport.Width - 32) / page.Page.Size.Width, (_scroll.Viewport.Height - 48) / page.Page.Size.Height);
        _pages.ScrollIntoView(page.Index);
    }

    /// <summary>Cambia el zoom dejando fijo el punto <paramref name="anchor"/> de la ventana (en sus coordenadas).</summary>
    private void ZoomAround(double zoom, Point anchor)
    {
        zoom = Math.Clamp(double.IsFinite(zoom) ? zoom : 1, MinZoom, MaxZoom);
        var ratio = zoom / _scale.ScaleX;
        if (Math.Abs(ratio - 1) < 1e-9)
        {
            return;
        }

        // El hueco entre hojas no crece con ellas, y con el zoom cambian de fila: se guarda qué punto de qué hoja está en el ancla.
        var offset = _scroll.Offset;
        var held = _rows.Count > 0 ? _rows.Nearest(new Point(offset.X + anchor.X, offset.Y + anchor.Y), PanelWidth) : -1;
        var before = held < 0 ? default : _rows.Place(held, PanelWidth);

        // Una transformación nueva para todas las hojas: las que se creen después ya nacen con ella.
        _scale = new ScaleTransform(zoom, zoom);
        foreach (var container in _pages.GetRealizedContainers())
        {
            if (container is ContentPresenter { Child: Avalonia.Controls.Border { Child: LayoutTransformControl holder } })
            {
                holder.LayoutTransform = _scale;
            }
        }

        PlaceSheets();
        _scroll.UpdateLayout();
        if (held >= 0 && _slideHeight == 0)
        {
            var after = _rows.Place(held, PanelWidth);
            _scroll.Offset = new Vector(
                after.X + ((offset.X + anchor.X - before.X) * ratio) - anchor.X,
                after.Y + ((offset.Y + anchor.Y - before.Y) * ratio) - anchor.Y);
        }

        _ruler.InvalidateVisual();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0)
        {
            e.Handled = WheelSlide(e);
            return;
        }

        // Pasos de 10 puntos, como Word, redondeados para que la escala no acumule decimales.
        var step = Math.Round(Zoom * 10) + (e.Delta.Y > 0 ? 1 : -1);
        ZoomAround(step / 10, e.GetPosition(_scroll));
        e.Handled = true;
    }

    /// <summary>Documento mostrado. Al asignarlo se vuelve a paginar y se reinicia el historial.</summary>
    public Document? Document
    {
        get => _editor?.Whole;
        set => Show(value is null ? null : new ReadyDocument(value));
    }

    /// <summary>Muestra también aquí el documento de otra vista, sin volver a maquetarlo ni a leer sus imágenes, ni ahora ni con cada cambio.</summary>
    public void Mirror(DocumentView other) => Show(other._editor is { } twin ? new ReadyDocument(twin.Whole, twin) : null);

    /// <summary>Muestra un documento ya paginado: con uno largo, la ventana no se queda parada mientras se maqueta.</summary>
    public void Show(ReadyDocument? ready)
    {
        if (_editor is not null)
        {
            _editor.DocumentChanged -= OnDocumentChanged;
            _editor.SelectionChanged -= OnSelectionChanged;
        }

        _editor = ready?.Take(ReadOnly);
        if (_editor is not null)
        {
            _editor.LanguageOf = LanguageOf;
            _editor.FindMisspellings = _findMisspellings;
            _editor.Author = _author;
            _editor.Corrections = Corrections;
            _editor.DocumentChanged += OnDocumentChanged;
            _editor.SelectionChanged += OnSelectionChanged;
        }

        _slots.Clear();
        FollowCaret();
        SyncPages();
        RestartBlink();
    }

    /// <summary>Solo se mira: se puede desplazar, seleccionar y copiar, sin cursor ni cambios.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Las páginas como salen al imprimir o en el PDF: sin marcadores vacíos, comentarios, cambios ni avisos.</summary>
    public bool AsPrinted
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                InvalidatePages();
            }
        }
    }

    /// <summary>
    /// Muestra <paramref name="document"/>, otra versión del que hay, sin perder el sitio, el cursor ni el historial; solo se
    /// vuelve a maquetar lo que cambió.
    /// </summary>
    public void Update(Document document)
    {
        if (_editor is null)
        {
            Document = document;
            return;
        }

        _editor.Replace(document);
    }

    /// <summary>Lo mismo con una versión ya maquetada: la ventana no se queda parada mientras se maqueta.</summary>
    public void Update(ReadyDocument ready)
    {
        ArgumentNullException.ThrowIfNull(ready);
        if (_editor is null)
        {
            Show(ready);
            return;
        }

        _editor.Replace(ready.Take(ReadOnly));
    }

    /// <summary>Muestra el mismo documento con algo que ya se puede ver: no cuenta como un cambio.</summary>
    public void Refresh(Document document) => _editor?.Refresh(document);

    /// <summary>Página del cursor, empezando en 1; 0 sin documento.</summary>
    public int CaretPage => _editor switch
    {
        null => 0,
        { HasSlides: true } slides => slides.CurrentSlide + 1,
        _ => _editor.CaretBox() is (var page, _) ? page + 1 : 0,
    };

    /// <summary>Lleva el cursor a una diapositiva, desde 0, y la muestra.</summary>
    public void GoToSlide(int slide) => ChangeSlides(e => e.GoToSlide(slide));

    /// <summary>Oculta al presentar la diapositiva del cursor, o la vuelve a mostrar.</summary>
    public void HideSlide(bool hidden) => ChangeSlides(e => e.HideSlide(hidden));

    /// <summary>Cambia las notas del orador de una diapositiva, desde 0.</summary>
    public void SetNotes(int slide, string notes) => _editor?.SetNotes(slide, notes);

    /// <summary>El documento es una presentación con diapositivas de PowerPoint.</summary>
    public bool HasSlides => _editor?.HasSlides ?? false;

    /// <summary>Añade una diapositiva tras la del cursor, con la maqueta dada o la que le toca.</summary>
    public void AddSlide(SlideLayout? layout = null) => ChangeSlides(e => e.AddSlide(layout));

    public void DuplicateSlide() => ChangeSlides(e => e.DuplicateSlide());

    public void RemoveSlide() => ChangeSlides(e => e.RemoveSlide());

    /// <summary>Mueve la diapositiva del cursor hacia el principio (-1) o hacia el final (1).</summary>
    public void MoveSlide(int direction) => ChangeSlides(e => e.MoveSlide(direction));

    private void ChangeSlides(Action<DocumentEditor> change)
    {
        if (_editor is { } editor)
        {
            change(editor);
            RevealCaret();
        }
    }

    /// <summary>Número de páginas del documento mostrado.</summary>
    public int PageCount => _editor?.Pages.Length ?? 0;

    public bool CanUndo => _editor?.CanUndo ?? false;

    public bool CanRedo => _editor?.CanRedo ?? false;

    /// <summary>Se produce tras cada edición (escribir, borrar, deshacer, mover una imagen...).</summary>
    public event EventHandler? DocumentChanged;

    public void Undo() => _editor?.Undo();

    /// <summary>Imagen o forma seleccionada; <c>null</c> si no hay ninguna.</summary>
    public Model.Inline? CurrentDrawing => _editor?.CurrentDrawing;

    /// <summary>Colocación de la imagen o forma seleccionada; <c>null</c> si va en línea o no hay ninguna.</summary>
    public Model.FloatingPlacement? CurrentPlacement => _editor?.CurrentPlacement;

    /// <summary>Ajuste del texto de la imagen o forma seleccionada; <c>null</c> la pone en línea con el texto.</summary>
    public void WrapDrawing(Model.TextWrap? wrap) => _editor?.WrapDrawing(wrap);

    /// <summary>¿Hay una sola imagen elegida, que puede llevar marco?</summary>
    public bool CanFrame => _editor?.CanFrame ?? false;

    /// <summary>¿Se puede recortar la imagen elegida? Un dibujo hecho con código de LaTeX, no.</summary>
    public bool CanCrop => _editor?.CanCrop ?? false;

    /// <summary>¿Se están arrastrando los bordes de una imagen para recortarla?</summary>
    public bool IsCropping => _editor?.IsCropping ?? false;

    /// <summary>¿La imagen elegida tiene partes recortadas?</summary>
    public bool IsCropped => _editor?.IsCropped ?? false;

    /// <summary>Empieza a recortar la imagen elegida o, si ya se estaba, acaba.</summary>
    public void ToggleCrop()
    {
        if (_editor?.EndCrop() == false)
        {
            _editor.StartCrop();
        }

        Focus();
    }

    /// <summary>Muestra entera la imagen elegida.</summary>
    public void ClearCrop() => _editor?.ClearCrop();

    /// <summary>El marco de la imagen elegida.</summary>
    public PictureFrame CurrentFrame => _editor?.CurrentFrame ?? PictureFrame.None;

    /// <summary>Pone o quita el marco de las imágenes elegidas.</summary>
    public void SetFrame(PictureFrame frame) => _editor?.SetFrame(frame);

    /// <summary>Pone en el cursor páginas de un PDF, cada una en su PDF y con su leyenda; falso si alguna no se puede leer.</summary>
    public bool InsertPages(IReadOnlyList<(byte[] Pdf, string? Caption)> pages, PictureFrame frame)
    {
        var inserted = _editor?.InsertPages(pages, frame) ?? false;
        RevealCaret();
        Focus();
        return inserted;
    }

    /// <summary>Hay varias formas flotantes seleccionadas (con Mayús y clic) que se pueden agrupar.</summary>
    public bool CanGroup => _editor?.CanGroup ?? false;

    /// <summary>La forma seleccionada es un grupo que se puede desagrupar.</summary>
    public bool CanUngroup => _editor?.CanUngroup ?? false;

    public void Group() => _editor?.Group();

    public void Ungroup() => _editor?.Ungroup();

    /// <summary>Trae adelante o envía atrás la imagen o forma flotante seleccionada.</summary>
    public void Arrange(Arrangement arrangement) => _editor?.Arrange(arrangement);

    public void Redo() => _editor?.Redo();

    /// <summary>El cursor está en una tabla: se muestran las pestañas Diseño de tabla y Disposición.</summary>
    public bool InTable => _editor?.InTable ?? false;

    /// <summary>Hay varias celdas seleccionadas que se pueden combinar.</summary>
    public bool CanMergeCells => _editor?.CanMergeCells ?? false;

    public void InsertTable(int rows, int columns) => _editor?.InsertTable(rows, columns);

    public void InsertRows(bool below) => _editor?.InsertRows(below);

    public void InsertColumns(bool right) => _editor?.InsertColumns(right);

    public void DeleteRows() => _editor?.DeleteRows();

    public void DeleteColumns() => _editor?.DeleteColumns();

    public void DeleteTable() => _editor?.DeleteTable();

    public void MergeCells() => _editor?.MergeCells();

    public void SplitCell(int columns, int rows) => _editor?.SplitCell(columns, rows);

    public void AlignCells(CellAlignment vertical, ParagraphAlignment horizontal) => _editor?.AlignCells(vertical, horizontal);

    public void ShadeCells(string? color) => _editor?.ShadeCells(color);

    /// <summary>La tabla del cursor repite su primera fila en cada página.</summary>
    public bool HeaderRowsRepeated => _editor?.HeaderRowsRepeated ?? false;

    public void ToggleHeaderRows() => _editor?.ToggleHeaderRows();

    /// <summary>Columnas por las que se puede ordenar la tabla del cursor (vacío si no se puede).</summary>
    public IReadOnlyList<string> SortColumns => _editor?.SortColumns ?? [];

    public void SortTable(int column, bool descending, bool header) => _editor?.SortTable(column, descending, header, System.Globalization.CultureInfo.CurrentCulture);

    public string? FormulaPreview(TableFunction function, TableDirection direction, string? picture) =>
        _editor?.FormulaPreview(function, direction, picture, System.Globalization.CultureInfo.CurrentCulture);

    public void InsertFormula(TableFunction function, TableDirection direction, string? picture) =>
        _editor?.InsertFormula(function, direction, picture, System.Globalization.CultureInfo.CurrentCulture);

    public void SetCellBorders(BorderPreset preset) => _editor?.SetCellBorders(preset);

    public void DistributeColumns() => _editor?.DistributeColumns();

    public void DistributeRows() => _editor?.DistributeRows();

    public void FitColumnsToContent() => _editor?.FitColumnsToContent();

    public void FitColumnsToPage() => _editor?.FitColumnsToPage();

    /// <summary>Bordes de los párrafos seleccionados.</summary>
    public void SetParagraphBorders(BorderPreset preset) => _editor?.SetParagraphBorders(preset);

    /// <summary>Sombreado de los párrafos seleccionados; <c>null</c> lo quita.</summary>
    public void SetParagraphShading(string? color) => _editor?.SetParagraphShading(color);

    /// <summary>Da a la tabla del cursor un diseño de la galería de estilos de tabla.</summary>
    public void ApplyTableDesign(TableDesign design, TableLook look) => _editor?.ApplyTableDesign(design, look);

    public void SelectTable() => _editor?.SelectTable();

    /// <summary>Se está editando un encabezado o pie: se muestra su pestaña en la cinta.</summary>
    public bool InHeaderFooter => _editor?.InHeaderFooter ?? false;

    /// <summary>Lo que se edita es un pie de página.</summary>
    public bool InFooter => _editor?.InFooter ?? false;

    public bool DifferentFirstPage => _editor?.DifferentFirstPage ?? false;

    public bool DifferentOddAndEven => _editor?.DifferentOddAndEven ?? false;

    /// <summary>Entra en el encabezado o pie de la página del cursor (lo crea si no hay), como Insertar › Encabezado.</summary>
    public void EditHeaderFooter(bool footer)
    {
        if (_editor is { } editor)
        {
            editor.EditHeaderFooter(Math.Max(CaretPage - 1, 0), footer);
            RevealCaret();
        }
    }

    public void CloseHeaderFooter() => _editor?.CloseHeaderFooter();

    /// <summary>Hay un encabezado (o pie) que quitar en la página del cursor.</summary>
    public bool HasHeaderFooter(bool footer) => _editor?.HasHeaderFooter(footer) ?? false;

    /// <summary>Quita el encabezado o el pie de la página del cursor.</summary>
    public void RemoveHeaderFooter(bool footer) => _editor?.RemoveHeaderFooter(footer);

    /// <summary>El encabezado o pie en edición no es de la primera sección, así que puede vincularse al anterior.</summary>
    public bool CanLinkToPrevious => _editor?.CanLinkToPrevious ?? false;

    public bool LinkedToPrevious => _editor?.LinkedToPrevious ?? false;

    public void SetLinkedToPrevious(bool linked) => _editor?.SetLinkedToPrevious(linked);

    /// <summary>Formato de los números de página de la sección del cursor.</summary>
    public void SetPageNumbering(PageNumbering numbering) => _editor?.SetPageNumbering(numbering);

    /// <summary>Número de página arriba o abajo de la página del cursor, con la alineación dada.</summary>
    public void AddPageNumber(bool footer, ParagraphAlignment alignment)
    {
        _editor?.AddPageNumber(footer, alignment);
        RevealCaret();
    }

    public void SetDifferentFirstPage(bool on) => _editor?.SetDifferentFirstPage(on);

    public void SetDifferentOddAndEven(bool on) => _editor?.SetDifferentOddAndEven(on);

    /// <summary>Número de página en el cursor (un campo que se actualiza en cada página).</summary>
    public void InsertPageNumber() => _editor?.InsertPageNumber();

    /// <summary>Texto seleccionado; vacío si no hay selección.</summary>
    public string SelectedText() => _editor?.SelectedText() ?? string.Empty;

    /// <summary>Número de coincidencias de la búsqueda activa.</summary>
    public int MatchCount => _editor?.Matches.Length ?? 0;

    /// <summary>Coincidencia seleccionada (desde 0); -1 si la selección no es una.</summary>
    public int CurrentMatch => _editor?.CurrentMatch ?? -1;

    /// <summary>Empieza, cambia o (con <c>null</c>) quita la búsqueda: se resaltan sus coincidencias.</summary>
    public void SetSearch(string? query, SearchOptions options) => _editor?.SetSearch(query, options);

    /// <summary>Selecciona la coincidencia siguiente o la anterior y la muestra.</summary>
    public bool FindNext(bool backward = false)
    {
        var found = _editor?.FindNext(backward) ?? false;
        if (found)
        {
            RevealCaret();
        }

        return found;
    }

    /// <summary>Selecciona la coincidencia <paramref name="index"/> y la muestra.</summary>
    public void SelectMatch(int index)
    {
        if (_editor?.SelectMatch(index) == true)
        {
            RevealCaret();
        }
    }

    /// <summary>
    /// Fragmentos de texto de las coincidencias (lo de antes, la coincidencia y lo de después), para la lista de
    /// resultados; como mucho <paramref name="limit"/>.
    /// </summary>
    public IReadOnlyList<(string Before, string Match, string After)> MatchSnippets(int limit)
    {
        if (_editor is not { } editor)
        {
            return [];
        }

        var document = editor.Document;
        return [.. editor.Matches.Take(limit).Select(m =>
        {
            var text = document.ParagraphAt(m.From.Paragraph).PlainText;
            var start = Math.Max(0, m.From.Offset - 30);
            var end = Math.Min(text.Length, m.To.Offset + 50);
            static string Clean(string s) => s.Replace('	', ' ').Replace('', ' ');
            return ((start > 0 ? "…" : string.Empty) + Clean(text[start..m.From.Offset]), Clean(text[m.From.Offset..m.To.Offset]), Clean(text[m.To.Offset..end]) + (end < text.Length ? "…" : string.Empty));
        })];
    }

    /// <summary>Reemplaza la coincidencia seleccionada y pasa a la siguiente.</summary>
    public bool ReplaceCurrent(string replacement)
    {
        var replaced = _editor?.ReplaceCurrent(replacement) ?? false;
        RevealCaret();
        return replaced;
    }

    /// <summary>Reemplaza todas las coincidencias en un solo paso; devuelve cuántas.</summary>
    public int ReplaceAll(string replacement) => _editor?.ReplaceAll(replacement) ?? 0;

    /// <summary>
    /// Inserta en el cursor la imagen de un archivo (PNG, JPEG, GIF, BMP, TIFF o SVG). Devuelve <c>false</c> si no
    /// hay documento o el archivo no es una imagen legible.
    /// </summary>
    public bool InsertImage(byte[] bytes, string fileName)
    {
        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        var contentType = extension switch
        {
            "jpg" or "jpeg" => "image/jpeg",
            "gif" => "image/gif",
            "bmp" => "image/bmp",
            "tif" or "tiff" => "image/tiff",
            "svg" => "image/svg+xml",
            _ => "image/png",
        };
        var inserted = _editor?.InsertImage(bytes, contentType, extension.Length == 0 ? "png" : extension) ?? false;
        Focus();
        return inserted;
    }

    /// <summary>
    /// Pide el LaTeX de una ecuación (la app abre su diálogo): recibe el actual y devuelve el nuevo, o <c>null</c>
    /// si se cancela. Lo usan Insertar → Ecuación y el doble clic sobre una ecuación.
    /// </summary>
    public Func<string, Task<string?>>? EditEquation { get; set; }

    /// <summary>Pide una ecuación nueva y la inserta en el cursor.</summary>
    /// <summary>Pone, cambia o quita (<c>null</c>) la letra capital del párrafo del cursor.</summary>
    public void SetDropCap(DropCap? drop) => _editor?.SetDropCap(drop);

    /// <summary>Inserta una forma o un cuadro de texto flotante en el cursor y la deja seleccionada.</summary>
    /// <summary>
    /// Forma que se dibuja con el siguiente arrastre sobre una página (Insertar › Formas); <c>null</c> si no se dibuja.
    /// Esc la cancela.
    /// </summary>
    public Shape? ShapeToDraw
    {
        get => _shapeToDraw;
        set
        {
            _shapeToDraw = value;
            _sketch = null;
            Cursor = new Cursor(value is null ? StandardCursorType.Ibeam : StandardCursorType.Cross);
            InvalidatePages();
        }
    }

    private Shape? _shapeToDraw;

    /// <summary>La forma que se está dibujando: su página, de dónde se empezó a arrastrar y por dónde va.</summary>
    private (int Page, Point From, Point To)? _sketch;

    /// <summary>Caja de la forma que se está dibujando en la página <paramref name="page"/>, o <c>null</c>.</summary>
    internal Rect? SketchOn(int page) => _sketch is { } sketch && sketch.Page == page ? new Rect(sketch.From, sketch.To).Normalize() : null;

    private void InvalidatePages()
    {
        foreach (var container in _pages.GetRealizedContainers())
        {
            if (container is ContentPresenter { Child: Avalonia.Controls.Border { Child: LayoutTransformControl { Child: PageView view } } })
            {
                view.InvalidateVisual();
            }
        }
    }

    public void InsertShape(Shape shape)
    {
        _editor?.InsertShape(shape);
        InvalidateVisual();
        Focus();
    }

    /// <summary>Edita los datos de un gráfico: devuelve el gráfico cambiado o <c>null</c> si se cancela.</summary>
    public Func<Chart, Task<Chart?>>? EditChart { get; set; }

    /// <summary>Datos del gráfico seleccionado, o <c>null</c>.</summary>
    public Chart? CurrentChart => _editor?.CurrentChart;

    /// <summary>Inserta un gráfico y abre sus datos para cambiarlos, como Word.</summary>
    public async Task InsertChartAsync(Chart chart)
    {
        ArgumentNullException.ThrowIfNull(chart);
        InsertShape(Editing.NewChart(chart.Kind) with { Chart = chart });
        await EditChartAsync();
    }

    /// <summary>Inserta un SmartArt y abre sus elementos para escribirlos, como el panel de texto de Word.</summary>
    public async Task InsertSmartArtAsync(Shape smartArt)
    {
        InsertShape(smartArt);
        await EditDiagramTextAsync();
    }

    /// <summary>Cambia el gráfico seleccionado, por ejemplo a otro tipo con los mismos datos.</summary>
    public void SetChart(Chart chart)
    {
        _editor?.SetChart(chart);
        InvalidateVisual();
    }

    /// <summary>Abre los datos del gráfico seleccionado para cambiarlos.</summary>
    public async Task EditChartAsync()
    {
        if (_editor?.CurrentChart is { } chart && EditChart is { } edit && await edit(chart) is { } changed && _editor is { } editor)
        {
            editor.SetChart(changed);
            InvalidateVisual();
        }

        Focus();
    }

    /// <summary>
    /// Edita los elementos de un SmartArt: sus líneas, si se pueden añadir, quitar y cambiar de nivel, y el nivel más
    /// hondo. Devuelve las líneas cambiadas o <c>null</c> si se cancela.
    /// </summary>
    public Func<IReadOnlyList<DiagramLine>, bool, int, Task<IReadOnlyList<DiagramLine>?>>? EditDiagramText { get; set; }

    /// <summary>Los textos que se pueden cambiar del SmartArt seleccionado, o <c>null</c>.</summary>
    public ImmutableArray<string>? CurrentDiagramText => _editor?.CurrentDiagramText;

    /// <summary>Abre los textos del SmartArt seleccionado para cambiarlos.</summary>
    public async Task EditDiagramTextAsync()
    {
        if (_editor?.CurrentDiagramLines is { IsEmpty: false } lines && EditDiagramText is { } edit
            && await edit(lines, _editor.CanChangeDiagramItems, _editor.CurrentDiagramDepth) is { } changed && _editor is { } editor)
        {
            editor.SetDiagramLines(changed);
            InvalidateVisual();
        }

        Focus();
    }

    /// <summary>Quita la imagen o la forma seleccionada, o el texto.</summary>
    public void DeleteSelected() => _editor?.DeleteForward();

    /// <summary>El cursor está en la diapositiva y no en el texto de un objeto.</summary>
    public bool OnSlide => _editor?.OnSlide ?? false;

    /// <summary>La ecuación sobre la que se abrió el menú contextual.</summary>
    private (Model.BlockPath Paragraph, int Inline, Equation Equation)? _pressedEquation;

    /// <summary>El menú contextual se abrió sobre un cambio registrado.</summary>
    public bool HasPressedRevision { get; private set; }

    /// <summary>El menú contextual se abrió sobre una ecuación.</summary>
    public bool HasPressedEquation => _pressedEquation is not null;

    /// <summary>Edita el LaTeX de la ecuación sobre la que se abrió el menú contextual.</summary>
    public async Task EditPressedEquationAsync()
    {
        if (_pressedEquation is { } equation)
        {
            await EditEquationAsync(equation);
        }
    }

    private async Task EditEquationAsync((Model.BlockPath Paragraph, int Inline, Equation Equation) equation)
    {
        if (EditEquation is { } edit && await edit(equation.Equation.Latex) is { } latex && _editor is { } editor)
        {
            editor.ReplaceEquation(equation.Paragraph, equation.Inline, latex);
        }

        Focus();
    }

    /// <param name="start">Con lo que se empieza a escribir.</param>
    public async Task InsertEquationAsync(string start = "")
    {
        if (_editor is { } editor && EditEquation is { } edit && await edit(start) is { Length: > 0 } latex)
        {
            editor.InsertEquation(latex);
            RevealCaret();
        }

        Focus();
    }

    /// <summary>Verdadero si hay texto o una imagen que copiar o cortar.</summary>
    public bool CanCopy => _editor?.CanCopy ?? false;

    /// <summary>Formato propio del portapapeles: el trozo con todo su formato, entre las ventanas de este proceso.</summary>
    private static readonly DataFormat<Clipping> ClippingFormat = DataFormat.CreateInProcessFormat<Clipping>("TeXSync.Clipping");

    /// <summary>HTML del portapapeles del sistema (CF_HTML en Windows): con formato hacia y desde Word o la web.</summary>
    private static readonly DataFormat<byte[]> HtmlFormat = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsWindows() ? "HTML Format" : OperatingSystem.IsMacOS() ? "public.html" : "text/html");

    /// <summary>
    /// Convierte un trozo copiado en el HTML del portapapeles del sistema (lo da la app; la vista no conoce formatos).
    /// <c>null</c>: al copiar solo van el texto y el formato propio.
    /// </summary>
    public Func<Clipping, string>? WriteHtml { get; set; }

    /// <summary>Lee el HTML del portapapeles del sistema como un trozo con formato; <c>null</c> si no se entiende.</summary>
    public Func<string, Clipping?>? ReadHtml { get; set; }

    /// <summary>RTF del portapapeles del sistema: lo que ofrecen los programas que no dan HTML (WordPad, Outlook...).</summary>
    private static readonly DataFormat<byte[]> RtfFormat = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsWindows() ? "Rich Text Format" : OperatingSystem.IsMacOS() ? "public.rtf" : "text/rtf");

    /// <summary>Lee el RTF del portapapeles del sistema como un trozo con formato; <c>null</c> si no se entiende.</summary>
    public Func<byte[], Clipping?>? ReadRtf { get; set; }

    /// <summary>Convierte un trozo copiado en RTF para los programas que no leen HTML; <c>null</c>: no se copia como RTF.</summary>
    public Func<Clipping, string>? WriteRtf { get; set; }

    /// <summary>
    /// Copia la selección al portapapeles: como texto, con todo su formato para pegarla en TeXSync y, si la app sabe
    /// escribirlo, como HTML para pegarla con formato en otros programas.
    /// </summary>
    public async Task CopyAsync()
    {
        if (_editor?.SelectedClipping() is not { } clipping || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        var item = new DataTransferItem();
        item.Set(DataFormat.Text, _editor.SelectedText());
        item.Set(ClippingFormat, clipping);
        if (WriteHtml is { } write)
        {
            item.Set(HtmlFormat, System.Text.Encoding.UTF8.GetBytes(write(clipping)));
        }

        if (WriteRtf is { } rtf)
        {
            item.Set(RtfFormat, System.Text.Encoding.ASCII.GetBytes(rtf(clipping)));
        }

        if (_editor.SelectedPicture is { } picture && (_editor.CurrentDrawing is Model.Image { Crop: { } crop } ? Pictures.Cropped(picture, crop) : Pictures.Decode(picture.Bytes.ToArray(), picture.Page)) is { } bitmap)
        {
            item.Set(DataFormat.Bitmap, bitmap);
        }

        var data = new DataTransfer();
        data.Add(item);
        await clipboard.SetDataAsync(data);
    }

    /// <summary>Copia el texto o la imagen que haya elegidos y los quita del documento.</summary>
    public async Task CutAsync()
    {
        if (_editor is { CanCopy: true } editor)
        {
            await CopyAsync();
            editor.DeleteForward();
            RevealCaret();
        }
    }

    /// <summary>
    /// Pega en el cursor (sustituye la selección): con formato lo copiado en TeXSync o el HTML o RTF de otro programa; si no
    /// hay, o con <paramref name="textOnly"/> (Pegar solo texto), el texto con el formato del cursor. Una tabla pegada
    /// en otra entra según <paramref name="table"/> (las opciones de pegado de tabla de Word).
    /// </summary>
    public async Task PasteAsync(bool textOnly = false, TablePaste table = TablePaste.Overwrite)
    {
        if (_editor is not { } editor || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        if (!textOnly && await ClippingAsync(clipboard) is { Blocks.IsEmpty: false } clipping)
        {
            editor.Paste(clipping, table);
            RevealCaret();
        }
        else if (await clipboard.TryGetTextAsync() is { Length: > 0 } text)
        {
            editor.Type(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
            RevealCaret();
        }
        else if (!textOnly && await clipboard.TryGetBitmapAsync() is { } picture)
        {
            // Una captura de pantalla o una imagen copiada en otro programa.
            using var png = new MemoryStream();
            picture.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            editor.InsertImage(png.ToArray(), "image/png", "png");
            RevealCaret();
        }
    }

    /// <summary>La selección con su formato; <c>null</c> si no hay nada seleccionado.</summary>
    public Clipping? SelectedClipping() => _editor?.SelectedClipping();

    /// <summary>Pone en el cursor un trozo de otro documento, con su formato y sin pasar por el portapapeles.</summary>
    public void Paste(Clipping clipping)
    {
        _editor?.Paste(clipping);
        RevealCaret();
    }

    /// <summary>Se pulsó sobre la selección y no se ha soltado: puede ser para arrastrarla.</summary>
    public bool HoldsSelection => _editor?.HoldsSelection == true;

    /// <summary>Enseña dónde caería lo que se trae arrastrando desde otra vista; <c>null</c>, en ningún sitio.</summary>
    public void DropOver(PointerEventArgs? e) =>
        _editor?.DropOver(e is not null && PageUnder(e) is ({ } view, var point) ? (view.Slot.Index, point) : null);

    /// <summary>Pone el cursor donde se suelta lo que se trae; <c>false</c> si ahí no hay texto.</summary>
    public bool CaretToDrop() => _editor?.CaretToDrop() == true;

    /// <summary>Trozo con formato del portapapeles: el propio de TeXSync o, si no, el que la app lea de su HTML o su RTF.</summary>
    private async Task<Clipping?> ClippingAsync(IClipboard clipboard)
    {
        if (await clipboard.TryGetInProcessDataAsync() is { } own && own.Contains(ClippingFormat))
        {
            return await own.TryGetValueAsync(ClippingFormat);
        }

        using var data = await clipboard.TryGetDataAsync();
        if (data is null)
        {
            return null;
        }

        if (ReadHtml is { } html && data.Contains(HtmlFormat) && await data.TryGetValueAsync(HtmlFormat) is { Length: > 0 } page
            && html(System.Text.Encoding.UTF8.GetString(page)) is { } fromHtml)
        {
            return fromHtml;
        }

        return ReadRtf is { } rtf && data.Contains(RtfFormat) && await data.TryGetValueAsync(RtfFormat) is { Length: > 0 } bytes ? rtf(bytes) : null;
    }

    /// <summary>Activa o desactiva un formato en la selección.</summary>
    public void ToggleFormat(FormatToggle format) => _editor?.ToggleFormat(format);

    /// <summary>Aplica un tipo de letra a la selección.</summary>
    public void SetFont(string font) => _editor?.SetFont(font);

    /// <summary>Aplica un tamaño de letra, en puntos, a la selección.</summary>
    public void SetSize(double points) => _editor?.SetSize(points);

    /// <summary>Agranda o reduce un paso la letra de la selección o de lo que se escriba.</summary>
    public void StepFontSize(bool larger) => _editor?.StepFontSize(larger);

    /// <summary>Selecciona todo el texto de donde está el cursor.</summary>
    public void SelectAll() => _editor?.SelectAll();

    /// <summary>Color de fuente de la selección; <c>null</c> = automático.</summary>
    public void SetColor(string? color) => _editor?.SetColor(color);

    /// <summary>Resalta la selección; <c>null</c> quita el resaltado.</summary>
    public void SetHighlight(string? highlight) => _editor?.SetHighlight(highlight);

    /// <summary>Contorno de las letras del WordArt seleccionado o de la selección; <c>null</c> lo quita.</summary>
    public void SetTextOutline(string? color) => _editor?.SetTextOutline(color);

    /// <summary>Degradado de las letras del WordArt seleccionado o de la selección; <c>null</c> lo quita.</summary>
    public void SetTextGradient(string? color) => _editor?.SetTextGradient(color);

    /// <summary>Activa o quita la sombra, el reflejo o el bisel de las letras del WordArt seleccionado o de la selección.</summary>
    public void SetTextEffect(TextEffects effect, bool on) => _editor?.SetTextEffect(effect, on);

    /// <summary>Iluminado de las letras del WordArt seleccionado o de la selección; <c>null</c> lo quita.</summary>
    public void SetTextGlow(string? color) => _editor?.SetTextGlow(color);

    /// <summary>Cómo está pintada la forma seleccionada; <c>null</c> si no hay una que se pueda pintar.</summary>
    public Shape? CurrentPaint => _editor?.CurrentPaint;

    /// <summary>La forma en cuyo texto está el cursor.</summary>
    public Shape? WrittenShape => _editor?.WrittenShape;

    public void SelectWrittenShape() => _editor?.SelectWrittenShape();

    /// <summary>Cambia el relleno o el contorno de las formas seleccionadas.</summary>
    public void PaintShapes(Func<Shape, Shape> change) => _editor?.PaintShapes(change);

    /// <summary>Curvado del texto de la forma seleccionada.</summary>
    public void SetTextWarp(TextWarp warp) => _editor?.SetTextWarp(warp);

    /// <summary>Cambia el formato de letra de la selección o el pendiente (cuadro Fuente, tipos de subrayado).</summary>
    public void ChangeFormat(Func<RunFormat, RunFormat> change) => _editor?.ChangeFormat(change);

    /// <summary>Inserta un símbolo en el cursor.</summary>
    public void InsertSymbol(string symbol) => _editor?.InsertSymbol(symbol);

    /// <summary>Inserta la fecha y hora actual con un formato de Word, como texto o como campo DATE.</summary>
    public void InsertDate(string picture, bool field) => _editor?.InsertDate(DateTime.Now, picture, System.Globalization.CultureInfo.CurrentCulture, field);

    /// <summary>Cambia las mayúsculas de la selección.</summary>
    public void ChangeCase(TextCase kind) => _editor?.ChangeCase(kind);

    /// <summary>Botón Copiar formato: carga o descarga la brocha (con <paramref name="sticky"/>, para varias veces).</summary>
    public void PickFormat(bool sticky = false) => _editor?.PickFormat(sticky);

    /// <summary>Borrar todo el formato de la selección o del párrafo del cursor.</summary>
    public void ClearFormatting() => _editor?.ClearFormatting();

    /// <summary>Quita solo el formato de la letra; el párrafo se queda como está.</summary>
    public void ClearCharacterFormat() => _editor?.ClearCharacterFormat();

    /// <summary>
    /// Revisión ortográfica: rangos de las palabras mal escritas de un texto en un idioma. <c>null</c> la apaga.
    /// </summary>
    public Func<string, string?, IEnumerable<(int Start, int Length)>>? FindMisspellings
    {
        get => _findMisspellings;
        set
        {
            _findMisspellings = value;
            if (_editor is not null)
            {
                _editor.LanguageOf = LanguageOf;
                _editor.FindMisspellings = value;
            }

            foreach (var slot in _slots)
            {
                slot.RaiseChanged();
            }
        }
    }

    private Func<string, string?, IEnumerable<(int Start, int Length)>>? _findMisspellings;

    /// <summary>El idioma en que está escrito un texto, según el que dice su estilo. Se pone antes que <see cref="FindMisspellings"/>.</summary>
    public Func<string, string?, string?>? LanguageOf { get; set; }

    /// <summary>Palabra mal escrita bajo el cursor (el clic derecho lo lleva a ella), con su idioma.</summary>
    public (string Word, string? Language)? MisspellingAtCaret => _editor?.MisspellingAtCaret() is { } found ? (found.Word, found.Language) : null;

    /// <summary>Cambia la palabra mal escrita bajo el cursor por <paramref name="replacement"/>.</summary>
    public void ReplaceMisspelling(string replacement)
    {
        if (_editor?.MisspellingAtCaret() is { } found)
        {
            _editor.ReplaceWord(found.From, found.To, replacement);
        }
    }

    /// <summary>Omitir todo: la palabra deja de marcarse en este documento.</summary>
    public void IgnoreWord(string word) => _editor?.IgnoreWord(word);

    /// <summary>Vuelve a revisar todo el documento (tras añadir una palabra al diccionario).</summary>
    public void RecheckSpelling() => _editor?.ForgetMisspellings();

    /// <summary>Texto, dirección y si el texto se puede cambiar, para el cuadro Insertar vínculo (Ctrl+K).</summary>
    public (string Text, string Target, bool TextEditable)? LinkDraft() => _editor?.LinkDraft();

    /// <summary>Pone o cambia el vínculo de la selección o del cursor; sin ninguno, escribe el texto como vínculo.</summary>
    public void SetLink(string? text, string target)
    {
        _editor?.SetLink(text, target);
        RevealCaret();
    }

    /// <summary>Quita el vínculo de la selección o del cursor.</summary>
    public void RemoveLink() => _editor?.RemoveLink();

    /// <summary>A dónde lleva el vínculo del cursor, si está en uno.</summary>
    public string? LinkAtCaret() => _editor?.LinkAtCaret();

    /// <summary>
    /// Sigue un vínculo: uno a un marcador lleva el cursor a él; uno a una dirección se pasa a <see cref="OpenAddress"/>.
    /// </summary>
    public void FollowLink(string target)
    {
        if (target.StartsWith('#'))
        {
            if (_editor?.GoToBookmark(target[1..]) == true)
            {
                RevealCaret();
            }
        }
        else
        {
            OpenAddress?.Invoke(target);
        }
    }

    /// <summary>Muestra las marcas de formato: espacios, tabulaciones y finales de párrafo (¶).</summary>
    public bool ShowFormattingMarks
    {
        get => _showMarks;
        set
        {
            _showMarks = value;
            foreach (var slot in _slots)
            {
                slot.RaiseChanged();
            }
        }
    }

    private bool _showMarks;

    /// <summary>El color de la hoja en pantalla, si no es blanca: lo escrito se aclara a la vez.</summary>
    public Color? Paper
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            Dark = value is { } color ? new DarkPaper(color) : null;
            foreach (var slot in _slots)
            {
                slot.RaiseChanged();
            }
        }
    }

    internal DarkPaper? Dark { get; private set; }

    /// <summary>Abre la configuración de la página: doble clic en la regla, en un margen o fuera de la hoja.</summary>
    public Action? SetUpPage { get; set; }

    /// <summary>Abre el cuadro Párrafo: doble clic en una marca de sangría de la regla.</summary>
    public Action? SetUpParagraph { get; set; }

    /// <summary>Qué corrige solo mientras se escribe.</summary>
    public AutoCorrectRules Corrections
    {
        get;
        set
        {
            field = value;
            if (_editor is not null)
            {
                _editor.Corrections = value;
            }
        }
    } = AutoCorrectRules.Default;

    /// <summary>La selección está oculta entera, nada de ella o solo una parte (<c>null</c>).</summary>
    public bool? SelectionIsHidden => _editor is null ? false : _editor.SelectionIsHidden;

    /// <summary>Muestra la regla horizontal sobre las páginas.</summary>
    public bool ShowRuler
    {
        get => _ruler.IsVisible;
        set => _ruler.IsVisible = value;
    }

    /// <summary>Quién firma los cambios nuevos del control de cambios.</summary>
    public string? ChangeAuthor
    {
        get => _author;
        set
        {
            _author = value;
            if (_editor is not null)
            {
                _editor.Author = value;
            }
        }
    }

    private string? _author;

    /// <summary>Control de cambios: lo escrito y lo borrado queda marcado hasta aceptarlo o rechazarlo.</summary>
    public bool TrackChanges
    {
        get => _editor?.TrackChanges ?? false;
        set
        {
            if (_editor is not null)
            {
                _editor.TrackChanges = value;
            }
        }
    }

    /// <summary>Número de cambios sin aceptar ni rechazar.</summary>
    public int RevisionCount => _editor?.AllRevisions().Count ?? 0;

    /// <summary>Acepta o rechaza el cambio del cursor (o los de la selección) y pasa al siguiente.</summary>
    public void ResolveRevision(bool accept)
    {
        _editor?.ResolveRevision(accept);
        RevealCaret();
    }

    /// <summary>Acepta o rechaza todos los cambios.</summary>
    public void ResolveAllRevisions(bool accept) => _editor?.ResolveAllRevisions(accept);

    /// <summary>Selecciona el cambio siguiente o el anterior; <c>false</c> si no hay más.</summary>
    public bool GoToRevision(bool backward)
    {
        var found = _editor?.GoToRevision(backward) ?? false;
        RevealCaret();
        return found;
    }

    /// <summary>Tipo de tabulación que pone un clic en la regla.</summary>
    public TabAlignment RulerTab
    {
        get => _ruler.Kind;
        set
        {
            _ruler.Kind = value;
            _ruler.InvalidateVisual();
        }
    }

    /// <summary>Centro horizontal de las hojas en coordenadas de esta vista (con varias por fila, el de la del cursor), o <c>null</c> sin páginas; si no se ve ninguna, el centro de la ventana.</summary>
    internal double? PageCenter()
    {
        var caret = _rows.Columns > 1 ? _pages.ContainerFromIndex(CaretPage - 1) : null;
        foreach (var container in caret is null ? _pages.GetRealizedContainers() : [caret])
        {
            if (container is ContentPresenter { Child: Avalonia.Controls.Border { Child: LayoutTransformControl { Child: PageView view } } }
                && view.TranslatePoint(new Point(view.Bounds.Width / 2, 0), this) is { } center)
            {
                return center.X;
            }
        }

        return _slots.Count > 0 ? Bounds.Width / 2 : null;
    }

    /// <summary>Abre un comentario al hacer clic en su marca del margen: la app lo muestra para leerlo o cambiarlo.</summary>
    public Action<Comment>? OpenComment { get; set; }

    /// <summary>Inserta un comentario sobre la selección (o la palabra del cursor).</summary>
    public Comment? AddComment(string text, string? author, string? initials) => _editor?.AddComment(text, author, initials);

    /// <summary>Cambia el texto de un comentario.</summary>
    public void ChangeComment(Comment comment, string text) => _editor?.ChangeComment(comment, text);

    /// <summary>Quita un comentario; el texto comentado se queda.</summary>
    public void RemoveComment(Comment comment) => _editor?.RemoveComment(comment);

    /// <summary>Responde a la conversación de un comentario.</summary>
    public Comment? ReplyToComment(Comment comment, string text, string? author, string? initials) => _editor?.ReplyToComment(comment, text, author, initials);

    /// <summary>Resuelve o vuelve a abrir la conversación de un comentario.</summary>
    public void ResolveComment(Comment comment, bool done) => _editor?.ResolveComment(comment, done);

    /// <summary>El comentario que abre la conversación y sus respuestas.</summary>
    public IReadOnlyList<Comment> CommentThread(Comment comment) => _editor?.Thread(comment) ?? [comment];

    /// <summary>El comentario cuyo tramo contiene el cursor, o <c>null</c>.</summary>
    public Comment? CommentAtCaret => _editor?.CommentAtCaret();

    /// <summary>Los comentarios del documento, en orden.</summary>
    public IReadOnlyList<Comment> Comments => _editor?.AllComments.Select(c => c.Comment).Where(c => c.ParentId is null).ToList() ?? [];

    /// <summary>El texto que comenta un comentario; si pasa de un párrafo, el del primero.</summary>
    public string CommentedText(Comment comment)
    {
        if (_editor?.AllComments.FirstOrDefault(c => c.Comment.Id == comment.Id) is not { Comment: not null } found)
        {
            return string.Empty;
        }

        var text = _editor.Whole.ParagraphAt(found.From.Paragraph).PlainText;
        var start = Math.Clamp(found.From.Offset, 0, text.Length);
        var end = found.To.Paragraph == found.From.Paragraph ? Math.Clamp(found.To.Offset, start, text.Length) : text.Length;
        return text[start..end].Trim();
    }

    /// <summary>Lleva el cursor al principio del tramo de un comentario y lo muestra.</summary>
    public void GoToComment(Comment comment)
    {
        _editor?.GoToComment(comment);
        RevealCaret();
    }

    /// <summary>Autor, fecha y texto de un comentario, para el globo de ayuda.</summary>
    private string CommentTip(Comment comment) =>
        string.Join("\n\n", (_editor?.Thread(comment) ?? [comment]).Select(OneCommentTip)) + (comment.Done ? "\n\n(Resuelto)" : string.Empty);

    private static string OneCommentTip(Comment comment)
    {
        var when = ReviewDate.Read(comment.Date) is { } date
            ? " · " + date.ToString("g", System.Globalization.CultureInfo.CurrentCulture)
            : string.Empty;
        return (comment.Author ?? "Comentario") + when + "\n" + comment.Text;
    }

    /// <summary>Clase, autor y fecha de un cambio, para el globo de ayuda.</summary>
    private static string RevisionTip(Wrapper revision)
    {
        var when = ReviewDate.Read(revision.Date) is { } date
            ? " · " + date.ToString("g", System.Globalization.CultureInfo.CurrentCulture)
            : string.Empty;
        return (revision.Kind switch { Wrapper.Insertion => "Insertado", Wrapper.Deletion => "Eliminado", _ => "Formato cambiado" }) + (revision.Author is { Length: > 0 } author ? " por " + author : string.Empty) + when;
    }

    /// <summary>Abre una dirección de un vínculo (Ctrl+clic): la app decide cómo, y cuáles.</summary>
    public Action<string>? OpenAddress { get; set; }

    /// <summary>Inserta una nota al pie (o al final) en el cursor y pasa a escribir su texto.</summary>
    public void InsertNote(bool atEnd)
    {
        _editor?.InsertNote(atEnd);
        RevealCaret();
    }

    /// <summary>Se está editando el texto de una nota.</summary>
    public bool InNote => _editor?.InNote ?? false;

    /// <summary>Los marcadores visibles del documento.</summary>
    public List<string> BookmarkNames => _editor?.Whole.BookmarkNames() ?? [];

    /// <summary>Lo que se puede citar con una referencia cruzada.</summary>
    public List<ReferenceChoice> ReferenceChoices => _editor?.Whole.ReferenceChoices() ?? [];

    /// <summary>Pone un marcador sobre lo seleccionado.</summary>
    public void AddBookmark(string name) => _editor?.AddBookmark(name);

    public void RemoveBookmark(string name) => _editor?.RemoveBookmark(name);

    /// <summary>Va al marcador.</summary>
    public void GoToBookmark(string name)
    {
        if (_editor?.GoToBookmark(name) == true)
        {
            RevealCaret();
        }
    }

    /// <summary>Inserta una referencia cruzada en el cursor.</summary>
    public void InsertCrossReference(ReferenceChoice choice, ReferenceShows shows)
    {
        _editor?.InsertCrossReference(choice, shows);
        RevealCaret();
    }

    /// <summary>Las fuentes que se pueden citar en el documento.</summary>
    public ImmutableArray<Work> Works => _editor?.Whole.Works ?? [];

    /// <summary>El estilo de las citas del documento.</summary>
    public CitationStyle CitationStyle => _editor?.Whole.CitationStyle ?? CitationStyle.Apa;

    /// <summary>El documento ya tiene una bibliografía que se compone sola.</summary>
    public bool HasBibliography => _editor?.Whole.HasBibliography() ?? false;

    /// <summary>Inserta una cita en el cursor.</summary>
    public void InsertCitation(CitationRequest request)
    {
        _editor?.InsertCitation(request);
        RevealCaret();
    }

    /// <summary>Inserta la bibliografía en el cursor.</summary>
    public void InsertBibliography(string title = "Referencias")
    {
        _editor?.InsertBibliography(title);
        RevealCaret();
    }

    /// <summary>Cambia las fuentes del documento; las citas y la bibliografía se recomponen.</summary>
    public void SetWorks(ImmutableArray<Work> works) => _editor?.SetWorks(works);

    /// <summary>Cambia el estilo de las citas; todas se recomponen.</summary>
    public void SetCitationStyle(CitationStyle style) => _editor?.SetCitationStyle(style);

    /// <summary>Inserta una tabla de contenido en el cursor.</summary>
    public void InsertContents(int levels = 3)
    {
        _editor?.InsertContents(levels);
        RevealCaret();
    }

    /// <summary>Inserta en el cursor la tabla de las leyendas de una clase (Figura, Tabla...).</summary>
    public void InsertCaptionList(string label, string title)
    {
        _editor?.InsertCaptionList(label, title);
        RevealCaret();
    }

    /// <summary>Las clases de leyenda que hay en el documento.</summary>
    public IReadOnlyList<string> CaptionLabels => _editor?.CaptionLabels ?? [];

    /// <summary>Inserta el índice alfabético en el cursor.</summary>
    public void InsertIndex()
    {
        _editor?.InsertIndex();
        RevealCaret();
    }

    /// <summary>Marca una entrada del índice alfabético tras la selección o, con <paramref name="everywhere"/>, donde salga ese texto.</summary>
    public void MarkIndexEntry(IndexEntry entry, string? everywhere = null) => _editor?.MarkIndexEntry(entry, everywhere);

    /// <summary>Formato, comienzo y reinicio de los números de las notas, en todo el documento o en la sección del cursor.</summary>
    public void SetNoteNumbering(bool atEnd, NoteNumbering numbering, bool everywhere) => _editor?.SetNoteNumbering(atEnd, numbering, everywhere);

    /// <summary>Cambia los niveles de título de las tablas de contenido y las actualiza.</summary>
    public void SetContentsLevels(int levels) => _editor?.SetContentsLevels(levels);

    /// <summary>Actualiza las tablas de contenido: títulos y páginas.</summary>
    public void UpdateContents() => _editor?.UpdateContents();

    /// <summary>Verdadero mientras la brocha de Copiar formato está cargada.</summary>
    public bool Painting => _editor?.Painting ?? false;

    /// <summary>Alinea los párrafos de la selección o el del cursor.</summary>
    public void SetAlignment(ParagraphAlignment alignment) => _editor?.SetAlignment(alignment);

    /// <summary>Aplica un estilo de párrafo a los párrafos de la selección o al del cursor.</summary>
    public void SetStyle(string? styleId) => _editor?.SetStyle(styleId);

    /// <summary>Un estilo de párrafo tal como está definido en el documento.</summary>
    public ParagraphStyle? StyleById(string? id) => _editor?.StyleById(id);

    /// <summary>Modifica un estilo de párrafo y lo que heredan de él los demás.</summary>
    public void ModifyStyle(ParagraphStyle style) => _editor?.ModifyStyle(style);

    /// <summary>Crea un estilo con el formato del párrafo del cursor y lo aplica a la selección.</summary>
    public string? CreateStyleFromSelection(string name) => _editor?.CreateStyleFromSelection(name);

    /// <summary>El estilo del párrafo del cursor toma su formato.</summary>
    public void UpdateStyleToMatchSelection() => _editor?.UpdateStyleToMatchSelection();

    /// <summary>Botones Viñetas y Numeración: pone o quita la lista en los párrafos de la selección o del cursor.</summary>
    public void ToggleList(bool numbered) => _editor?.ToggleList(numbered);

    /// <summary>Viñeta o formato de número de la biblioteca para la lista del cursor (o una nueva).</summary>
    public void SetListFormat(NumberFormat format, string text) => _editor?.SetListFormat(format, text);

    /// <summary>Sube o baja de nivel los elementos de lista de la selección o del cursor.</summary>
    public void ChangeListLevel(int delta) => _editor?.ChangeListLevel(delta);

    /// <summary>Lista del párrafo del cursor: <c>true</c> numerada, <c>false</c> de viñetas, <c>null</c> ninguna.</summary>
    public bool? CurrentList => _editor?.CurrentList;

    /// <summary>
    /// Cambia el espaciado o la sangría de los párrafos de la selección o del cursor; la función recibe el
    /// formato efectivo y el directo de cada párrafo.
    /// </summary>
    public void FormatParagraphs(Func<ParagraphStyle, ParagraphFormat, ParagraphFormat> change, ParagraphAlignment? alignment = null) =>
        _editor?.FormatParagraphs(change, alignment);

    /// <summary>Escribe texto en el cursor como si se tecleara.</summary>
    public void TypeText(string text) => _editor?.Type(text);

    /// <summary>Inserta un salto de sección en el cursor.</summary>
    public void SectionBreak(SectionStart start) => _editor?.SectionBreak(start);

    /// <summary>Inserta un salto de página en el cursor.</summary>
    public void PageBreak() => _editor?.PageBreak();

    /// <summary>Cambia márgenes, orientación o tamaño de la página de la selección o del cursor.</summary>
    public void SetPage(Func<PageSetup, PageSetup> change, PageScope scope = PageScope.Section, PageBinding? binding = null) => _editor?.SetPage(change, scope, binding);

    /// <summary>Encuadernación del documento: márgenes simétricos y lado del margen de encuadernación.</summary>
    public PageBinding Binding => _editor?.Document.Binding ?? default;

    /// <summary>Aumenta o disminuye la sangría izquierda un paso; en una lista, cambia de nivel, como en Word.</summary>
    public void StepIndent(int by) => _editor?.StepIndent(by);

    /// <summary>Aumenta o disminuye la sangría francesa un paso.</summary>
    public void StepHanging(int by) => _editor?.StepHanging(by);

    /// <summary>División con guiones del documento; <c>null</c> sin documento.</summary>
    public Hyphenation? Hyphenation => _editor?.Document.Hyphenation;

    public void SetHyphenation(Hyphenation hyphenation) => _editor?.SetHyphenation(hyphenation);

    /// <summary>Página de la sección del cursor.</summary>
    public PageSetup? CurrentPage => _editor?.CurrentPage;

    /// <summary>Alineación del párrafo del cursor; <c>null</c> sin documento.</summary>
    public ParagraphAlignment? CurrentAlignment => _editor?.CurrentAlignment;

    /// <summary>Formato del texto en el cursor; <c>null</c> sin documento.</summary>
    public RunFormat? CurrentFormat => _editor?.CurrentFormat;

    /// <summary>Estilo resuelto del párrafo del cursor, para mostrar el tipo y tamaño de letra heredados.</summary>
    public ParagraphStyle? CurrentParagraphStyle => _editor?.CurrentParagraphStyle;

    /// <summary>Formato resuelto de cada párrafo de la selección.</summary>
    public IReadOnlyList<ParagraphStyle> SelectedParagraphStyles => _editor?.SelectedParagraphStyles ?? [];

    /// <summary>Se produce al mover el cursor o cambiar la selección.</summary>
    public event EventHandler? SelectionChanged;

    internal DocumentEditor? Editor => _editor;

    internal bool CaretVisible => _caretOn && IsFocused;

    /// <summary>Texto que el método de entrada está componiendo, aún sin confirmar; vacío si no hay.</summary>
    internal string Preedit
    {
        get => _preedit;
        set
        {
            if (_preedit != value)
            {
                _preedit = value;
                InvalidateCaretPage();
            }
        }
    }

    /// <summary>Caja del cursor en coordenadas de esta vista, o <c>null</c> si no se ve.</summary>
    /// <summary>Dónde se ve lo seleccionado, en coordenadas de la vista; <c>null</c> sin nada seleccionado a la vista.</summary>
    public Rect? SelectedRectangle()
    {
        foreach (var view in this.GetVisualDescendants().OfType<PageView>())
        {
            if (_editor?.SelectedImageBox(view.Slot.Index) is { } box && view.TranslatePoint(box.TopLeft, this) is { } from && view.TranslatePoint(box.BottomRight, this) is { } to)
            {
                var seen = new Rect(from, to).Intersect(new Rect(Bounds.Size));
                return seen.Width > 0 && seen.Height > 0 ? seen : null;
            }
        }

        return null;
    }

    internal Rect? CaretRectangle()
    {
        if (_editor?.CaretBox() is not (var page, var box)
            || _pages.ContainerFromIndex(page) is not ContentPresenter { Child: Avalonia.Controls.Border { Child: LayoutTransformControl { Child: PageView pageView } } }
            || pageView.TranslatePoint(box.TopLeft, this) is not { } origin)
        {
            return null;
        }

        return new Rect(origin, box.Size);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        RestartBlink();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _blink.Stop(); // En marcha no dejaría soltar la ventana al cerrarla.
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _blink.Stop();
        InvalidateCaretPage();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_editor is null || string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl))
        {
            return;
        }

        // El texto confirmado sustituye a la composición, si el método de entrada no la vació antes.
        Preedit = string.Empty;
        _editor.Type(e.Text);
        e.Handled = true;
        RevealCaret();
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // Mientras el método de entrada compone, las teclas son suyas.
        if (_editor is not { } editor || e.Key == Key.ImeProcessed || _preedit.Length > 0)
        {
            return;
        }

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Escape when _shapeToDraw is not null:
                ShapeToDraw = null;
                break;
            case Key.Escape when editor.CancelPaint():
                break;
            case Key.Escape or Key.Enter when editor.EndCrop():
                break;
            case Key.Escape when editor.InHeaderFooter:
                editor.CloseHeaderFooter();
                break;
            case Key.Escape when editor.LeaveObject():
                break;
            case Key.PageUp or Key.PageDown when editor.HasSlides:
                editor.GoToSlide(editor.CurrentSlide + (e.Key == Key.PageUp ? -1 : 1));
                break;
            case Key.M when command && editor.HasSlides:
                editor.AddSlide();
                break;
            case Key.M when command:
                editor.StepIndent(shift ? -1 : 1);
                break;
            case Key.T when command:
                editor.StepHanging(shift ? -1 : 1);
                break;
            case Key.D when command && shift && editor.HasSlides:
                editor.DuplicateSlide();
                break;
            case Key.Left or Key.Right:
                editor.MoveHorizontal(e.Key == Key.Left ? -1 : 1, shift, word: command);
                break;
            case Key.Up or Key.Down:
                editor.MoveVertical(e.Key == Key.Up ? -1 : 1, shift);
                break;
            case Key.Home or Key.End when command:
                editor.MoveToDocumentEdge(e.Key == Key.End, shift);
                break;
            case Key.Home or Key.End:
                editor.MoveToLineEdge(e.Key == Key.End, shift);
                break;
            case Key.Back:
                editor.Backspace();
                break;
            case Key.Delete:
                editor.DeleteForward();
                break;
            case Key.Enter when command:
                editor.PageBreak();
                break;
            case Key.Enter:
                editor.Enter();
                break;
            case Key.Tab when !command:
                if (!editor.TabInList(shift))
                {
                    editor.Type("\t");
                }

                break;
            case Key.Z when command && shift:
            case Key.Y when command:
                editor.Redo();
                break;
            case Key.Z when command:
                editor.Undo();
                break;
            case Key.A when command:
                editor.SelectAll();
                break;
            case Key.B when command:
                editor.ToggleFormat(FormatToggle.Bold);
                break;
            case Key.I when command:
                editor.ToggleFormat(FormatToggle.Italic);
                break;
            case Key.U when command:
                editor.ToggleFormat(FormatToggle.Underline);
                break;
            case Key.OemPlus or Key.Add when command:
                // Como en Word: Ctrl+= subíndice y Ctrl+Mayús++ superíndice.
                editor.ToggleFormat(shift ? FormatToggle.Superscript : FormatToggle.Subscript);
                break;
            case Key.Space when command:
                editor.ClearCharacterFormat();
                break;
            case Key.C when command && shift:
                editor.CopyFormat();
                break;
            case Key.V when command && shift:
                editor.PasteFormat();
                break;
            case Key.C when command:
                await CopyAsync();
                break;
            case Key.X when command:
                await CutAsync();
                break;
            case Key.V when command:
                await PasteAsync();
                break;
            default:
                e.Handled = false;
                return;
        }

        RevealCaret();
    }

    private void OnPress(object? sender, PointerPressedEventArgs e)
    {
        // La barra de desplazamiento está encima de las hojas: arrastrarla no selecciona texto.
        if (_editor is null || e.Source is Visual source && source.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null)
        {
            return;
        }

        var setsUp = e.ClickCount == 2 && _slideHeight == 0 && !ReadOnly && SetUpPage is not null && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
        if (PageUnder(e) is not ({ } view, var point))
        {
            if (setsUp)
            {
                e.Handled = true;
                Dispatcher.UIThread.Post(() => SetUpPage?.Invoke());
            }

            return;
        }

        Focus();
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsRightButtonPressed)
        {
            // El menú contextual (ContextFlyout, de la app) se abre al soltar, sobre la selección que quede.
            _editor.PressSecondary(view.Slot.Index, point);
            _pressedEquation = _editor.EquationAt(view.Slot.Index, point);
            HasPressedRevision = _editor.RevisionAt(view.Slot.Index, point) is not null;
            RestartBlink();
            return;
        }

        if (!properties.IsLeftButtonPressed)
        {
            return;
        }

        // Insertar › Formas: el arrastre dibuja la caja de la forma.
        if (_shapeToDraw is not null)
        {
            _sketch = (view.Slot.Index, point, point);
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidatePages();
            return;
        }

        // Doble clic sobre o bajo el texto entra en el encabezado o el pie; editándolos, en el cuerpo vuelve a él.
        if (e.ClickCount == 2 && _editor.DoubleClick(view.Slot.Index, point))
        {
            e.Handled = true;
            RestartBlink();
            return;
        }

        // Doble clic en un margen de los lados: configurar la página.
        if (setsUp && _editor.IsSideMargin(view.Slot.Index, point))
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(() => SetUpPage?.Invoke());
            return;
        }

        // Doble clic en un gráfico seleccionado: se editan sus datos.
        if (e.ClickCount == 2 && _editor.CurrentChart is not null && EditChart is not null)
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(async () => await EditChartAsync());
            return;
        }

        // Doble clic en un SmartArt seleccionado: se edita su texto.
        if (e.ClickCount == 2 && _editor.CurrentDiagramText is { IsEmpty: false } && EditDiagramText is not null)
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(async () => await EditDiagramTextAsync());
            return;
        }

        // Doble clic en una ecuación: se edita su LaTeX, como en Word.
        if (e.ClickCount == 2 && _editor.EquationAt(view.Slot.Index, point) is { } equation && EditEquation is not null)
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(async () => await EditEquationAsync(equation));
            return;
        }

        // Clic en la marca de un comentario, en el margen: se abre para leerlo o cambiarlo.
        if (e.ClickCount == 1 && _editor.CommentMarkers(view.Slot.Index).FirstOrDefault(m => m.Box.Contains(point)).Comment is { } marked && OpenComment is { } open)
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(() => open(marked));
            return;
        }

        // Ctrl+clic en un vínculo lo sigue, como en Word.
        if (e.ClickCount == 1 && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _editor.LinkAtPoint(view.Slot.Index, point) is { } target)
        {
            e.Handled = true;
            FollowLink(target);
            return;
        }

        _editor.Press(view.Slot.Index, point, e.KeyModifiers.HasFlag(KeyModifiers.Shift), e.ClickCount);
        _pressed = true;
        e.Pointer.Capture(this);
        RestartBlink();
        e.Handled = true;
    }

    private void OnMove(object? sender, PointerEventArgs e)
    {
        if (_editor is null || PageUnder(e) is not ({ } view, var point))
        {
            return;
        }

        if (_sketch is { } sketch)
        {
            // Sigue en la página donde empezó, aunque el puntero salga de ella.
            var target = _pages.GetRealizedContainers().OfType<ContentPresenter>()
                .Select(c => c.Child is Avalonia.Controls.Border { Child: LayoutTransformControl { Child: PageView page } } ? page : null)
                .FirstOrDefault(p => p?.Slot.Index == sketch.Page);
            _sketch = sketch with { To = target is null ? point : e.GetPosition(target) };
            InvalidatePages();
            return;
        }

        if (_shapeToDraw is not null)
        {
            return;
        }

        if (_pressed)
        {
            _editor.Drag(view.Slot.Index, point);
            return;
        }

        _editor.CropReach = 9 / Zoom;
        if (_editor.CropSideAt(view.Slot.Index, point) is { } crop)
        {
            Cursor = new Cursor(crop switch
            {
                CropSide.Picture => StandardCursorType.SizeAll,
                CropSide.Left or CropSide.Right => StandardCursorType.SizeWestEast,
                CropSide.Top or CropSide.Bottom => StandardCursorType.SizeNorthSouth,
                CropSide.Left | CropSide.Top or CropSide.Right | CropSide.Bottom => StandardCursorType.TopLeftCorner,
                _ => StandardCursorType.TopRightCorner,
            });
            return;
        }

        var link = _editor.LinkAtPoint(view.Slot.Index, point);
        Cursor = _editor.HandleAt(view.Slot.Index, point) switch
        {
            ImageHandle.TopLeft or ImageHandle.BottomRight => new Cursor(StandardCursorType.TopLeftCorner),
            ImageHandle.TopRight or ImageHandle.BottomLeft => new Cursor(StandardCursorType.TopRightCorner),
            ImageHandle.Body => new Cursor(StandardCursorType.SizeAll),
            _ when _editor.EdgeAt(view.Slot.Index, point) is { } edge => new Cursor(edge.Column ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth),
            _ when link is not null && e.KeyModifiers.HasFlag(KeyModifiers.Control) => new Cursor(StandardCursorType.Hand),
            _ when _editor.CommentMarkers(view.Slot.Index).Any(m => m.Box.Contains(point)) => new Cursor(StandardCursorType.Hand),
            _ => new Cursor(StandardCursorType.Ibeam),
        };

        // Sobre un vínculo, a dónde lleva y cómo seguirlo.
        var tip = link is not null ? (link.StartsWith('#') ? "Lugar del documento" : link) + "\nCtrl+clic para seguir el vínculo"
            : _editor.CommentAt(view.Slot.Index, point) is { } comment ? CommentTip(comment)
            : _editor.RevisionAt(view.Slot.Index, point) is { } revision ? RevisionTip(revision) : null;
        if (!Equals(ToolTip.GetTip(this), tip))
        {
            ToolTip.SetTip(this, tip);
            ToolTip.SetIsOpen(this, tip is not null);
        }
    }

    private void OnRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (_sketch is { } sketch && _shapeToDraw is { } shape)
        {
            e.Pointer.Capture(null);
            ShapeToDraw = null;
            _editor?.DrawShape(sketch.Page, sketch.From, sketch.To, shape);
            InvalidateVisual();
            return;
        }

        if (_pressed)
        {
            _pressed = false;
            _editor?.Release(copy: e.KeyModifiers.HasFlag(KeyModifiers.Control));
            e.Pointer.Capture(null);
        }
    }

    /// <summary>Página bajo el puntero (o la más cercana, al arrastrar fuera de ellas) y el punto en ella.</summary>
    private (PageView? View, Point Point) PageUnder(PointerEventArgs e)
    {
        PageView? nearest = null;
        var point = default(Point);
        var distance = double.MaxValue;
        foreach (var container in _pages.GetRealizedContainers())
        {
            if (container is ContentPresenter { Child: Avalonia.Controls.Border { Child: LayoutTransformControl { Child: PageView view } } })
            {
                var p = e.GetPosition(view);
                var d = p.Y < 0 ? -p.Y : p.Y > view.Bounds.Height ? p.Y - view.Bounds.Height : 0;
                d += _rows.Columns == 1 ? 0 : p.X < 0 ? -p.X : Math.Max(0, p.X - view.Bounds.Width);
                if (d < distance)
                {
                    (nearest, point, distance) = (view, p, d);
                }
            }
        }

        return (nearest, point);
    }

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        _ruler.InvalidateVisual();
        FollowCaret();
        SyncPages();
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        _ruler.InvalidateVisual();
        FollowCaret();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        _input.CaretMoved();
        RestartBlink();
        foreach (var slot in _slots)
        {
            slot.RaiseChanged();
        }
    }

    /// <summary>Actualiza las páginas sin recrear los controles: cada hoja conserva su sitio en el desplazamiento.</summary>
    private void SyncPages()
    {
        var pages = _editor?.Pages ?? [];
        for (var i = 0; i < pages.Length; i++)
        {
            if (i < _slots.Count)
            {
                _slots[i].Page = pages[i];
            }
            else
            {
                _slots.Add(new PageSlot(i, pages[i]));
            }
        }

        while (_slots.Count > pages.Length)
        {
            _slots.RemoveAt(_slots.Count - 1);
        }

        PlaceSheets();
    }

    private void RestartBlink()
    {
        if (ReadOnly)
        {
            _caretOn = false;
            return;
        }

        _caretOn = true;
        _blink.Stop();
        if (_editor is not null && IsFocused)
        {
            _blink.Start(); // Sin foco no hay cursor que ver, y cada parpadeo vuelve a dibujar su hoja.
        }

        InvalidateCaretPage();
    }

    private void InvalidateCaretPage()
    {
        if (_editor?.CaretBox() is (var page, _) && page < _slots.Count)
        {
            _slots[page].RaiseChanged();
        }
    }

    /// <summary>Desplaza la vista para que se vea el cursor tras una acción del teclado.</summary>
    public void RevealCaret()
    {
        FollowCaret();
        if (_editor?.CaretBox() is not (var page, var box))
        {
            // En una diapositiva sin escribir en ella no hay cursor: se muestra entera.
            if (_editor is { HasSlides: true } slides && slides.CurrentSlide < _slots.Count)
            {
                _pages.ScrollIntoView(slides.CurrentSlide);
            }

            return;
        }

        _pages.ScrollIntoView(page);
        Dispatcher.UIThread.Post(() =>
        {
            if (_pages.ContainerFromIndex(page) is ContentPresenter { Child: Avalonia.Controls.Border { Child: LayoutTransformControl { Child: PageView view } } })
            {
                view.BringIntoView(box.Inflate(new Thickness(0, 24)));
            }
        }, DispatcherPriority.Loaded);
    }
}

/// <summary>Hueco estable de una página en la lista: su control se reutiliza aunque cambie su contenido.</summary>
internal sealed class PageSlot(int index, LaidOutPage page)
{
    private LaidOutPage _page = page;

    public int Index { get; } = index;

    public LaidOutPage Page
    {
        get => _page;
        set
        {
            if (!ReferenceEquals(_page, value))
            {
                _page = value;
                RaiseChanged();
            }
        }
    }

    public event EventHandler? Changed;

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>Una hoja: fondo blanco, lo que la maquetación colocó en ella, la selección, el cursor y las asas.</summary>
internal sealed class PageView : Control
{
    private static readonly IBrush SelectionBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x55, 0x33, 0x88, 0xFF));
    /// <summary>Resaltado de las coincidencias de la búsqueda: amarillo translúcido, también sobre formas con relleno.</summary>
    private static readonly IBrush MatchBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xD7, 0x00));

    /// <summary>El borde deja el fondo claro, para que el texto se lea.</summary>
    private static readonly IPen MatchPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0x9A, 0x00)), 1);

    private static readonly IBrush CommentBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x45, 0xF2, 0x8C, 0x28));

    private static readonly IBrush CommentMarkerBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0x7A, 0x1F));

    /// <summary>Marca de una conversación resuelta: atenuada.</summary>
    private static readonly IBrush ResolvedMarkerBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xB8));

    private static readonly IPen SpellingPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0x20, 0x20)), 0.8);

    /// <summary>Línea ondulada bajo una palabra mal escrita, como la de Word.</summary>
    private static StreamGeometry Wave(Rect box)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        const double step = 2;
        var y = box.Bottom - 1;
        context.BeginFigure(new Point(box.Left, y), false);
        var up = true;
        for (var x = box.Left + step; x <= box.Right + 0.01; x += step, up = !up)
        {
            context.LineTo(new Point(x, up ? y - 1.5 : y));
        }

        context.EndFigure(false);
        return geometry;
    }

    /// <summary>Borde de un marcador vacío de una diapositiva.</summary>
    private static readonly IPen PlaceholderPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0)), 0.75, new ImmutableDashStyle([4, 3], 0));

    private static readonly IPen ImageOutline = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x33, 0x88, 0xFF)), 1);

    private readonly DocumentView _owner;

    public PageView(DocumentView owner, PageSlot slot)
    {
        _owner = owner;
        Slot = slot;
        ClipToBounds = true;
        Resize();
    }

    public PageSlot Slot { get; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Slot.Changed += OnSlotChanged;
        Resize(); // La hoja pudo cambiar mientras no estaba a la vista.
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Slot.Changed -= OnSlotChanged;
    }

    public override void Render(DrawingContext context)
    {
        using var dark = _owner.Dark?.Page(context, new Rect(Slot.Page.Size));
        var page = Slot.Page;
        context.FillRectangle(Brushes.White, new Rect(page.Size));
        foreach (var item in page.Backdrop)
        {
            item.Draw(context);
        }

        if (_owner.Editor is { } editor)
        {
            foreach (var box in editor.SelectionBoxes(Slot.Index))
            {
                context.FillRectangle(SelectionBrush, box);
            }
        }

        // Lo que no se edita va atenuado, como en Word: el encabezado y el pie mientras se edita el cuerpo, y al revés.
        var inStory = _owner.Editor?.InHeaderFooter ?? false;
        using (context.PushOpacity(inStory || _owner.AsPrinted ? 1 : 0.6))
        {
            foreach (var item in page.Decorations)
            {
                (_owner.Editor?.Shown(item) ?? item).Draw(context);
            }
        }

        using (context.PushOpacity(inStory ? 0.5 : 1))
        {
            foreach (var item in page.Items)
            {
                (_owner.Editor?.Shown(item) ?? item).Draw(context);
            }
        }

        foreach (var (inline, box, items) in _owner.AsPrinted ? [] : page.Prompts)
        {
            context.DrawRectangle(null, PlaceholderPen, box);
            if (_owner.Editor?.IsWritingIn(Slot.Index, inline) != true)
            {
                foreach (var item in items)
                {
                    item.Draw(context);
                }
            }
        }

        if (inStory)
        {
            DrawStoryBorders(context, page, _owner.Editor!.Whole);
        }

        // La caja de la forma que se está dibujando.
        if (_owner.SketchOn(Slot.Index) is { } sketch)
        {
            context.DrawRectangle(new ImmutableSolidColorBrush(Color.FromArgb(0x22, 0x33, 0x88, 0xFF)), new Pen(new SolidColorBrush(Color.FromRgb(0x33, 0x66, 0xCC)), 1) { DashStyle = DashStyle.Dash }, sketch);
        }

        if (_owner.Editor is not { } current)
        {
            return;
        }

        foreach (var box in current.MatchBoxes(Slot.Index))
        {
            context.DrawRectangle(MatchBrush, MatchPen, box, 1.5, 1.5);
        }

        if (!_owner.AsPrinted)
        {
            DrawNotices(context, current);
        }

        foreach (var also in current.AlsoSelectedBoxes(Slot.Index))
        {
            context.DrawRectangle(null, ImageOutline, also);
        }

        if (current.CropOn(Slot.Index) is { } crop)
        {
            DrawCrop(context, crop, _owner.Zoom);
        }
        else if (!current.IsCropping && current.SelectedImageBox(Slot.Index) is { } image)
        {
            var turn = Matrix.CreateTranslation(-image.Center.X, -image.Center.Y) * Matrix.CreateRotation(current.SelectedImageAngle(Slot.Index) * Math.PI / 180)
                * Matrix.CreateTranslation(image.Center.X, image.Center.Y);
            using (context.PushTransform(turn))
            {
                context.DrawRectangle(null, ImageOutline, image);
                foreach (var (_, handle) in DocumentEditor.Handles(image))
                {
                    context.DrawRectangle(Brushes.White, ImageOutline, handle);
                }
            }
        }
        else if (_owner.Preedit.Length > 0 && current.CaretBox() is (var preeditPage, var at) && preeditPage == Slot.Index)
        {
            DrawPreedit(context, _owner.Preedit, at);
        }
        else if (_owner.CaretVisible && !current.HasSelection && current.CaretBox() is (var caretPage, var caret) && caretPage == Slot.Index)
        {
            context.FillRectangle(Brushes.Black, caret);
        }

        // Dónde caerá el texto que se arrastra.
        if (current.DropBox() is (var dropPage, var drop) && dropPage == Slot.Index)
        {
            context.FillRectangle(Brushes.DimGray, drop);
        }
    }

    /// <summary>
    /// La imagen que se recorta: entera, con lo que se quita oscurecido, y las marcas para arrastrar en las esquinas y los bordes de lo
    /// que queda.
    /// </summary>
    private static void DrawCrop(DrawingContext context, CropView crop, double zoom)
    {
        var (full, kept) = (crop.Full, crop.Kept);
        using var turn = context.PushTransform(crop.Turn);
        var center = full.Center;
        using (context.PushTransform(Matrix.CreateTranslation(-center.X, -center.Y) * Matrix.CreateScale(crop.FlipHorizontal ? -1 : 1, crop.FlipVertical ? -1 : 1) * Matrix.CreateTranslation(center.X, center.Y)))
        {
            (crop.Picture with { Box = full, Source = crop.Picture.Source with { Crop = null, Border = null }, Framed = null }).Draw(context);
        }

        var removed = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(kept));
        context.DrawGeometry(CropShade, null, removed);
        context.DrawRectangle(null, new ImmutablePen(Brushes.White, 1 / zoom), kept);

        // Las marcas miden lo mismo en pantalla con cualquier aumento, y caben en una imagen pequeña.
        var length = Math.Min(DocumentEditor.CropMark / zoom, Math.Min(kept.Width, kept.Height) / 3);
        var (wide, thin) = (new ImmutablePen(Brushes.White, 5.5 / zoom), new ImmutablePen(Brushes.Black, 3 / zoom));
        foreach (var pen in new[] { wide, thin })
        {
            var extra = pen == wide ? 1.2 / zoom : 0;
            void Mark(Point from, Point to)
            {
                var along = (to - from) / Math.Max(Point.Distance(from, to), 0.001) * extra;
                context.DrawLine(pen, from - along, to + along);
            }

            foreach (var (corner, x, y) in new[] { (kept.TopLeft, 1, 1), (kept.TopRight, -1, 1), (kept.BottomLeft, 1, -1), (kept.BottomRight, -1, -1) })
            {
                Mark(corner, corner + new Vector(x * length, 0));
                Mark(corner, corner + new Vector(0, y * length));
            }

            var half = length / 2;
            Mark(new Point(kept.Center.X - half, kept.Top), new Point(kept.Center.X + half, kept.Top));
            Mark(new Point(kept.Center.X - half, kept.Bottom), new Point(kept.Center.X + half, kept.Bottom));
            Mark(new Point(kept.Left, kept.Center.Y - half), new Point(kept.Left, kept.Center.Y + half));
            Mark(new Point(kept.Right, kept.Center.Y - half), new Point(kept.Right, kept.Center.Y + half));
        }
    }

    private static readonly ImmutableSolidColorBrush CropShade = new(Color.FromArgb(0x8C, 0x20, 0x24, 0x2B));

    /// <summary>Lo que solo sirve para trabajar y no sale al imprimir: marcas de formato, cambios, comentarios y faltas.</summary>
    private void DrawNotices(DrawingContext context, DocumentEditor current)
    {
        if (_owner.ShowFormattingMarks)
        {
            foreach (var (box, mark) in current.FormattingMarks(Slot.Index))
            {
                DrawFormattingMark(context, box, mark, _owner.Zoom);
            }
        }

        foreach (var bar in current.RevisionBars(Slot.Index))
        {
            context.FillRectangle(Brushes.DimGray, bar);
        }

        foreach (var box in current.CommentBoxes(Slot.Index))
        {
            context.FillRectangle(CommentBrush, box);
        }

        foreach (var (box, comment) in current.CommentMarkers(Slot.Index))
        {
            DrawCommentMarker(context, box, comment);
        }

        foreach (var box in current.MisspelledBoxes(Slot.Index))
        {
            context.DrawGeometry(null, SpellingPen, Wave(box));
        }
    }

    private static readonly ImmutablePen StoryPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x2B, 0x57, 0x9A)), 1, new ImmutableDashStyle([2, 2], 0));

    /// <summary>
    /// Línea discontinua bajo el encabezado y sobre el pie, con su nombre (Encabezado, Pie de página, de primera
    /// página o de página par), como en Word al editarlos.
    /// </summary>
    private static void DrawStoryBorders(DrawingContext context, LaidOutPage page, Document document)
    {
        var sections = document.SectionHeaders().Select(s => s.Section).ToList();
        var section = sections.Count > 1 ? $" - Sección {sections.IndexOf(page.Section) + 1} -" : string.Empty;
        FormattedText Label(string text) => new(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.White);
        void Tag(FormattedText label, double x, double y, bool footer)
        {
            var box = new Rect(x, footer ? y - label.Height - 4 : y, label.Width + 10, label.Height + 4);
            context.FillRectangle(StoryPen.Brush!, box);
            context.DrawText(label, new Point(box.Left + 5, box.Top + 2));
        }

        static string Name(HeaderSlot slot) => slot switch
        {
            HeaderSlot.FirstHeader => "Encabezado de primera página",
            HeaderSlot.EvenHeader => "Encabezado de página par",
            HeaderSlot.Header => "Encabezado",
            HeaderSlot.FirstFooter => "Pie de página de primera página",
            HeaderSlot.EvenFooter => "Pie de página de página par",
            _ => "Pie de página",
        };

        foreach (var footer in new[] { false, true })
        {
            var area = page.AreaOf(footer);
            var y = footer ? area.Top : area.Bottom;
            context.DrawLine(StoryPen, new Point(0, y), new Point(page.Size.Width, y));
            var slot = footer ? page.Footer.Slot : page.Header.Slot;
            Tag(Label(Name(slot) + section), page.Content.Left, y, footer);
            if (document.IsLinkedToPrevious(page.Section, slot))
            {
                var linked = Label("Igual que el anterior");
                Tag(linked, page.Content.Right - linked.Width - 10, y, footer);
            }
        }
    }

    /// <summary>Texto en composición sobre el cursor: fondo blanco, subrayado y el cursor al final, como en Word.</summary>
    /// <summary>Una marca de formato: punto, flecha, calderón o salto de línea, en un azul grisáceo que no se confunde con el texto.</summary>
    /// <summary>Con poco zoom, como en la vista dividida, las marcas no se encogen con la letra: siguen viéndose.</summary>
    private static void DrawFormattingMark(DrawingContext context, Rect box, DocumentEditor.FormattingMark mark, double zoom)
    {
        var pixel = 1 / Math.Max(zoom, 0.25);
        switch (mark)
        {
            case DocumentEditor.FormattingMark.Space:
                var radius = Math.Min(Math.Max(box.Height * 0.075, 1.3 * pixel), Math.Max(box.Width * 0.42, 0.9 * pixel));
                context.DrawEllipse(MarkBrush, null, box.Center, radius, radius);
                return;
            case DocumentEditor.FormattingMark.Tab:
                // En un hueco largo, como los de un índice, la flecha va en medio: a todo lo ancho taparía la página de rayas.
                var arrow = Math.Min(box.Width * 0.8, box.Height * 2.2) / 2;
                var pen = new ImmutablePen(MarkBrush, Math.Max(1.1, 1.3 * pixel));
                var head = Math.Clamp(3.2 * pixel, 3, box.Height * 0.3);
                var (from, to) = (box.Center - new Vector(arrow, 0), box.Center + new Vector(arrow, 0));
                context.DrawLine(pen, from, to);
                context.DrawLine(pen, to, to + new Vector(-head, -head));
                context.DrawLine(pen, to, to + new Vector(-head, head));
                return;
        }

        var size = Math.Clamp(Math.Max(box.Height * 0.72, 11 * pixel), 7, 30);
        var text = new FormattedText(mark == DocumentEditor.FormattingMark.LineBreak ? "\u21B5" : "\u00B6", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MarkFace, size, MarkBrush);
        context.DrawText(text, new Point(box.Left + 1, box.Top + ((box.Height - text.Height) / 2)));
    }

    private static readonly Typeface MarkFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);

    private static readonly ImmutableSolidColorBrush MarkBrush = new(Color.FromRgb(0x1D, 0x5F, 0xD6));

    /// <summary>Marca de un comentario en el margen: un globo con las iniciales de su autor.</summary>
    private static void DrawCommentMarker(DrawingContext context, Rect box, Comment comment)
    {
        var brush = comment.Done ? ResolvedMarkerBrush : CommentMarkerBrush;
        context.DrawRectangle(brush, null, box, 4, 4);
        context.DrawGeometry(brush, null, new PolylineGeometry([new Point(box.Left + 3, box.Bottom - 1), new Point(box.Left + 1, box.Bottom + 4), new Point(box.Left + 8, box.Bottom - 1)], true));
        var initials = comment.Initials is { Length: > 0 } own ? own : comment.Author is { Length: > 0 } author ? author[..1] : string.Empty;
        var label = new FormattedText(initials.Length > 2 ? initials[..2] : initials, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 9, Brushes.White);
        context.DrawText(label, new Point(box.Center.X - (label.Width / 2), box.Center.Y - (label.Height / 2)));
    }

    private static void DrawPreedit(DrawingContext context, string text, Rect caret)
    {
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            Math.Max(caret.Height * 0.75, 8),
            Brushes.Black);
        var top = caret.Top + ((caret.Height - formatted.Height) / 2);
        var box = new Rect(caret.Left, caret.Top, formatted.WidthIncludingTrailingWhitespace, caret.Height);
        context.FillRectangle(Brushes.White, box);
        context.DrawText(formatted, new Point(box.Left, top));
        context.DrawLine(new Pen(Brushes.Black, 1, DashStyle.Dash), box.BottomLeft, box.BottomRight);
        context.FillRectangle(Brushes.Black, new Rect(box.Right, caret.Top, caret.Width, caret.Height));
    }

    private void OnSlotChanged(object? sender, EventArgs e)
    {
        Resize();
        InvalidateVisual();
    }

    private void Resize()
    {
        Width = Slot.Page.Size.Width;
        Height = Slot.Page.Size.Height;
    }
}
