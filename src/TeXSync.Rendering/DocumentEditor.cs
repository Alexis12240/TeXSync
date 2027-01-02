using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Avalonia;
using TeXSync.Model;
using Image = TeXSync.Model.Image;

namespace TeXSync.Rendering;

/// <summary>Imagen o forma seleccionada: el párrafo que la contiene y su índice entre los elementos en línea.</summary>
internal sealed record ImageSelection(BlockPath Paragraph, int Inline);

/// <summary>Asa de una imagen seleccionada: el cuerpo (mover) o una esquina (redimensionar).</summary>
/// <summary>Cambios de orden de un objeto flotante, como en Organizar de Word.</summary>
public enum Arrangement
{
    BringForward,
    BringToFront,
    SendBackward,
    SendToBack,
}

internal enum ImageHandle
{
    Body,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>
/// Estado de edición sobre la vista de páginas: documento, cursor, selección, imagen seleccionada e historial.
/// Traduce gestos (clic, flechas, escritura, arrastre de asas) en ediciones del modelo y vuelve a paginar con
/// la caché, que solo maqueta los bloques que cambiaron. No depende de controles: se prueba sin ventana.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Lado de las asas de una imagen seleccionada, en DIP.</summary>
    public const double HandleSize = 8;

    private const int MaxUndo = 500;

    private LayoutCache _cache;

    /// <summary>De una posición del documento que se dio al crearlo a la misma con sus campos ya puestos.</summary>
    private readonly Func<TextPosition, TextPosition> _given;
    private readonly List<State> _undo = [];
    private readonly Stack<State> _redo = new();

    /// <summary>Las líneas de cada página por párrafo. Al editar casi todas las páginas siguen siendo las mismas.</summary>
    private readonly ConditionalWeakTable<LaidOutPage, Dictionary<BlockPath, List<TextPrimitive>>> _bodyLines = [];

    /// <summary>Lo mismo en el encabezado, el pie o la nota que se edita, por número de página.</summary>
    private readonly Dictionary<int, Dictionary<BlockPath, List<TextPrimitive>>> _storyLines = [];

    /// <summary>La página en la que se encontró el último párrafo que se buscó: el siguiente suele estar cerca.</summary>
    private int _nearPage;
    private (Document Document, List<int?> Ends)? _sections;
    private string? _lastEdit;
    private (State Start, IDrawn Image, ImageHandle Handle, Point From)? _drag;

    /// <summary>
    /// Lo que se guarda en el historial: el documento entero, el encabezado o pie que se editaba (<c>null</c> en el
    /// cuerpo) y dónde estaba el cursor.
    /// </summary>
    private sealed record State(Document Document, HeaderFooter? Story, TextPosition? Caret, TextPosition? Anchor, ImageSelection? Image, Note? Note = null);

    /// <param name="twin">Otro editor del mismo documento: comparten lo maquetado y las imágenes leídas, así que solo se hacen una vez.</param>
    public DocumentEditor(Document document, DocumentEditor? twin = null)
    {
        _cache = twin?._cache ?? new LayoutCache();

        // Un cuerpo sin texto editable (vacío, o solo con lo que se conserva) recibe un párrafo vacío al final para poder
        // escribir, como en Word, que lo añade igual al guardar.
        ArgumentNullException.ThrowIfNull(document);
        if (document.Start() is null)
        {
            document = document with { Blocks = document.Blocks.Add(new Paragraph(null, [new TextRun(string.Empty)])) };
        }

        (Document, Pages, _given) = Paginate(document);
        Whole = Document;
        Caret = Document.Start();
    }

    /// <summary>
    /// Texto que se edita: el documento o, al editar un encabezado o pie, un documento cuyo cuerpo es ese encabezado
    /// (<see cref="Editing.StoryDocument"/>). Las rutas del cursor y la selección son de este documento.
    /// </summary>
    public Document Document { get; private set; }

    /// <summary>Documento entero, con el encabezado o pie en edición ya en su sitio: el que se muestra y se guarda.</summary>
    public Document Whole { get; private set; }

    public ImmutableArray<LaidOutPage> Pages { get; private set; }

    /// <summary>Posición del cursor; <c>null</c> si el documento no tiene texto editable.</summary>
    public TextPosition? Caret
    {
        get => _caret;
        private set
        {
            // Mover el cursor olvida el formato elegido sin selección.
            if (value != _caret)
            {
                _pending = null;
            }

            _caret = value;
            _caretLine = null;
        }
    }

    private TextPosition? _caret;

    /// <summary>
    /// La línea a la que se llevó el cursor. Una misma posición puede estar en varias: el final de una y el comienzo de la siguiente, o
    /// los trozos de una fórmula partida. <c>null</c> si se llegó de otro modo; al volver a maquetar deja de valer.
    /// </summary>
    private TextPrimitive? _caretLine;

    /// <summary>Extremo fijo de la selección; igual al cursor o <c>null</c> si no hay selección.</summary>
    public TextPosition? Anchor { get; private set; }

    public ImageSelection? SelectedImage
    {
        get;
        private set
        {
            // Al elegir otra cosa se deja de recortar.
            IsCropping &= value is not null && value == field;
            field = value;
            _alsoSelected.Clear();
        }
    }

    /// <summary>Formas que se añadieron a la selección con Mayús y clic, además de <see cref="SelectedImage"/>.</summary>
    private readonly List<ImageSelection> _alsoSelected = [];

    /// <summary>Imágenes y formas seleccionadas: la primera y las añadidas con Mayús y clic.</summary>
    public IReadOnlyList<ImageSelection> SelectedDrawings => SelectedImage is { } first ? [first, .. _alsoSelected] : [];

    /// <summary>Imagen o forma seleccionada; <c>null</c> si no hay ninguna.</summary>
    public Inline? CurrentDrawing => SelectedImage is { } s && Document.ParagraphAt(s.Paragraph).Inlines.ElementAtOrDefault(s.Inline) is { } inline && IsDrawing(inline) ? inline : null;

    /// <summary>Colocación de la imagen o forma seleccionada; <c>null</c> si va en línea con el texto o no hay ninguna.</summary>
    public FloatingPlacement? CurrentPlacement => CurrentDrawing is { } drawing ? PageLayout.PlacementOf(drawing) : null;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public bool HasSelection => Anchor is { } a && Caret is { } c && a != c;

    /// <summary>¿Hay algo que copiar o cortar? Texto seleccionado, o una imagen o forma elegida.</summary>
    public bool CanCopy => HasSelection || SelectedImage is not null;

    /// <summary>La única imagen elegida, con sus bytes, para los programas que solo entienden un mapa de bits; <c>null</c> si no es eso.</summary>
    public Resource? SelectedPicture => SelectedDrawings.Count == 1 && CurrentDrawing is Image image ? Document.Resources.Find(image.ResourceId) : null;

    /// <summary>Se produce cuando cambia el documento (y por tanto las páginas).</summary>
    public event EventHandler? DocumentChanged;

    /// <summary>Se produce cuando cambian el cursor, la selección o la imagen seleccionada.</summary>
    public event EventHandler? SelectionChanged;

    // ---- Escritura ----

    public void Type(string text)
    {
        if (text.Length == 0 || Caret is null)
        {
            return;
        }

        EnterObject();

        var kind = text.Contains('\n', StringComparison.Ordinal) ? null : "type";
        var typedOne = text.Length == 1 && !HasSelection;
        if (Pending is not { } format || Document.FormatAt(Caret.Value) == format)
        {
            Edit(kind, (document, at) => document.InsertText(at, text));
        }
        else
        {
            // Formato elegido sin selección: lo lleva lo que se escribe a continuación, y sigue mientras se escriba.
            Edit(kind, (document, at) =>
            {
                var (inserted, end) = document.InsertText(at, text);
                return (inserted.SetFormat(at, end, format), end);
            });
            _pending = Caret is { } caret ? (caret, format) : null;
        }

        if (typedOne && AutoCorrecting)
        {
            Correct();
        }
    }

    /// <summary>Autocorrección al escribir (comillas, símbolos, rayas, mayúsculas y listas automáticas).</summary>
    public bool AutoCorrecting { get; set; } = true;

    /// <summary>
    /// Aplica la autocorrección tras el carácter recién escrito, como un paso propio del historial: Ctrl+Z justo
    /// después deshace la corrección y deja lo escrito, como en Word.
    /// </summary>
    private void Correct()
    {
        if (Caret is not { } caret || Document.BlockAt(caret.Paragraph) is not Paragraph paragraph)
        {
            return;
        }

        var text = paragraph.PlainText;
        if (ListMarker(text, caret.Offset) is { } numbered && Document.Styles.ListOf(paragraph) is null)
        {
            var start = caret with { Offset = 0 };
            var (removed, at) = Document.Delete(start, caret);
            Commit(null, removed.ToggleList(at, at, numbered), at, null, null);
            return;
        }

        // Una corrección puede dar pie a otra («uno--dos» lleva raya y mayúscula): todas van en un solo paso.
        var document = Document;
        for (var round = 0; round < 3 && AutoCorrect.After(text, caret.Offset) is { } fix && OnlyText(paragraph, fix.Start, caret.Offset); round++)
        {
            var (from, to) = (caret with { Offset = fix.Start }, caret with { Offset = fix.Start + fix.Length });
            var format = document.FormatAt(caret with { Offset = fix.Start + 1 });
            var (deleted, position) = document.Delete(from, to);
            var (inserted, end) = deleted.InsertText(position, fix.Text);
            document = inserted.SetFormat(position, end, format);
            if (Tracking)
            {
                document = document.MarkInserted(position, end, NewRevision(Wrapper.Insertion));
            }

            caret = caret with { Offset = caret.Offset - fix.Length + fix.Text.Length };
            paragraph = (Paragraph)document.BlockAt(caret.Paragraph);
            text = paragraph.PlainText;
        }

        if (!ReferenceEquals(document, Document))
        {
            Commit(null, document, caret, null, null);
        }
    }

    /// <summary>
    /// Lista automática: «1. », «1) » o «a) » al empezar un párrafo lo hacen numerado, y «- » o «* », de viñetas.
    /// Devuelve si es numerada, o <c>null</c> si el texto no es una marca de lista.
    /// </summary>
    private static bool? ListMarker(string text, int caret) => caret == text.Length ? text switch
    {
        "1. " or "1) " or "a) " => true,
        "- " or "* " => false,
        _ => null,
    } : null;

    /// <summary>¿Hay solo texto editable entre dos desplazamientos del párrafo (ni campos ni objetos)?</summary>
    private static bool OnlyText(Paragraph paragraph, int start, int end)
    {
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = inline.PlainText.Length;
            if (inline is not TextRun && position < end && position + length > start)
            {
                return false;
            }

            position += length;
        }

        return true;
    }

    /// <summary>Formato elegido sin selección para el texto que se escriba en el cursor.</summary>
    private (TextPosition At, RunFormat Format)? _pending;

    /// <summary>El formato pendiente, si el cursor sigue donde se eligió y no hay selección.</summary>
    private RunFormat? Pending => _pending is { } pending && Caret == pending.At && !HasSelection ? pending.Format : null;

    /// <summary>Cambia el formato pendiente del cursor (sin selección, como en Word).</summary>
    private void SetPending(Func<RunFormat, RunFormat> change)
    {
        if (Caret is { } caret)
        {
            _pending = (caret, change(CurrentFormat));
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Intro. En un elemento de lista vacío termina la lista en vez de crear otro, como en Word.</summary>
    public void Enter()
    {
        if (OnSlide)
        {
            // Con un objeto seleccionado, Intro pasa a escribir en él.
            EnterObject();
            return;
        }

        if (!HasSelection && Caret is { } caret && Document.ParagraphAt(caret.Paragraph) is var empty
            && empty.Inlines.All(i => i is TextRun { Text.Length: 0 }) && Document.Styles.ListOf(empty) is not null)
        {
            ChangeParagraphs((d, from, to) => d.RemoveList(from, to));
            return;
        }

        Edit(null, (document, at) => document.SplitParagraph(at));
    }

    /// <summary>Botones Viñetas y Numeración: pone o quita la lista en los párrafos de la selección o del cursor.</summary>
    public void ToggleList(bool numbered) => ChangeParagraphs((d, from, to) => d.ToggleList(from, to, numbered));

    /// <summary>Viñeta o formato de número de la biblioteca para la lista del cursor (o una nueva).</summary>
    public void SetListFormat(NumberFormat format, string text) => ChangeParagraphs((d, from, to) => d.SetListFormat(from, to, format, text));

    /// <summary>Sube o baja de nivel los elementos de lista de la selección o del cursor.</summary>
    public void ChangeListLevel(int delta) => ChangeParagraphs((d, from, to) => d.ChangeListLevel(from, to, delta));

    /// <summary>
    /// Tab o Mayús+Tab al comienzo de un elemento de lista (o con varios seleccionados): cambia su nivel como en
    /// Word. Devuelve <c>false</c> si no aplica y la tecla debe escribir una tabulación.
    /// </summary>
    public bool TabInList(bool back)
    {
        if (Caret is not { } caret || Document.Styles.ListOf(Document.ParagraphAt(caret.Paragraph)) is null
            || (!HasSelection && caret.Offset != 0) || (HasSelection && Anchor!.Value.Paragraph == caret.Paragraph))
        {
            return false;
        }

        ChangeListLevel(back ? -1 : 1);
        return true;
    }

    /// <summary>Lista del párrafo del cursor: <c>true</c> numerada, <c>false</c> de viñetas, <c>null</c> ninguna.</summary>
    public bool? CurrentList => Caret is { } caret && Document.Styles.ListOf(Document.ParagraphAt(caret.Paragraph)) is { } item
        && Document.Styles.Lists.GetValueOrDefault(item.List) is { } list
        ? list.IsNumbered(item.Level)
        : null;

    /// <summary>Salto de página manual en el cursor (Ctrl+Intro), como Insertar › Salto de página.</summary>
    public void PageBreak()
    {
        // En un encabezado o pie no hay saltos de página ni de sección, como en Word.
        if (_story is null && _note is null && !HasSlides)
        {
            Edit(null, (document, at) => document.Kind == DocumentKind.Presentation ? document.InsertSlide(at) : Break(document, at));
        }

        // Al final de un párrafo se sigue escribiendo en otro: la marca del que acaba en el salto se queda en la página de antes, como en Word.
        static (Document, TextPosition) Break(Document document, TextPosition at)
        {
            var (broken, caret) = document.InsertText(at, "\f");
            return caret.Offset == broken.ParagraphAt(caret.Paragraph).PlainText.Length ? broken.SplitParagraph(caret) : (broken, caret);
        }
    }

    /// <summary>Salto de sección en el cursor: la sección nueva empieza según <paramref name="start"/>.</summary>
    public void SectionBreak(SectionStart start)
    {
        if (_story is null && _note is null && !HasSlides)
        {
            Edit(null, (document, at) => document.InsertSectionBreak(at, start));
        }
    }

    /// <summary>Cambia la división con guiones de todo el documento, como un paso del historial.</summary>
    public void SetHyphenation(Hyphenation hyphenation)
    {
        CloseHeaderFooter();
        if (hyphenation != Document.Hyphenation)
        {
            Commit(null, Document with { Hyphenation = hyphenation }, Caret, Anchor, SelectedImage);
        }
    }

    /// <summary>Cambia la página de las secciones de la selección o de la del cursor, la de todas, o la de lo que sigue.</summary>
    /// <param name="binding">Encuadernación nueva, que es de todo el documento; <c>null</c> la deja igual.</param>
    public void SetPage(Func<PageSetup, PageSetup> change, PageScope scope = PageScope.Section, PageBinding? binding = null)
    {
        CloseHeaderFooter();
        if (Caret is not { } caret)
        {
            return;
        }

        // Todas las diapositivas de una presentación tienen el mismo tamaño.
        var document = Document with { Binding = binding ?? Document.Binding };
        var anchor = Anchor;
        if (scope == PageScope.Onwards && !HasSlides && caret.Paragraph.Steps.Length == 1)
        {
            // Lo que sigue pasa a otra sección, que empieza en una página nueva.
            (document, caret) = document.InsertSectionBreak(anchor is { } start && start < caret ? start : caret, SectionStart.NextPage);
            anchor = null;
        }

        var end = new TextPosition(BlockPath.Top(Math.Max(document.Blocks.Length - 1, 0)), 0);
        var (from, to) = scope == PageScope.Document || HasSlides ? (new TextPosition(BlockPath.Top(0), 0), end)
            : scope == PageScope.Onwards ? (caret, end) : (anchor ?? caret, caret);
        Commit(null, document.SetPage(from, to, change), caret, anchor, null);
    }

    /// <summary>Página de la sección del cursor.</summary>
    public PageSetup CurrentPage => Whole.PageOf(CurrentSection);

    /// <summary>Sección del cursor, o la del encabezado o pie en edición: el párrafo que la cierra; <c>null</c>, la última.</summary>
    private int? CurrentSection
    {
        get
        {
            if (_story is not null)
            {
                return Pages[_storyPage].Section;
            }

            var index = (_note is null ? Caret : _bodyCaret)?.Paragraph.Steps[0] ?? 0;
            if (_sections is not { } sections || !ReferenceEquals(sections.Document, Whole))
            {
                _sections = sections = (Whole, [.. Whole.SectionHeaders().Select(s => s.Section)]); // La regla lo pregunta cada vez que se dibuja.
            }

            return sections.Ends.Find(s => s is not { } last || last >= index);
        }
    }

    /// <summary>
    /// Inserta una imagen en línea en el cursor (sustituye la selección). Su tamaño es el natural según su
    /// resolución, reducido si no cabe en el ancho de la columna. Devuelve <c>false</c> si no es una imagen legible.
    /// </summary>
    public bool InsertImage(byte[] bytes, string contentType, string extension)
    {
        if (Caret is null)
        {
            return false;
        }

        Size size;
        using (var bitmap = Pictures.Decode(bytes))
        {
            if (bitmap is null)
            {
                return false;
            }

            size = Pictures.NaturalSize(bytes, bitmap);
        }

        var column = Pages.IsEmpty ? 6.5 * Units.DipPerInch : Pages[0].Content.Width;
        var scale = Math.Min(1, column / Math.Max(size.Width, 1));
        var resource = Pictures.WithPixels(new Resource(contentType, bytes));
        var (resources, id) = Document.Resources.Add(resource, resource.Vector is null ? extension : "png");
        var image = new Image(id, Length.FromInches(size.Width * scale / Units.DipPerInch), Length.FromInches(size.Height * scale / Units.DipPerInch));
        Edit(null, (document, at) => (document with { Resources = resources }).InsertInline(at, image));
        if (HasSlides && _story is null)
        {
            // Sale a la diapositiva como un objeto suyo: elegida, lista para moverla.
            var slide = CurrentSlide;
            if (Document.ObjectsOf(slide).LastOrDefault(o => o.Shape.Picture == id) is { Shape: not null } added)
            {
                SelectedImage = new ImageSelection(BlockPath.Top(slide), added.Inline);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        return true;
    }

    /// <summary>Pone, cambia o quita (<c>null</c>) la letra capital del párrafo del cursor, en el cuerpo.</summary>
    public void SetDropCap(DropCap? drop)
    {
        if (_story is not null || _note is not null || Caret is not { } caret)
        {
            return;
        }

        var (document, after) = Document.SetDropCap(caret, drop);
        if (!ReferenceEquals(document, Document))
        {
            Commit(null, document, after, null, null);
        }
    }

    /// <summary>
    /// Inserta una forma o un cuadro de texto flotante en el cursor (sustituye la selección) y la deja seleccionada,
    /// lista para moverla o cambiarle el tamaño.
    /// </summary>
    /// <summary>
    /// Dibuja una forma arrastrando, como en Word: la caja va de <paramref name="from"/> a <paramref name="to"/> (en la
    /// página <paramref name="page"/>) y la forma queda fija ahí en la página, anclada al párrafo de ese punto. Un clic sin
    /// arrastrar la pone con su tamaño de siempre; una línea va de un punto al otro.
    /// </summary>
    public void DrawShape(int page, Point from, Point to, Shape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        if (page < 0 || page >= Pages.Length)
        {
            return;
        }

        CloseHeaderFooter();
        var box = new Rect(from, to).Normalize();
        if (box.Width < 4 && box.Height < 4)
        {
            box = new Rect(from, new Size(Units.Dip(shape.Width), Units.Dip(shape.Height)));
        }

        static Length Inches(double dip) => Length.FromInches(dip / Units.DipPerInch);
        var line = shape.Geometry == ShapeGeometry.Line && shape.Paths.IsEmpty;
        var anchor = HitText(page, new Point(Pages[page].Content.X, Math.Clamp(box.Y, Pages[page].Content.Top, Pages[page].Content.Bottom - 1)));
        if (anchor is { } at && at.Paragraph.Steps.Length == 1)
        {
            (Caret, Anchor, SelectedImage) = (at, null, null);
        }

        var placement = (shape.Floating ?? new FloatingPlacement(AnchorFrame.Page, null, PositionAlignment.None, AnchorFrame.Page, null, PositionAlignment.None, TextWrap.InFrontOfText))
            with { HorizontalFrame = AnchorFrame.Page, OffsetX = Inches(box.X), AlignX = PositionAlignment.None, VerticalFrame = AnchorFrame.Page, OffsetY = Inches(box.Y), AlignY = PositionAlignment.None };
        InsertShape(shape with
        {
            Width = Inches(Math.Max(box.Width, line ? 0 : 8)),
            Height = Inches(Math.Max(box.Height, line ? 0 : 8)),
            FlipHorizontal = line && (to.X < from.X) != (to.Y < from.Y),
            Floating = placement,
        });
    }

    public void InsertShape(Shape shape)
    {
        if (Caret is null)
        {
            return;
        }

        if (HasSlides && _story is null)
        {
            AddObject(shape);
            return;
        }

        PreservedInline? inserted = null;
        Edit(null, (document, at) =>
        {
            var (changed, after) = document.InsertShape(at, shape);
            inserted = changed.ParagraphAt(after.Paragraph).Inlines.OfType<PreservedInline>().LastOrDefault(i => ReferenceEquals(i.Shape, shape));
            return (changed, after);
        });
        if (Caret is { } caret && inserted is not null && Document.ParagraphAt(caret.Paragraph).Inlines.IndexOf(inserted) is >= 0 and var index)
        {
            SelectedImage = new ImageSelection(caret.Paragraph, index);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Inserta una ecuación en el cursor (sustituye la selección). En un párrafo vacío es de bloque, centrada en
    /// su línea; dentro del texto va en línea, como al insertarla en Word.
    /// </summary>
    public void InsertEquation(string latex)
    {
        if (Caret is not { } caret)
        {
            return;
        }

        var display = Document.BlockAt(caret.Paragraph) is Paragraph { Inlines.IsEmpty: true };
        Edit(null, (document, at) => document.InsertInline(at, new Equation(latex, display)));
    }

    /// <summary>Ecuación que se dibuja en un punto de una página: su párrafo, su posición en él y su contenido.</summary>
    public (BlockPath Paragraph, int Inline, Equation Equation)? EquationAt(int page, Point point)
    {
        if (page < 0 || page >= Pages.Length
            || ItemsOf(page).OfType<EquationPrimitive>().LastOrDefault(e => e.Box.Contains(point)) is not { } hit)
        {
            return null;
        }

        var path = new BlockPath(hit.Path);
        return Document.ParagraphAt(path).Inlines[hit.Inline] is Equation equation ? (path, hit.Inline, equation) : null;
    }

    /// <summary>Cambia el LaTeX de una ecuación (un paso del historial). Vacía, la ecuación se borra.</summary>
    public void ReplaceEquation(BlockPath path, int inline, string latex)
    {
        var paragraph = Document.ParagraphAt(path);
        if (paragraph.Inlines[inline] is not Equation equation || equation.Latex == latex)
        {
            return;
        }

        var edited = string.IsNullOrWhiteSpace(latex)
            ? paragraph with { Inlines = paragraph.Inlines.RemoveAt(inline) }
            : paragraph.ReplaceInline(inline, equation with { Latex = latex });
        Commit(null, Document.ReplaceAt(path, edited), Caret ?? new TextPosition(path, 0), null, null);
    }

    public void Backspace()
    {
        if (SelectedImage is not null)
        {
            DeleteImage();
            return;
        }

        if (OnSlide)
        {
            return; // No hay texto que borrar: unir dos anclas uniría sus diapositivas.
        }

        if (ClearCellBlock())
        {
            return;
        }

        // Al comienzo de un elemento de lista, Retroceso quita primero el número, como en Word.
        if (!HasSelection && Caret is { Offset: 0 } caret && Document.Styles.ListOf(Document.ParagraphAt(caret.Paragraph)) is not null)
        {
            ChangeParagraphs((d, from, to) => d.RemoveList(from, to));
            return;
        }

        Edit(HasSelection ? null : "delete", (document, at) => HasSelection ? (document, at) : Tracking ? TrackedBackspace(document, at) : document.Backspace(at), inserts: false);
    }

    public void DeleteForward()
    {
        if (SelectedImage is not null)
        {
            DeleteImage();
            return;
        }

        if (OnSlide)
        {
            return; // No hay texto que borrar: unir dos anclas uniría sus diapositivas.
        }

        if (ClearCellBlock())
        {
            return;
        }

        Edit(HasSelection ? null : "delete", (document, at) => HasSelection ? (document, at) : Tracking ? TrackedDeleteForward(document, at) : document.DeleteForward(at), inserts: false);
    }

    public void ToggleFormat(FormatToggle format) =>
        Restyle(document => (from, to) => document.ToggleFormat(from, to, format), f => f.Set(format, !f.Has(format)));

    /// <summary>Aplica un tipo de letra a la selección.</summary>
    public void SetFont(string font) => Restyle(document => (from, to) => document.SetFont(from, to, font), f => f with { Font = font });

    /// <summary>Aplica un tamaño de letra, en puntos, a la selección.</summary>
    public void SetSize(double points) => Restyle(document => (from, to) => document.SetSize(from, to, points), f => f with { Size = Math.Clamp(points, 1, 1638) });

    /// <summary>Agranda o reduce un paso la letra de la selección, cada parte desde su propio tamaño (<see cref="Editing.StepFontSize"/>).</summary>
    public void StepFontSize(bool larger) => Restyle(
        document => (from, to) => document.StepFontSize(from, to, larger),
        f => f with { Size = Editing.NextFontSize(f.Size ?? CurrentParagraphStyle?.FontSize ?? Document.Styles.DefaultParagraph.FontSize, larger) });

    /// <summary>Color de fuente de la selección; <c>null</c> = automático.</summary>
    public void SetColor(string? color) => Restyle(document => (from, to) => document.SetColor(from, to, color), f => f with { Color = color });

    /// <summary>Borrar todo el formato de la selección o, sin selección, del párrafo y de lo que se escriba.</summary>
    public void ClearFormatting()
    {
        if (Caret is not { } caret)
        {
            return;
        }

        if (!HasSelection)
        {
            SetPending(_ => default);
        }

        var at = _pending;
        Commit(null, TrackFormat(Document.ClearFormatting(Anchor ?? caret, caret), Anchor ?? caret, caret), Caret, Anchor, null);
        _pending = at;
    }

    /// <summary>Ctrl+Espacio: quita el formato de letra de la selección, sin tocar el de los párrafos.</summary>
    public void ClearCharacterFormat() => Restyle(document => (from, to) => document.SetFormat(from, to, default), _ => default);

    /// <summary>
    /// Contorno de las letras (<c>null</c> lo quita): de todo el texto de la forma seleccionada (un WordArt) o del
    /// texto seleccionado.
    /// </summary>
    public void SetTextOutline(string? color)
    {
        if (!ChangeSelectedShape(shape => shape.RestyleText(f => f with { Outline = color })))
        {
            Restyle(document => (from, to) => document.SetOutline(from, to, color), f => f with { Outline = color });
        }
    }

    /// <summary>Relleno degradado de las letras hasta <paramref name="color"/> (<c>null</c> lo quita), como <see cref="SetTextOutline"/>.</summary>
    public void SetTextGradient(string? color)
    {
        if (!ChangeSelectedShape(shape => shape.RestyleText(f => f with { Gradient = color })))
        {
            Restyle(document => (from, to) => document.SetGradient(from, to, color), f => f with { Gradient = color });
        }
    }

    /// <summary>Activa o quita la sombra, el reflejo o el bisel de las letras, como <see cref="SetTextOutline"/>.</summary>
    public void SetTextEffect(TextEffects effect, bool on)
    {
        RunFormat Change(RunFormat f) => f with { Effects = on ? f.Effects | effect : f.Effects & ~effect };
        if (!ChangeSelectedShape(shape => shape.RestyleText(Change)))
        {
            Restyle(document => (from, to) => document.SetTextEffect(from, to, effect, on), Change);
        }
    }

    /// <summary>Iluminado alrededor de las letras (<c>null</c> lo quita), como <see cref="SetTextOutline"/>.</summary>
    public void SetTextGlow(string? color)
    {
        if (!ChangeSelectedShape(shape => shape.RestyleText(f => f with { Glow = color })))
        {
            Restyle(document => (from, to) => document.SetGlow(from, to, color), f => f with { Glow = color });
        }
    }

    /// <summary>Datos del gráfico seleccionado, o <c>null</c> si lo seleccionado no es un gráfico que se pueda cambiar.</summary>
    public Chart? CurrentChart => CurrentDrawing is PreservedInline { Shape.Chart: { Look: not { Fixed: true } } chart } ? chart : null;

    /// <summary>Cambia los datos, la clase o el título del gráfico seleccionado.</summary>
    public void SetChart(Chart chart)
    {
        ArgumentNullException.ThrowIfNull(chart);
        if (CurrentChart?.Fingerprint != chart.Fingerprint)
        {
            ChangeSelectedShape(shape => shape with { Chart = chart });
        }
    }

    /// <summary>Los textos que se pueden cambiar del SmartArt seleccionado, o <c>null</c> si lo seleccionado no es uno.</summary>
    public ImmutableArray<string>? CurrentDiagramText => CurrentDrawing is PreservedInline { Shape: { Diagram.IsEmpty: false } shape } ? shape.DiagramText : null;

    /// <summary>Se pueden añadir, quitar y cambiar de nivel elementos del SmartArt seleccionado.</summary>
    public bool CanChangeDiagramItems => CurrentDrawing is PreservedInline { Shape: { Diagram.IsEmpty: false } shape } && shape.CanChangeDiagramItems;

    /// <summary>
    /// Los elementos del SmartArt seleccionado como en su panel de texto (con su nivel), o <c>null</c> si lo
    /// seleccionado no es uno. Si no se pueden cambiar, una línea por texto, de nivel 0.
    /// </summary>
    public ImmutableArray<DiagramLine>? CurrentDiagramLines => CurrentDrawing is PreservedInline { Shape: { Diagram.IsEmpty: false } shape }
        ? shape.CanChangeDiagramItems ? shape.DiagramLines : [.. shape.DiagramText.Select((t, i) => new DiagramLine(i, 0, t))]
        : null;

    /// <summary>El nivel más hondo de los elementos del SmartArt seleccionado (0 si son de uno solo).</summary>
    public int CurrentDiagramDepth => CurrentDrawing is PreservedInline { Shape: { DiagramOutline.IsEmpty: false } shape } ? shape.DiagramOutline.Max(n => n.Level) : 0;

    /// <summary>
    /// Cambia los textos del SmartArt seleccionado, en el orden de <see cref="CurrentDiagramText"/>. Si se pueden añadir
    /// y quitar elementos (<see cref="CanChangeDiagramItems"/>) y son de un nivel, uno por texto: los vacíos se quitan.
    /// </summary>
    public void SetDiagramText(IReadOnlyList<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var current = CurrentDiagramLines ?? [];
        SetDiagramLines(texts.Count == current.Length || !current.All(l => l.Level == 0)
            ? [.. texts.Select((t, i) => new DiagramLine(i < current.Length ? i : null, i < current.Length ? current[i].Level : 0, t))]
            : [.. texts.Where(t => t.Length > 0).Select((t, i) => new DiagramLine(i < current.Length ? i : null, 0, t))]);
    }

    /// <summary>
    /// Cambia los elementos del SmartArt seleccionado, como en su panel de texto de Word: si se pueden cambiar, los vacíos
    /// se quitan y los demás quedan con su nivel; si no, solo cambia el texto de cada uno.
    /// </summary>
    public void SetDiagramLines(IReadOnlyList<DiagramLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (CurrentDiagramLines is not { } current || current.SequenceEqual(lines))
        {
            return;
        }

        if (CanChangeDiagramItems)
        {
            var kept = lines.Where(l => l.Text.Length > 0).ToList();
            if (kept.Count > 0)
            {
                ChangeSelectedShape(shape => shape.WithDiagramLines(kept));
            }
        }
        else if (lines.Count == current.Length)
        {
            ChangeSelectedShape(shape => shape.WithDiagramText([.. lines.Select(l => l.Text)]));
        }
    }

    /// <summary>Curvado del texto de la forma seleccionada (Transformar de WordArt).</summary>
    public void SetTextWarp(TextWarp warp) => ChangeSelectedShape(shape => shape with { Warp = warp, WarpCurves = [], WarpAdjusts = [] });

    /// <summary>Curvado del texto de la forma seleccionada, o <c>null</c> si no hay una.</summary>
    public TextWarp? CurrentWarp => CurrentDrawing is PreservedInline { Shape: { } shape } ? shape.Warp : null;

    /// <summary>La forma en cuyo texto está el cursor; <c>null</c> si no está en una o si hay algo seleccionado.</summary>
    public Shape? WrittenShape => SelectedImage is null && Caret is { } caret ? Document.ShapeAround(caret.Paragraph) : null;

    /// <summary>Del texto de una forma se pasa a tenerla seleccionada.</summary>
    public void SelectWrittenShape()
    {
        if (WrittenShape is not null && Document.StoryOf(Caret!.Value.Paragraph) is [.. var outside, var inline, _])
        {
            SelectedImage = new ImageSelection(new BlockPath([.. outside]), inline);
            Anchor = null;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>La primera forma suelta de la selección que se puede pintar o, escribiendo en una, esa; <c>null</c> si no hay ninguna.</summary>
    public Shape? CurrentPaint => CurrentDrawing is PreservedInline { Shape: { IsDrawnWhole: false } shape }
        ? shape.Leaves().FirstOrDefault(ShapePaint.CanFill) ?? shape.Leaves().FirstOrDefault(s => s.Picture is null && !s.IsDrawnWhole)
        : WrittenShape is { Picture: null, IsDrawnWhole: false } written ? written : null;

    /// <summary>Cambia el relleno o el contorno de todas las formas seleccionadas, que lo siguen estando, o el de aquella en la que se escribe.</summary>
    public void PaintShapes(Func<Shape, Shape> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (SelectedImage is null)
        {
            if (CurrentPaint is not null)
            {
                Commit(null, Document.ChangeShapeAround(Caret!.Value.Paragraph, change), Caret, Anchor, null);
            }

            return;
        }

        ChangeSelected(d => d is PreservedInline { Shape: { } shape } drawing && change(shape) is var changed && !Equals(changed, shape) ? drawing with { Shape = changed } : d);
    }

    /// <summary>Cambia los dibujos elegidos en un paso del historial; siguen elegidos.</summary>
    private void ChangeSelected(Func<Inline, Inline> change)
    {
        if (SelectedImage is not { } selected)
        {
            return;
        }

        var document = Document;
        foreach (var one in SelectedDrawings)
        {
            var paragraph = document.ParagraphAt(one.Paragraph);
            var drawing = paragraph.Inlines[one.Inline];
            if (change(drawing) is var changed && !Equals(changed, drawing))
            {
                document = document.ReplaceAt(one.Paragraph, paragraph.ReplaceInline(one.Inline, changed));
            }
        }

        if (!ReferenceEquals(document, Document))
        {
            ImageSelection[] others = [.. _alsoSelected];
            Commit(null, document, Caret, Anchor, selected);
            _alsoSelected.AddRange(others);
        }
    }

    /// <summary>Cambia la forma seleccionada (no la que se edita por dentro); falso si no hay una.</summary>
    private bool ChangeSelectedShape(Func<Shape, Shape> change)
    {
        if (SelectedImage is not { } selected || CurrentDrawing is not PreservedInline { Shape: { } shape } drawing)
        {
            return false;
        }

        var changed = change(shape);
        if (!Equals(changed, shape))
        {
            var paragraph = Document.ParagraphAt(selected.Paragraph);
            Commit(null, Document.ReplaceAt(selected.Paragraph, paragraph.ReplaceInline(selected.Inline, drawing with { Shape = changed })), Caret, Anchor, selected);
        }

        return true;
    }

    /// <summary>Resalta la selección; <c>null</c> quita el resaltado.</summary>
    public void SetHighlight(string? highlight) => Restyle(document => (from, to) => document.SetHighlight(from, to, highlight), f => f with { Highlight = highlight });

    /// <summary>Cambia el formato de letra de la selección, o el que tendrá lo que se escriba (cuadro Fuente, tipos de subrayado).</summary>
    public void ChangeFormat(Func<RunFormat, RunFormat> change) => Restyle(document => (from, to) => document.ChangeFormat(from, to, change), change);

    /// <summary>Cambia las mayúsculas de la selección (botón Aa); sin selección, no hace nada.</summary>
    public void ChangeCase(TextCase kind)
    {
        if (Selection() is ({ } from, { } to) && from != to)
        {
            Commit(null, Document.ChangeCase(from, to, kind), Caret, Anchor, null);
        }
    }

    /// <summary>Inserta un símbolo en el cursor (sustituye la selección), como un paso del historial.</summary>
    public void InsertSymbol(string symbol) => Edit(null, (document, at) => document.InsertText(at, symbol));

    /// <summary>
    /// Inserta la fecha y hora de <paramref name="now"/> con una imagen de formato de Word; con <paramref name="field"/>,
    /// como campo DATE que Word pone al día al abrir.
    /// </summary>
    public void InsertDate(DateTime now, string picture, System.Globalization.CultureInfo culture, bool field) =>
        Edit(null, (document, at) =>
        {
            var text = DateFormats.Format(now, picture, culture);
            return field
                ? document.InsertInline(at, new TextRun(text, document.FormatAt(at)) { Field = DateFormats.Field(picture) })
                : document.InsertText(at, text);
        });

    /// <summary>Formato del texto en el cursor (el del carácter anterior), para mostrarlo en la cinta.</summary>
    public RunFormat CurrentFormat => Pending ?? (Caret is { } caret ? Document.FormatAt(caret) : default);

    /// <summary>Alinea los párrafos de la selección o el del cursor.</summary>
    public void SetAlignment(ParagraphAlignment alignment) => ChangeParagraphs((d, from, to) => d.SetAlignment(from, to, alignment));

    /// <summary>Bordes de los párrafos seleccionados (o del cursor).</summary>
    public void SetParagraphBorders(BorderPreset preset) => ChangeParagraphs((d, from, to) => d.SetParagraphBorders(from, to, preset));

    /// <summary>Sombreado de los párrafos seleccionados (o del cursor); <c>null</c> lo quita.</summary>
    public void SetParagraphShading(string? color) => ChangeParagraphs((d, from, to) => d.SetParagraphShading(from, to, color));

    /// <summary>Cambia el espaciado o la sangría de los párrafos de la selección o del cursor.</summary>
    /// <param name="alignment">Alineación que se aplica a la vez, en el mismo paso de deshacer (cuadro Párrafo).</param>
    public void FormatParagraphs(Func<ParagraphStyle, ParagraphFormat, ParagraphFormat> change, ParagraphAlignment? alignment = null) =>
        ChangeParagraphs((d, from, to) =>
        {
            var formatted = d.FormatParagraphs(from, to, change);
            return alignment is { } a ? formatted.SetAlignment(from, to, a) : formatted;
        });

    /// <summary>Aplica un estilo de párrafo a los párrafos de la selección o al del cursor.</summary>
    public void SetStyle(string? styleId) => ChangeParagraphs((d, from, to) => d.SetStyle(from, to, styleId));

    private void ChangeParagraphs(Func<Document, TextPosition, TextPosition, Document> change)
    {
        if (OnSlide)
        {
            // En una diapositiva se da formato al texto del objeto seleccionado.
            if (ObjectText() is ({ } first, { } last))
            {
                Commit(null, change(Document, first, last), Caret, null, SelectedImage);
            }

            return;
        }

        if (Caret is { } caret)
        {
            var changed = change(Document, Anchor ?? caret, caret);
            Commit(null, Tracking ? changed.MarkParagraphChanges(Document, Anchor ?? caret, caret, NewRevision(Wrapper.Formatting)) : changed, Caret, Anchor, null);
        }
    }

    /// <summary>Alineación del párrafo del cursor (la directa o la de su estilo).</summary>
    public ParagraphAlignment? CurrentAlignment => Caret is { } caret && Document.ParagraphAt(caret.Paragraph) is var paragraph
        ? paragraph.Alignment ?? Document.Styles.Resolve(paragraph.StyleId).Alignment
        : null;

    /// <summary>Estilo resuelto del párrafo del cursor.</summary>
    public ParagraphStyle? CurrentParagraphStyle => Caret is { } caret ? Document.Styles.Resolve(Document.ParagraphAt(caret.Paragraph)) : null;

    /// <summary>Formato resuelto de cada párrafo de la selección (o del cursor); vacío sin cursor.</summary>
    public IReadOnlyList<ParagraphStyle> SelectedParagraphStyles => Caret is { } caret
        ? [.. Document.SelectedParagraphs(Anchor ?? caret, caret).Select(Document.Styles.Resolve)]
        : [];

    /// <param name="pending">Cambio del formato pendiente cuando no hay selección.</param>
    private void Restyle(Func<Document, Func<TextPosition, TextPosition, Document>> change, Func<RunFormat, RunFormat> pending)
    {
        if (OnSlide)
        {
            if (ObjectText() is ({ } first, { } last))
            {
                Commit(null, change(Document)(first, last), Caret, null, SelectedImage);
            }

            return;
        }

        if (Selection() is not ({ } from, { } to) || from == to)
        {
            SetPending(pending);
            return;
        }

        Commit(null, TrackFormat(change(Document)(from, to), from, to), Caret, Anchor, null);
    }

    /// <summary>Texto seleccionado (para copiar).</summary>
    /// <remarks>De un bloque de celdas, una línea por fila con las celdas separadas por tabuladores.</remarks>
    public string SelectedText() =>
        SelectedCellBlock is { } cells ? Document.CopyCells(cells).PlainText
        : Selection() is ({ } from, { } to) ? Document.TextBetween(from, to) : string.Empty;

    /// <summary>Selección con su formato, para copiarla; <c>null</c> si no hay selección. Un bloque de celdas va como tabla.</summary>
    /// <remarks>Las imágenes y formas elegidas van en un párrafo, para pegarlas dentro de otro.</remarks>
    public Clipping? SelectedClipping() =>
        SelectedImage is not null ? new Clipping([new Paragraph(null, [.. SelectedDrawings.Select(d => Document.ParagraphAt(d.Paragraph).Inlines[d.Inline])])]) { Styles = Document.Styles, Resources = Document.Resources, Source = Document.Source }
        : SelectedCellBlock is { } cells ? Document.CopyCells(cells)
        : Selection() is ({ } from, { } to) && from != to ? Document.Copy(from, to) : null;

    /// <summary>
    /// Pega un trozo con formato en el cursor (sustituye la selección), como un paso del historial. Un bloque de celdas
    /// pegado sobre otro empieza en su primera celda; <paramref name="table"/> dice cómo entra una tabla en otra.
    /// </summary>
    public void Paste(Clipping clipping, TablePaste table = TablePaste.Overwrite)
    {
        clipping = Pictures.WithPixels(clipping, Document.Resources) with { WithComments = clipping.WithComments && _story is null && _note is null };
        if (clipping.Blocks is [Table] && SelectedCellBlock is { } cells)
        {
            var model = (Table)Document.BlockAt(cells.Table);
            var row = model.Rows[cells.FirstRow];
            var cell = Enumerable.Range(0, row.Cells.Length).FirstOrDefault(i => Editing.StartColumnOf(row, i + 1) > cells.FirstColumn);
            var first = new TextPosition(new BlockPath([.. cells.Table.Steps, cells.FirstRow, cell, 0]), 0);
            var (document, caret) = Document.Paste(Clamp(first), clipping, table);
            Commit(null, document, caret, null, null);
            return;
        }

        Edit(null, (document, at) => document.Paste(at, clipping, table));
    }

    public void Undo()
    {
        if (_undo.Count == 0)
        {
            return;
        }

        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Push(Snapshot());
        _lastEdit = null;
        Apply(previous);
    }

    public void Redo()
    {
        if (_redo.Count == 0)
        {
            return;
        }

        _undo.Add(Snapshot());
        _lastEdit = null;
        Apply(_redo.Pop());
    }

    // ---- Cursor y selección ----

    /// <summary>El bloque del cuerpo en el que está el cursor o lo elegido; <c>null</c> fuera del cuerpo.</summary>
    public int? BodyBlock => _story is null && _note is null && (SelectedImage?.Paragraph ?? Caret?.Paragraph) is { } path ? path.Steps[0] : null;

    /// <summary>Pone el cursor en un bloque del cuerpo, detrás de <paramref name="before"/> si está en su texto o, si no, al final.</summary>
    public void PlaceCaret(int block, string before)
    {
        if (_story is not null || _note is not null || block < 0 || block >= Document.Blocks.Length || Document.Blocks[block] is not Paragraph paragraph)
        {
            return;
        }

        var text = paragraph.PlainText;
        var offset = before.Length == 0 ? 0 : text.Length;
        for (var length = Math.Min(before.Length, 24); length > 1; length--)
        {
            if (text.IndexOf(before[^length..], StringComparison.Ordinal) is >= 0 and var at)
            {
                offset = at + length;
                break;
            }
        }

        SetCaret(new TextPosition(BlockPath.Top(block), offset), extend: false);
    }

    /// <summary>Selecciona todo el contenedor del cursor (el cuerpo o la celda).</summary>
    public void SelectAll()
    {
        if (Caret is not { } caret)
        {
            return;
        }

        if (OnSlide)
        {
            SelectObjects();
            return;
        }

        var container = Document.ContainerOf(caret.Paragraph);
        var paragraphs = Enumerable.Range(0, container.Length).Where(i => container[i] is Paragraph).ToList();
        if (paragraphs.Count == 0)
        {
            return;
        }

        var last = caret.Paragraph.WithIndex(paragraphs[^1]);
        SetCaret(new TextPosition(last, Document.BlockAt(last).PlainText.Length), extend: false);
        Anchor = new TextPosition(caret.Paragraph.WithIndex(paragraphs[0]), 0);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Mueve el cursor un carácter (o una palabra) a la izquierda o la derecha, pasando de párrafo.</summary>
    public void MoveHorizontal(int direction, bool extend, bool word = false)
    {
        if (Caret is not { } caret)
        {
            return;
        }

        if (!extend && HasSelection)
        {
            // Sin Mayús, una flecha contrae la selección hacia su lado.
            var (from, to) = Selection()!.Value;
            SetCaret(direction < 0 ? from : to, extend: false);
            return;
        }

        var text = Document.BlockAt(caret.Paragraph).PlainText;
        var offset = caret.Offset + direction;
        if (offset >= 0 && offset <= text.Length)
        {
            if (word)
            {
                offset = WordBoundary(text, caret.Offset, direction);
            }

            SetCaret(caret with { Offset = offset }, extend);
            return;
        }

        var paragraphs = Document.StoryParagraphs(caret.Paragraph).ToList();
        var index = paragraphs.IndexOf(caret.Paragraph) + direction;
        if (index >= 0 && index < paragraphs.Count)
        {
            var target = paragraphs[index];
            SetCaret(new TextPosition(target, direction > 0 ? 0 : Document.BlockAt(target).PlainText.Length), extend);
        }
    }

    /// <summary>
    /// Mueve el cursor a la línea de arriba o de abajo, lo más cerca posible de su posición horizontal, como en Word:
    /// primero dentro de su celda; desde el borde de una celda, a la fila siguiente (o anterior) de la tabla; y si no
    /// hay, fuera de ella. Entre las líneas candidatas manda la más cercana en vertical y, de las que están a esa
    /// altura (celdas o columnas vecinas), la más cercana en horizontal.
    /// </summary>
    public void MoveVertical(int direction, bool extend)
    {
        if (OnSlide)
        {
            GoToSlide(CurrentSlide + direction);
            return;
        }

        if (CaretBox() is not (var page, var box))
        {
            return;
        }

        var x = box.X;
        var caret = Caret!.Value.Paragraph;
        var story = Document.StoryOf(caret);
        var cell = Document.CellAt(caret);
        Func<BlockPath, bool>[] tiers =
        [
            path => cell is not null && path.SameContainer(caret),
            path => cell is var (table, row, _) && Inside(path, table)
                && (direction > 0 ? path.Steps[table.Steps.Length] > row : path.Steps[table.Steps.Length] < row),
            path => cell is not var (table, _, _) || !Inside(path, table),
        ];

        foreach (var tier in tiers)
        {
            for (var p = page; p >= 0 && p < Pages.Length; p += direction)
            {
                var height = Pages[p].Size.Height;
                var candidates = LinesOn(p)
                    .Where(l => Document.StoryOf(l.Key).AsSpan().SequenceEqual(story.AsSpan()) && tier(l.Key))
                    .SelectMany(l => l.Value)
                    .Where(l => p != page || (direction < 0 ? l.Bounds.Bottom <= box.Top + 0.5 : l.Bounds.Top >= box.Bottom - 0.5))
                    .ToList();
                if (candidates.Count == 0)
                {
                    continue;
                }

                // En una tabla se elige la fila más cercana y en ella la celda de esa posición horizontal; fuera, las
                // líneas a la altura de la más cercana.
                var nearest = candidates.MinBy(l => Gap(l.Bounds))!;
                var best = (Document.CellAt(new BlockPath(nearest.Path)) is var (table, row, _)
                        ? candidates.Where(l => Inside(new BlockPath(l.Path), table) && l.Path[table.Steps.Length] == row)
                        : candidates.Where(l => l.Bounds.Top < nearest.Bounds.Bottom && l.Bounds.Bottom > nearest.Bounds.Top))
                    .MinBy(l => (HorizontalDistance(l.Box, x), Gap(l.Bounds)))!;
                SetCaret(new TextPosition(new BlockPath(best.Path), best.OffsetAt(x)), extend, best);
                return;

                // Distancia vertical hasta la línea, en la misma página o desde el borde de la siguiente.
                double Gap(Rect line) => p == page
                    ? (direction < 0 ? box.Top - line.Bottom : line.Top - box.Bottom)
                    : (direction < 0 ? height - line.Bottom : line.Top);
            }
        }

        static bool Inside(BlockPath path, BlockPath table) =>
            path.Steps.Length > table.Steps.Length + 2 && path.Steps.AsSpan()[..table.Steps.Length].SequenceEqual(table.Steps.AsSpan());
    }

    /// <summary>Inicio o final de la línea del cursor.</summary>
    public void MoveToLineEdge(bool end, bool extend)
    {
        if (CaretLine() is (_, { } line))
        {
            SetCaret(Caret!.Value with { Offset = end ? line.Last : line.First }, extend, line);
        }
    }

    /// <summary>Inicio o final del documento (Ctrl+Inicio, Ctrl+Fin).</summary>
    public void MoveToDocumentEdge(bool end, bool extend)
    {
        var paragraphs = Caret is { } caret ? Document.StoryParagraphs(caret.Paragraph) : Document.Paragraphs();
        var target = end ? paragraphs.LastOrDefault() : paragraphs.FirstOrDefault();
        if (target is not null)
        {
            SetCaret(new TextPosition(target, end ? Document.BlockAt(target).PlainText.Length : 0), extend);
        }
    }

    /// <summary>
    /// Clic en una página: selecciona una imagen o coloca el cursor (con Mayús, extiende la selección). Con
    /// <paramref name="clicks"/> = 2 selecciona la palabra y con 3 el párrafo, como en Word; al arrastrar después, la
    /// selección crece de palabra en palabra o de párrafo en párrafo.
    /// </summary>
    public ImageHandle? Press(int page, Point point, bool extend, int clicks = 1)
    {
        _unit = null;
        if (PressCrop(page, point))
        {
            return null;
        }

        if (!extend && PressEdge(page, point))
        {
            return null;
        }

        if (!extend)
        {
            SwitchNoteAt(page, point);
        }

        if (clicks > 1 && !extend && SelectedImage is null && HitImage(page, point).Image is null
            && (_story is null || PressStory(page, point)) && CharAt(page, point) is { } hit)
        {
            _drag = null;
            var unit = UnitAt(hit, clicks >= 3);
            _unit = (unit, clicks >= 3);
            SetCaret(unit.From, extend: false);
            SetCaret(unit.To, extend: true);
            return null;
        }

        // Sobre la selección, el clic puede empezar a arrastrarla; si no se mueve, al soltar pone el cursor.
        if (clicks == 1 && !extend && !Tracking && SelectedCellBlock is null && SelectedImage is null && HasSelection
            && HitImage(page, point).Image is null && SelectionBoxes(page).Any(b => b.Contains(point)) && HitText(page, point) is { } click)
        {
            _drag = null;
            _textDrag = new TextDrag(point, click, false, null);
            return null;
        }

        return PressOnce(page, point, extend);
    }

    /// <summary>Arrastre de la selección: dónde empezó, el clic, si ya se movió y dónde caería.</summary>
    private sealed record TextDrag(Point Start, TextPosition Click, bool Moving, TextPosition? Target);

    private TextDrag? _textDrag;

    /// <summary>Dónde caería lo que se trae arrastrando desde otra vista.</summary>
    private TextPosition? _dropAt;

    /// <summary>Se pulsó sobre la selección y no se ha soltado: puede ser para arrastrarla.</summary>
    public bool HoldsSelection => _textDrag is not null;

    /// <summary>Enseña dónde caería lo que se trae; <c>null</c>, en ningún sitio.</summary>
    public void DropOver((int Page, Point Point)? at)
    {
        _dropAt = at is var (page, point) ? HitText(page, point) : null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Pone el cursor donde se suelta lo que se trae; <c>false</c> si ahí no hay texto.</summary>
    public bool CaretToDrop()
    {
        if (_dropAt is not { } target)
        {
            return false;
        }

        (_dropAt, SelectedImage) = (null, null);
        SetCaret(target, extend: false);
        return true;
    }

    /// <summary>Página y rectángulo de dónde caería el texto arrastrado, para dibujarlo; <c>null</c> sin arrastre.</summary>
    public (int Page, Rect Box)? DropBox() =>
        (_textDrag is { Moving: true, Target: var moving } ? moving : _dropAt) is { } target && CaretLine(target) is (var page, { } line)
            ? (page, new Rect(line.XOf(target.Offset), line.Origin.Y, 1.5, line.Line.Height))
            : null;

    /// <summary>Palabra o párrafo que se seleccionó con doble o triple clic, para extender por unidades al arrastrar.</summary>
    private ((TextPosition From, TextPosition To) Range, bool Paragraph)? _unit;

    /// <summary>
    /// Palabra (con los espacios que la siguen, como en Word) o párrafo entero que contiene una posición. Fuera de
    /// una palabra, la racha de espacios o de signos en la que cae.
    /// </summary>
    private (TextPosition From, TextPosition To) UnitAt(TextPosition at, bool paragraph)
    {
        var text = Document.BlockAt(at.Paragraph).PlainText;
        if (paragraph)
        {
            return (at with { Offset = 0 }, at with { Offset = text.Length });
        }

        if (text.Length == 0)
        {
            return (at, at);
        }

        // El carácter bajo el clic: el siguiente al cursor o, al final del párrafo, el anterior.
        var i = Math.Clamp(at.Offset < text.Length ? at.Offset : at.Offset - 1, 0, text.Length - 1);
        var kind = CharKind(text[i]);
        var (start, end) = (i, i + 1);
        while (start > 0 && CharKind(text[start - 1]) == kind)
        {
            start--;
        }

        while (end < text.Length && CharKind(text[end]) == kind)
        {
            end++;
        }

        if (kind == 0)
        {
            while (end < text.Length && text[end] == ' ')
            {
                end++;
            }
        }

        return (at with { Offset = start }, at with { Offset = end });
    }

    /// <summary>Clase de carácter para las palabras: 0 letra o número, 1 espacio, 2 signo, 3 objeto o control.</summary>
    private static int CharKind(char c) =>
        char.IsLetterOrDigit(c) || c is '\'' or '\u2019' or '_' ? 0 : c is ' ' or '\t' or '\u00A0' ? 1 : char.IsControl(c) || c == '\uFFFC' ? 3 : 2;

    /// <summary>
    /// Clic derecho, antes del menú contextual: sobre la selección o la imagen seleccionada no cambia nada, para
    /// actuar sobre ellas; fuera, es un clic normal (mueve el cursor o selecciona la imagen), como en Word.
    /// </summary>
    public void PressSecondary(int page, Point point)
    {
        if (page < 0 || page >= Pages.Length || SelectionBoxes(page).Any(b => b.Contains(point))
            || (SelectedImageBox(page) is { } image && image.Inflate(2).Contains(point)))
        {
            return;
        }

        // Los bordes de una tabla se arrastran con el otro botón: con este, lo que cuenta es su celda.
        _unit = null;
        SwitchNoteAt(page, point);
        PressOnce(page, point, extend: false);
        EndDrag();
    }

    private ImageHandle? PressOnce(int page, Point point, bool extend)
    {
        // Editando un encabezado o pie, un clic en el cuerpo no hace nada y uno en otro encabezado o pie pasa a él.
        if (_story is not null && !PressStory(page, point))
        {
            return null;
        }

        // Con Mayús, una forma más se añade a la selección (o se quita), para agruparlas.
        if (extend && SelectedImage is { } selected && HitImage(page, point) is ({ } other, var with))
        {
            var added = new ImageSelection(new BlockPath(other.Path), other.Inline);
            if (added != selected && !_alsoSelected.Remove(added))
            {
                _alsoSelected.Add(added);
            }

            _drag = null;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            return with;
        }

        if (!extend && HitImage(page, point) is ({ } image, var handle))
        {
            SelectedImage = new ImageSelection(new BlockPath(image.Path), image.Inline);
            Anchor = null;
            _drag = (Snapshot(), image, handle, point);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            return handle;
        }

        _drag = null;
        if (HitText(page, point, out var line) is { } position)
        {
            SelectedImage = null;
            SetCaret(position, extend, line);
        }

        return null;
    }

    /// <summary>Arrastre con el botón pulsado: mueve o redimensiona la imagen, o extiende la selección.</summary>
    public void Drag(int page, Point point)
    {
        if (ReadOnly && (_textDrag ?? (object?)_edgeDrag ?? _drag) is not null)
        {
            return;
        }

        if (DragCrop(page, point))
        {
            return;
        }

        if (_textDrag is { } text)
        {
            var moved = point - text.Start;
            if (text.Moving || Math.Abs(moved.X) + Math.Abs(moved.Y) > 4)
            {
                _textDrag = text with { Moving = true, Target = HitText(page, point) };
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        if (_edgeDrag is not null)
        {
            DragEdge(point);
            return;
        }

        if (_drag is { } drag)
        {
            DragImage(drag.Start, drag.Image, drag.Handle, point - drag.From);
            return;
        }

        if (HitText(page, point, out var line) is not { } position || Caret is not { } caret)
        {
            return;
        }

        // Tras un doble o triple clic, la selección abarca palabras o párrafos enteros desde la primera.
        if (_unit is ({ } first, var paragraph) && position.Paragraph.SameContainer(first.From.Paragraph))
        {
            var under = UnitAt(CharAt(page, point) ?? position, paragraph);
            var (anchor, end) = position < first.From ? (first.To, under.From) : (first.From, under.To > first.To ? under.To : first.To);
            if (anchor != Anchor || end != caret)
            {
                Anchor = anchor;
                Caret = Clamp(end);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        if (position != caret)
        {
            SetCaret(position, extend: true, line);
        }
    }

    /// <summary>
    /// Fin del clic o del arrastre: un cambio de imagen se guarda como un solo paso del historial y, con la brocha
    /// de Copiar formato cargada, el formato se aplica a lo seleccionado o, sin selección, a la palabra del clic.
    /// </summary>
    /// <param name="copy">Con Ctrl, el texto arrastrado se copia en vez de moverse.</param>
    public void Release(bool copy = false)
    {
        if (ReleaseCrop())
        {
            return;
        }

        if (_textDrag is { } text)
        {
            _textDrag = null;
            if (!text.Moving)
            {
                SetCaret(text.Click, extend: false);
            }
            else if (text.Target is { } target && Selection() is ({ } selectedFrom, { } selectedTo)
                && Document.MoveText(selectedFrom, selectedTo, Clamp(target), copy) is var (moved, start, end) && !ReferenceEquals(moved, Document))
            {
                Commit(null, moved, end, start, null);
            }
            else
            {
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        var onImage = _drag is not null || _edgeDrag is not null;
        EndDrag();
        if (_brush is not ({ } format, var sticky) || onImage || Caret is not { } caret)
        {
            return;
        }

        if (!sticky)
        {
            _brush = null;
        }

        var (from, to) = Selection() is ({ } a, { } b) && a != b ? (a, b) : UnitAt(caret, paragraph: false);
        if (from != to)
        {
            Commit(null, Document.SetFormat(from, to, format), Caret, Anchor, null);
        }
        else
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Formato que lleva la brocha de Copiar formato; <c>Sticky</c> si sigue cargada tras aplicarla (doble clic).</summary>
    private (RunFormat Format, bool Sticky)? _brush;

    /// <summary>Formato guardado con Ctrl+Mayús+C, para pegarlo con Ctrl+Mayús+V.</summary>
    private RunFormat? _copiedFormat;

    /// <summary>Verdadero mientras la brocha de Copiar formato está cargada.</summary>
    public bool Painting => _brush is not null;

    /// <summary>
    /// Botón Copiar formato: carga la brocha con el formato del cursor. Pulsado otra vez, la descarga. Con
    /// <paramref name="sticky"/> (doble clic) sigue cargada hasta que se descarga o se pulsa Esc.
    /// </summary>
    public void PickFormat(bool sticky = false)
    {
        _brush = _brush is not null && !sticky ? null : (CurrentFormat, sticky);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Descarga la brocha de Copiar formato. Devuelve si estaba cargada.</summary>
    public bool CancelPaint()
    {
        if (_brush is null)
        {
            return false;
        }

        _brush = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Ctrl+Mayús+C: guarda el formato del cursor.</summary>
    public void CopyFormat() => _copiedFormat = CurrentFormat;

    /// <summary>Ctrl+Mayús+V: aplica a la selección el formato guardado con <see cref="CopyFormat"/>.</summary>
    public void PasteFormat()
    {
        if (_copiedFormat is { } format)
        {
            Restyle(document => (from, to) => document.SetFormat(from, to, format), _ => format);
        }
    }

    private void EndDrag()
    {
        if (_drag is { } drag && !ReferenceEquals(drag.Start.Document, Document))
        {
            PushUndo(drag.Start);
            _lastEdit = null;
        }

        if (_edgeDrag is { } edge && !ReferenceEquals(edge.Start.Document, Whole))
        {
            PushUndo(edge.Start);
            _lastEdit = null;
        }

        _edgeDrag = null;
        _drag = null;
        _unit = null;
    }

    /// <summary>Asa de la imagen seleccionada bajo un punto, para mostrar el cursor del ratón adecuado.</summary>
    public ImageHandle? HandleAt(int page, Point point) =>
        HitImage(page, point) is ({ } image, var handle) ? handle : null;

    // ---- Geometría para dibujar ----

    /// <summary>Página y rectángulo del cursor.</summary>
    public (int Page, Rect Box)? CaretBox()
    {
        if (OnSlide)
        {
            return null;
        }

        if (CaretLine() is not (var page, { } line))
        {
            return null;
        }

        var x = line.XOf(Caret!.Value.Offset);
        return (page, new Rect(x, line.Origin.Y, 1.5, line.Line.Height));
    }

    /// <summary>Rectángulos resaltados de la selección en una página.</summary>
    public IEnumerable<Rect> SelectionBoxes(int page)
    {
        if (page >= Pages.Length)
        {
            yield break;
        }

        // Entre celdas de una tabla se seleccionan celdas enteras, como en Word.
        var cells = CellBoxes(page).ToList();
        if (cells.Count > 0)
        {
            foreach (var cell in cells)
            {
                yield return cell;
            }

            yield break;
        }

        if (Selection() is not ({ } from, { } to) || from == to)
        {
            yield break;
        }

        var story = Document.StoryOf(from.Paragraph);
        foreach (var line in PageLines(page))
        {
            var path = new BlockPath(line.Path);
            if (path < from.Paragraph || path > to.Paragraph || !Document.StoryOf(path).AsSpan().SequenceEqual(story.AsSpan()))
            {
                continue;
            }

            var start = path == from.Paragraph ? from.Offset : 0;
            var end = path == to.Paragraph ? to.Offset : int.MaxValue;
            foreach (var box in line.BoundsOf(start, end))
            {
                yield return box;
            }
        }
    }

    /// <summary>Cajas de las formas añadidas a la selección en una página (sin asas).</summary>
    public IEnumerable<Rect> AlsoSelectedBoxes(int page) =>
        page < Pages.Length
            ? ItemsOf(page).OfType<IDrawn>().Where(i => _alsoSelected.Exists(s => s.Inline == i.Inline && i.Path.AsSpan().SequenceEqual(s.Paragraph.Steps.AsSpan()))).Select(i => i.Box)
            : [];

    /// <summary>Caja de la imagen seleccionada en una página, si está en ella (sin el giro que tenga).</summary>
    public Rect? SelectedImageBox(int page) => SelectedDrawing(page)?.Box;

    /// <summary>Giro de la forma seleccionada en una página, en grados; las asas giran con ella.</summary>
    public double SelectedImageAngle(int page) => (SelectedDrawing(page) as ShapePrimitive)?.Angle ?? 0;

    private IDrawn? SelectedDrawing(int page)
    {
        if (SelectedImage is not { } selected || page >= Pages.Length)
        {
            return null;
        }

        return ItemsOf(page).OfType<IDrawn>()
            .FirstOrDefault(i => i.Inline == selected.Inline && i.Path.AsSpan().SequenceEqual(selected.Paragraph.Steps.AsSpan()));
    }

    /// <summary>Lo que se dibuja de un elemento de la página: la forma en cuyo texto está el cursor, sin girar.</summary>
    public Primitive Shown(Primitive item) => item is ShapePrimitive shape && IsWriting(shape) ? shape.Upright() : item;

    /// <summary>El cursor está en el texto de la forma.</summary>
    private bool IsWriting(ShapePrimitive shape) =>
        Caret is { } caret && SelectedImage is null && caret.Paragraph.Steps.Length > shape.Path.Length
        && caret.Paragraph.Steps.AsSpan().StartsWith(shape.Path.AsSpan()) && caret.Paragraph.Steps[shape.Path.Length] == shape.Inline
        && shape.Lines().Any(l => l.Path.AsSpan().SequenceEqual(caret.Paragraph.Steps.AsSpan()));

    public static IEnumerable<(ImageHandle Handle, Rect Box)> Handles(Rect image)
    {
        var half = HandleSize / 2;
        yield return (ImageHandle.TopLeft, new Rect(image.Left - half, image.Top - half, HandleSize, HandleSize));
        yield return (ImageHandle.TopRight, new Rect(image.Right - half, image.Top - half, HandleSize, HandleSize));
        yield return (ImageHandle.BottomLeft, new Rect(image.Left - half, image.Bottom - half, HandleSize, HandleSize));
        yield return (ImageHandle.BottomRight, new Rect(image.Right - half, image.Bottom - half, HandleSize, HandleSize));
    }

    // ---- Interno ----

    /// <summary>Selección ordenada y recortada al contenedor del extremo fijo (no cruza celdas).</summary>
    private (TextPosition From, TextPosition To)? Selection()
    {
        if (Caret is not { } caret)
        {
            return null;
        }

        var anchor = Anchor ?? caret;
        if (!anchor.Paragraph.SameContainer(caret.Paragraph))
        {
            var container = Document.ContainerOf(anchor.Paragraph);
            caret = caret > anchor
                ? new TextPosition(anchor.Paragraph.WithIndex(container.Length - 1), int.MaxValue)
                : new TextPosition(anchor.Paragraph.WithIndex(0), 0);
            caret = Clamp(caret);
        }

        return anchor <= caret ? (anchor, caret) : (caret, anchor);
    }

    /// <summary>Lleva una posición al párrafo editable más cercano de su contenedor y a un desplazamiento válido.</summary>
    private TextPosition Clamp(TextPosition position)
    {
        var container = Document.ContainerOf(position.Paragraph);
        var index = position.Paragraph.Index;
        while (index > 0 && container[index] is not Paragraph)
        {
            index--;
        }

        while (index < container.Length - 1 && container[index] is not Paragraph)
        {
            index++;
        }

        var length = container[index].PlainText.Length;
        return new TextPosition(position.Paragraph.WithIndex(index), Math.Clamp(position.Offset, 0, length));
    }

    /// <summary>Aplica una edición de texto en el cursor; si hay selección, la borra antes.</summary>
    private void Edit(string? kind, Func<Document, TextPosition, (Document Document, TextPosition Caret)> edit, bool inserts = true)
    {
        if (Caret is not { } caret)
        {
            return;
        }

        var document = Document;
        if (Selection() is ({ } from, { } to) && from != to)
        {
            (document, caret) = Tracking ? TrackedDelete(document, from, to) : document.Delete(from, to);
        }

        var start = caret;
        (document, caret) = edit(document, caret);
        if (Tracking && inserts && caret > start)
        {
            document = document.MarkInserted(start, caret, NewRevision(Wrapper.Insertion));
        }

        Commit(kind, document, caret, null, null);
    }

    /// <summary>Solo se mira: se puede seleccionar y copiar, y ningún cambio se aplica.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>
    /// Cambia el documento por <paramref name="document"/>, una versión nueva de él escrita fuera de estas páginas (en su
    /// código). El cursor se queda donde estaba; en el historial, los cambios seguidos cuentan como uno.
    /// </summary>
    public void Replace(Document document)
    {
        if (!ReferenceEquals(document, Whole))
        {
            Replace(document, null);
        }
    }

    /// <summary>Lo mismo con una versión ya maquetada en otro hilo, que es lo que tarda en un documento largo.</summary>
    public void Replace(DocumentEditor made) => Replace(made.Whole, made);

    private void Replace(Document document, DocumentEditor? made)
    {
        if (_lastEdit != nameof(Replace))
        {
            PushUndo(Snapshot());
        }

        _lastEdit = nameof(Replace);
        _redo.Clear();
        Apply(new State(document, null, _story is null && _note is null ? Caret : null, null, null), made);
    }

    /// <summary>
    /// Cambia el documento por <paramref name="document"/>, el mismo con algo que ya se puede ver (un dibujo hecho). No es un
    /// cambio de quien escribe: no entra en el historial.
    /// </summary>
    public void Refresh(Document document) => Apply(new State(document, null, _story is null && _note is null ? Caret : null, null, null));

    /// <summary>
    /// Fija un documento nuevo y apila el anterior en el historial. Las pulsaciones seguidas del mismo tipo
    /// (escribir, borrar) se agrupan en un solo paso, como en Word.
    /// </summary>
    private void Commit(string? kind, Document document, TextPosition? caret, TextPosition? anchor, ImageSelection? image)
    {
        if (ReadOnly || ReferenceEquals(document, Document))
        {
            return;
        }

        if (kind is null || kind != _lastEdit)
        {
            PushUndo(Snapshot());
        }

        _lastEdit = kind;
        _redo.Clear();
        if (_note is { } note)
        {
            var (whole, edited) = Whole.WithNote(note, document);
            Apply(new State(whole, null, caret, anchor, image, edited));
            return;
        }

        if (_story is { } story)
        {
            var (whole, edited) = Whole.WithStory(story, document);
            Apply(new State(whole, edited, caret, anchor, image));
            return;
        }

        (document, var settled) = document.Settle(caret);
        Apply(new State(document, null, settled, settled == caret ? anchor : null, image));
    }

    private void PushUndo(State state)
    {
        _undo.Add(state);
        if (_undo.Count > MaxUndo)
        {
            _undo.RemoveAt(0);
        }

        _redo.Clear();
    }

    private State Snapshot() => new(Whole, _story, Caret, Anchor, SelectedImage, _note);

    /// <param name="made">Otro editor con ese documento ya maquetado; <c>null</c> para maquetarlo aquí.</param>
    private void Apply(State state, DocumentEditor? made = null)
    {
        var changed = !ReferenceEquals(state.Document, Whole);
        var switched = !ReferenceEquals(state.Story, _story) || !ReferenceEquals(state.Note, _note);
        if (changed)
        {
            (var updated, Pages, var map) = made is null ? Paginate(state.Document) : (made.Whole, made.Pages, made._given);
            _cache = made?._cache ?? _cache;
            TextPosition? Moved(TextPosition? position) => position is { } at ? map(at) : null;
            state = state.Story is null && state.Note is null
                ? state with { Document = updated, Caret = Moved(state.Caret), Anchor = Moved(state.Anchor), Image = state.Image is { } image ? image with { Paragraph = map(new TextPosition(image.Paragraph, 0)).Paragraph } : null }
                : state with { Document = updated, Note = state.Note is { } kept ? SameNote(state.Document, updated, kept) : null };
        }

        Whole = state.Document;
        _story = state.Story;
        _note = state.Note;
        Document = _note is { } edited ? Whole.NoteDocument(edited) : _story is { } story ? Whole.StoryDocument(story) : Whole;
        if (changed || switched)
        {
            _storyLines.Clear();
            _storyPage = StoryPage(_storyPage);
        }

        Caret = state.Caret is { } c ? Clamp(c) : Document.Start();
        Anchor = state.Anchor;
        SelectedImage = state.Image;
        if (changed)
        {
            DocumentChanged?.Invoke(this, EventArgs.Empty);
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Maqueta el documento. Si sus campos van al día (<see cref="Document.LiveFields"/>), los calcula antes y, ya con las
    /// páginas, pone los números de página; devuelve también cómo pasar a él una posición del documento dado.
    /// </summary>
    private (Document Document, ImmutableArray<LaidOutPage> Pages, Func<TextPosition, TextPosition> Map) Paginate(Document document)
    {
        if (!document.LiveFields)
        {
            return (document, PageLayout.Paginate(document, _cache), p => p);
        }

        var (counted, first) = Fields.Update(document);
        var pages = PageLayout.Paginate(counted, _cache);
        var (numbered, second) = Fields.Update(counted, PageOf(pages));
        return (numbered, ReferenceEquals(numbered, counted) ? pages : PageLayout.Paginate(numbered, _cache), p => second(first(p)));
    }

    /// <summary>Número de la página donde empieza cada bloque del cuerpo, como se ve en ella.</summary>
    private static Func<int, string?> PageOf(ImmutableArray<LaidOutPage> pages)
    {
        var first = new Dictionary<int, string>();
        for (var page = 0; page < pages.Length; page++)
        {
            foreach (var item in pages[page].Items)
            {
                if (item.Path.Length > 0)
                {
                    first.TryAdd(item.Path[0], pages[page].Number);
                }
            }
        }

        return block => first.TryGetValue(block, out var page) ? page : null;
    }

    /// <param name="line">La línea en la que se deja, si se eligió una.</param>
    private void SetCaret(TextPosition position, bool extend, TextPrimitive? line = null)
    {
        var slides = Document.ArePlaced() && _story is null && _note is null && (OnSlide || position.Paragraph.Steps.Length == 1);
        Anchor = extend && !slides ? Anchor ?? Caret : null;
        Caret = Clamp(position);
        _caretLine = Caret == position ? line : null;
        SelectedImage = null;
        _lastEdit = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DeleteImage()
    {
        var first = SelectedImage!.Paragraph;
        var document = Document;
        foreach (var group in SelectedDrawings.GroupBy(d => d.Paragraph))
        {
            var paragraph = document.ParagraphAt(group.Key);
            var gone = group.Select(d => d.Inline).ToHashSet();
            document = document.ReplaceAt(group.Key, paragraph with { Inlines = [.. paragraph.Inlines.Where((_, i) => !gone.Contains(i))] });
        }

        Commit(null, document, new TextPosition(first, 0), null, null);
    }

    /// <summary>
    /// Ajuste del texto de la imagen o forma seleccionada; <c>null</c> la pone en línea con el texto. Un objeto en
    /// línea que pasa a flotar se queda donde estaba: medido desde la columna y desde su párrafo, encima de los demás.
    /// </summary>
    public void WrapDrawing(TextWrap? wrap)
    {
        if (SelectedImage is not { } selected || CurrentDrawing is not { } drawing || Placed(selected) is not (var page, { } placed))
        {
            return;
        }

        var placement = PageLayout.PlacementOf(drawing);
        FloatingPlacement? floating = null;
        if (wrap is { } mode)
        {
            if (placement is { } current)
            {
                floating = current with { Wrap = mode };
            }
            else
            {
                floating = FloatingAt(page, placed, placed.Box.Position, mode);
            }
        }

        if (floating == placement)
        {
            return;
        }

        var paragraph = Document.ParagraphAt(selected.Paragraph);
        Commit(null, Document.ReplaceAt(selected.Paragraph, paragraph.ReplaceInline(selected.Inline, Placing(drawing, floating))), Caret, Anchor, selected);
    }

    /// <summary>
    /// Colocación con la que un objeto en línea pasa a flotar en <paramref name="position"/> de su página, sin
    /// moverse: medida desde la columna y desde su párrafo, encima de los demás.
    /// </summary>
    private FloatingPlacement FloatingAt(int page, IDrawn placed, Point position, TextWrap wrap)
    {
        var content = Pages[page].Content;
        var top = ItemsOf(page).OfType<TextPrimitive>().Where(l => l.Path.AsSpan().SequenceEqual(placed.Path.AsSpan()))
            .Select(l => l.Origin.Y).DefaultIfEmpty(placed.Box.Y).Min();
        return new FloatingPlacement(AnchorFrame.Column, ToLength(position.X - content.X), PositionAlignment.None,
            AnchorFrame.Paragraph, ToLength(position.Y - top), PositionAlignment.None, wrap)
        {
            Order = Floating().Select(f => f.Placement.Order).DefaultIfEmpty(251659264).Max() + 1,
        };
    }

    /// <summary>
    /// Cambia el orden de apilado de la imagen o forma flotante seleccionada: adelante o atrás un puesto (se cambia con la
    /// vecina) o del todo, por encima o por debajo de todas las del documento.
    /// </summary>
    public void Arrange(Arrangement arrangement)
    {
        if (CurrentPlacement is not { } mine || SelectedImage is not { } selected)
        {
            return;
        }

        var others = Floating().Where(f => f.Path != selected.Paragraph || f.Inline != selected.Inline).ToList();
        var document = Document;
        void SetOrder(BlockPath path, int inline, long order)
        {
            var paragraph = document.ParagraphAt(path);
            var drawing = paragraph.Inlines[inline];
            document = document.ReplaceAt(path, paragraph.ReplaceInline(inline, Placing(drawing, PageLayout.PlacementOf(drawing)! with { Order = order })));
        }

        var forward = arrangement == Arrangement.BringForward;
        var neighbour = others.Where(o => forward ? o.Placement.Order >= mine.Order : o.Placement.Order <= mine.Order)
            .OrderBy(o => forward ? o.Placement.Order : -o.Placement.Order)
            .Select(o => ((BlockPath Path, int Inline, FloatingPlacement Placement)?)o)
            .FirstOrDefault();
        var orders = others.Select(o => o.Placement.Order).DefaultIfEmpty(mine.Order).ToList();
        switch (arrangement)
        {
            case Arrangement.BringToFront when orders.Max() >= mine.Order && others.Count > 0:
                SetOrder(selected.Paragraph, selected.Inline, orders.Max() + 1);
                break;
            case Arrangement.SendToBack when orders.Min() <= mine.Order && others.Count > 0:
                SetOrder(selected.Paragraph, selected.Inline, Math.Max(orders.Min() - 1, 1));
                break;
            case Arrangement.BringForward or Arrangement.SendBackward when neighbour is { } other:
                var swapped = other.Placement.Order == mine.Order ? mine.Order + (forward ? 1 : -1) : other.Placement.Order;
                SetOrder(other.Path, other.Inline, mine.Order);
                SetOrder(selected.Paragraph, selected.Inline, swapped);
                break;
            default:
                return;
        }

        Commit(null, document, Caret, Anchor, selected);
    }

    /// <summary>Hay dos o más imágenes o formas seleccionadas en la misma página: se pueden agrupar.</summary>
    public bool CanGroup => GroupParts() is not null;

    /// <summary>La forma seleccionada es un grupo flotante: se puede desagrupar.</summary>
    public bool CanUngroup => CurrentDrawing is PreservedInline { Shape: { Floating: not null, Children.Length: > 0 } };

    /// <summary>
    /// Agrupa las imágenes y formas seleccionadas, como Agrupar de Word: un grupo que ocupa la caja que las
    /// contiene, anclado donde la primera seleccionada que flota, con su ajuste y encima de todas. Un grupo
    /// seleccionado queda dentro del nuevo, anidado. Si ninguna flota, el grupo flota con ajuste cuadrado donde
    /// estaban.
    /// </summary>
    public void Group()
    {
        if (GroupParts() is not (var page, { } parts))
        {
            return;
        }

        var bounds = parts.Select(p => p.Placed.Box).Aggregate((a, b) => a.Union(b));
        var main = parts.Find(p => PageLayout.PlacementOf(p.Drawing) is not null);
        if (main.Drawing is null)
        {
            main = parts[0];
        }

        var children = ImmutableArray.CreateBuilder<Shape>();
        foreach (var (_, drawing, placed) in parts.OrderBy(p => PageLayout.PlacementOf(p.Drawing)?.Order ?? long.MinValue))
        {
            var part = drawing switch
            {
                Image image => image.AsShape(),
                _ => ((PreservedInline)drawing).Shape! with { Floating = null },
            };
            children.Add(part with { X = ToLength(placed.Box.X - bounds.X), Y = ToLength(placed.Box.Y - bounds.Y) });
        }

        var floating = PageLayout.PlacementOf(main.Drawing) is { } placement
            ? placement with
            {
                OffsetX = ToLength(bounds.X - main.Placed.Frame.X),
                AlignX = PositionAlignment.None,
                OffsetY = ToLength(bounds.Y - main.Placed.Frame.Y),
                AlignY = PositionAlignment.None,
                Order = parts.Select(p => PageLayout.PlacementOf(p.Drawing)?.Order ?? long.MinValue).Max(),
            }
            : FloatingAt(page, main.Placed, bounds.Position, TextWrap.Square);
        var group = new Shape(ToLength(bounds.Width), ToLength(bounds.Height), [])
        {
            Children = children.ToImmutable(),
            Line = null,
            Fill = null,
            Floating = floating,
        };

        // Se quitan las demás de atrás hacia delante, para que no se muevan los índices de las que faltan.
        var document = Document;
        var anchor = main.Selection;
        foreach (var (selection, _, _) in parts.Where(p => p.Selection != main.Selection).OrderByDescending(p => p.Selection.Paragraph).ThenByDescending(p => p.Selection.Inline))
        {
            var paragraph = document.ParagraphAt(selection.Paragraph);
            document = document.ReplaceAt(selection.Paragraph, paragraph with { Inlines = paragraph.Inlines.RemoveAt(selection.Inline) });
            if (selection.Paragraph == anchor.Paragraph && selection.Inline < anchor.Inline)
            {
                anchor = anchor with { Inline = anchor.Inline - 1 };
            }
        }

        var target = document.ParagraphAt(anchor.Paragraph);
        var made = new PreservedInline("r:drawing", string.Empty) { Shape = group };
        Commit(null, document.ReplaceAt(anchor.Paragraph, target.ReplaceInline(anchor.Inline, made)), Caret, null, anchor);
    }

    /// <summary>
    /// Deshace el grupo seleccionado, un nivel: cada una de sus formas, imágenes y grupos anidados queda flotando en
    /// su sitio, con el ajuste del grupo y en el mismo orden de apilado, anclados al mismo párrafo. Quedan
    /// seleccionados.
    /// </summary>
    public void Ungroup()
    {
        if (!CanUngroup || SelectedImage is not { } selected || Placed(selected) is not (_, { } placed))
        {
            return;
        }

        var group = ((PreservedInline)CurrentDrawing!).Shape!;
        var floating = group.Floating!;
        var pieces = group.Children.Select((child, k) =>
        {
            if (group.Rotation != 0)
            {
                // Cada pieza se queda como se veía: gira alrededor del centro del grupo y sobre sí misma.
                var angle = group.Rotation * Math.PI / 180;
                var (cx, cy) = (child.X.Emu + (child.Width.Emu / 2.0) - (group.Width.Emu / 2.0), child.Y.Emu + (child.Height.Emu / 2.0) - (group.Height.Emu / 2.0));
                var (tx, ty) = ((cx * Math.Cos(angle)) - (cy * Math.Sin(angle)), (cx * Math.Sin(angle)) + (cy * Math.Cos(angle)));
                child = child with
                {
                    X = new Length(child.X.Emu + (long)Math.Round(tx - cx)),
                    Y = new Length(child.Y.Emu + (long)Math.Round(ty - cy)),
                    Rotation = (child.Rotation + group.Rotation) % 360,
                };
            }

            var placement = floating with
            {
                OffsetX = ToLength(placed.Box.X - placed.Frame.X) + child.X,
                AlignX = PositionAlignment.None,
                OffsetY = ToLength(placed.Box.Y - placed.Frame.Y) + child.Y,
                AlignY = PositionAlignment.None,
                Order = floating.Order + k,
            };

            // Una imagen vuelve a ser una imagen del documento, que se edita como las demás.
            return child is { Picture.Length: > 0, Children.IsEmpty: true, Rotation: 0 }
                ? (Inline)new Image(child.Picture, child.Width, child.Height, placement, child.Crop) { Frame = child.IsPlainPicture ? null : child }
                : new PreservedInline("r:drawing", string.Empty) { Shape = child with { X = default, Y = default, Floating = placement } };
        }).ToList();

        // Las que estaban por encima del grupo suben para dejar sitio a las piezas, que conservan su orden relativo.
        var document = Document;
        foreach (var (path, inline, placement) in Floating().ToList())
        {
            if (placement.Order > floating.Order && (path != selected.Paragraph || inline != selected.Inline))
            {
                var paragraph = document.ParagraphAt(path);
                var drawing = paragraph.Inlines[inline];
                document = document.ReplaceAt(path, paragraph.ReplaceInline(inline, Placing(drawing, placement with { Order = placement.Order + pieces.Count })));
            }
        }

        var target = document.ParagraphAt(selected.Paragraph);
        var inlines = target.Inlines.RemoveAt(selected.Inline).InsertRange(selected.Inline, pieces);
        Commit(null, document.ReplaceAt(selected.Paragraph, target with { Inlines = inlines }), Caret, null, selected);
        _alsoSelected.AddRange(Enumerable.Range(1, pieces.Count - 1).Select(k => selected with { Inline = selected.Inline + k }));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Imágenes y formas seleccionadas que se pueden agrupar (en la misma página, en línea o flotantes) y su página;
    /// <c>null</c> si no hay al menos dos.
    /// </summary>
    private (int Page, List<(ImageSelection Selection, Inline Drawing, IDrawn Placed)> Parts)? GroupParts()
    {
        var parts = new List<(ImageSelection, Inline, IDrawn)>();
        var page = -1;
        foreach (var selection in SelectedDrawings)
        {
            // Un gráfico o un SmartArt no se agrupa: su dibujo depende de sus propias partes, que un grupo nuevo no llevaría.
            if (Document.ParagraphAt(selection.Paragraph).Inlines.ElementAtOrDefault(selection.Inline) is not { } drawing || !IsDrawing(drawing)
                || drawing is PreservedInline { Shape.IsDrawnWhole: true } || Placed(selection) is not (var at, { } placed) || (page >= 0 && at != page))
            {
                return null;
            }

            page = at;
            parts.Add((selection, drawing, placed));
        }

        return parts.Count >= 2 ? (page, parts) : null;
    }

    /// <summary>Imágenes y formas flotantes del documento, también en tablas y cuadros, con su colocación.</summary>
    private IEnumerable<(BlockPath Path, int Inline, FloatingPlacement Placement)> Floating()
    {
        foreach (var path in Document.Paragraphs())
        {
            var inlines = Document.ParagraphAt(path).Inlines;
            for (var i = 0; i < inlines.Length; i++)
            {
                if (PageLayout.PlacementOf(inlines[i]) is { } floating)
                {
                    yield return (path, i, floating);
                }
            }
        }
    }

    /// <summary>Página y figura de una imagen o forma en la maquetación actual.</summary>
    private (int Page, IDrawn? Image) Placed(ImageSelection selection)
    {
        for (var page = 0; page < Pages.Length; page++)
        {
            var image = ItemsOf(page).OfType<IDrawn>()
                .FirstOrDefault(i => i.Inline == selection.Inline && i.Path.AsSpan().SequenceEqual(selection.Paragraph.Steps.AsSpan()));
            if (image is not null)
            {
                return (page, image);
            }
        }

        return (-1, null);
    }

    /// <summary>Vista previa del arrastre: aplica el cambio al documento de partida sin tocar el historial.</summary>
    private void DragImage(State start, IDrawn image, ImageHandle handle, Vector delta)
    {
        var path = new BlockPath(image.Path);
        var working = start.Story is { } story ? start.Document.StoryDocument(story) : start.Document;
        var paragraph = working.ParagraphAt(path);
        var source = paragraph.Inlines[image.Inline];
        var placement = PageLayout.PlacementOf(source);
        var box = image.Box;
        Rect target;
        if (handle == ImageHandle.Body)
        {
            if (placement is null)
            {
                return; // Un objeto en línea se mueve con el texto, no con el ratón.
            }

            target = box.Translate(delta);
        }
        else
        {
            // El tirón, en la dirección de los lados de una forma girada.
            if (image is ShapePrimitive { Angle: not 0 } turned)
            {
                var angle = -turned.Angle * Math.PI / 180;
                delta = new Vector((delta.X * Math.Cos(angle)) - (delta.Y * Math.Sin(angle)), (delta.X * Math.Sin(angle)) + (delta.Y * Math.Cos(angle)));
            }

            // La esquina opuesta queda fija. Las de una imagen mantienen la proporción, como en Word; las de una
            // forma la cambian libremente (una línea puede no tener alto o ancho).
            var sx = handle is ImageHandle.TopLeft or ImageHandle.BottomLeft ? -1 : 1;
            var sy = handle is ImageHandle.TopLeft or ImageHandle.TopRight ? -1 : 1;
            double w, h;
            if (source is Image)
            {
                var scale = Math.Max((box.Width + (sx * delta.X)) / box.Width, (box.Height + (sy * delta.Y)) / box.Height);
                scale = Math.Max(scale, 8 / Math.Min(box.Width, box.Height));
                (w, h) = (box.Width * scale, box.Height * scale);
            }
            else
            {
                (w, h) = (Math.Max(box.Width + (sx * delta.X), box.Width > 0 ? 4 : 0), Math.Max(box.Height + (sy * delta.Y), box.Height > 0 ? 4 : 0));
            }

            target = new Rect(sx < 0 ? box.Right - w : box.X, sy < 0 ? box.Bottom - h : box.Y, w, h);
            if (image is ShapePrimitive { Angle: not 0 } pivot)
            {
                // Al girar alrededor de otro centro, la esquina opuesta se movería: se corrige el centro.
                var shift = target.Center - box.Center;
                var turn = pivot.Angle * Math.PI / 180;
                target = target.Translate(new Vector((shift.X * Math.Cos(turn)) - (shift.Y * Math.Sin(turn)), (shift.X * Math.Sin(turn)) + (shift.Y * Math.Cos(turn))) - shift);
            }
        }

        var edited = Sizing(source, ToLength(target.Width), ToLength(target.Height));
        if (placement is { } floating && target.Position != box.Position)
        {
            edited = Placing(edited, floating with
            {
                OffsetX = ToLength(target.X - image.Frame.X),
                AlignX = PositionAlignment.None,
                OffsetY = ToLength(target.Y - image.Frame.Y),
                AlignY = PositionAlignment.None,
            });
        }

        var document = working.ReplaceAt(path, paragraph.ReplaceInline(image.Inline, edited));
        var (whole, placed) = start.Story is { } moved ? start.Document.WithStory(moved, document) : (document, null);
        _redo.Clear();
        Apply(new State(whole, placed, start.Caret, null, new ImageSelection(path, image.Inline)));
    }

    private static Length ToLength(double dip) => Length.FromInches(dip / Units.DipPerInch);

    /// <summary>Imagen o forma: lo que se selecciona y se coloca con el ratón.</summary>
    private static bool IsDrawing(Inline inline) => inline is Image or PreservedInline { Shape: not null };

    private static Inline Placing(Inline drawing, FloatingPlacement? floating) => drawing switch
    {
        Image image => image with { Floating = floating },
        PreservedInline { Shape: { } shape } preserved => preserved with { Shape = shape with { Floating = floating } },
        _ => drawing,
    };

    private static Inline Sizing(Inline drawing, Length width, Length height) => drawing switch
    {
        Image image => image with { Width = width, Height = height },
        PreservedInline { Shape: { } shape } preserved => preserved with { Shape = Resized(shape, width, height) },
        _ => drawing,
    };

    /// <summary>Forma con otro tamaño; las de un grupo se escalan con él, como en Word.</summary>
    private static Shape Resized(Shape shape, Length width, Length height)
    {
        var sx = shape.Width.Emu > 0 ? width.Emu / (double)shape.Width.Emu : 1;
        var sy = shape.Height.Emu > 0 ? height.Emu / (double)shape.Height.Emu : 1;
        static Length Scale(Length length, double by) => new((long)Math.Round(length.Emu * by));
        return shape with
        {
            Width = width,
            Height = height,
            Children = [.. shape.Children.Select(c => Resized(c, Scale(c.Width, sx), Scale(c.Height, sy)) with { X = Scale(c.X, sx), Y = Scale(c.Y, sy) })],
        };
    }

    private (IDrawn? Image, ImageHandle Handle) HitImage(int page, Point point)
    {
        if (page < 0 || page >= Pages.Length)
        {
            return (null, ImageHandle.Body);
        }

        // Primero las asas de la imagen ya seleccionada, que sobresalen de ella.
        if (SelectedDrawing(page) is { } selected)
        {
            foreach (var (handle, box) in Handles(selected.Box))
            {
                if (box.Inflate(2).Contains(Unturned(selected, point)))
                {
                    return (selected, handle);
                }
            }
        }

        // Dentro de una forma con texto se escribe en ella: no se selecciona, salvo que la tape una imagen.
        var items = ItemsOf(page);
        if (TextShapeAt(page, point) is { } text && !items.SkipWhile(i => !ReferenceEquals(i, text)).OfType<IDrawn>().Any(i => ViewOf(i) is not null && i != (IDrawn)text && i.Box.Contains(Unturned(i, point))))
        {
            return (null, ImageHandle.Body);
        }

        // La de más arriba; una que va detrás del texto solo se toma donde no hay texto encima, como en Word.
        var onText = items.OfType<TextPrimitive>().Any(l => l.Bounds.Contains(point));
        // Una línea apenas tiene alto o ancho: se toma también un poco alrededor.
        var hit = items.OfType<IDrawn>().LastOrDefault(i => i.Box.Inflate(2).Contains(Unturned(i, point)) && !(onText && i.Floating is { Wrap: TextWrap.BehindText }));
        return (hit, ImageHandle.Body);
    }

    private static Point Unturned(IDrawn drawn, Point point) => drawn is ShapePrimitive shape ? shape.Unturned(point) : point;

    private TextPosition? HitText(int page, Point point) => HitText(page, point, out _);

    /// <param name="line">La línea en la que cae.</param>
    private TextPosition? HitText(int page, Point point, out TextPrimitive? line)
    {
        (line, var x) = HitLine(page, point) ?? default;
        return line is null ? null : new TextPosition(new BlockPath(line.Path), line.OffsetAt(x));
    }

    /// <summary>Carácter bajo un punto (su desplazamiento), no el hueco más cercano entre dos como <see cref="HitText"/>.</summary>
    private TextPosition? CharAt(int page, Point point)
    {
        if (HitLine(page, point) is not var (line, x))
        {
            return null;
        }

        var offset = line.OffsetAt(x);
        if (offset > line.First && line.XOf(offset) > x)
        {
            offset--;
        }

        return new TextPosition(new BlockPath(line.Path), offset);
    }

    /// <summary>Línea más cercana a un punto y su coordenada horizontal en ella (sin el giro de la forma, si va en una).</summary>
    private (TextPrimitive Line, double X)? HitLine(int page, Point point)
    {
        if (page < 0 || page >= Pages.Length)
        {
            return null;
        }

        // Dentro de una forma con texto, sus líneas; fuera, las del cuerpo (no las de las formas).
        var shape = TextShapeAt(page, point);
        var inside = shape?.Lines().ToHashSet();
        if (shape is not null && !IsWriting(shape))
        {
            point = shape.ToText(point);
        }

        var found = LinesOn(page).Where(l => inside is not null || Document.StoryOf(l.Key).IsEmpty)
            .SelectMany(l => l.Value)
            .Where(l => inside?.Contains(l) ?? true)
            .MinBy(l => (1000 * VerticalDistance(l.Bounds, point.Y)) + HorizontalDistance(l.Box, point.X));
        return found is null ? null : (found, point.X);
    }

    private static double VerticalDistance(Rect box, double y) => y < box.Top ? box.Top - y : y > box.Bottom ? y - box.Bottom : 0;

    private static double HorizontalDistance(Rect box, double x) => x < box.Left ? box.Left - x : x > box.Right ? x - box.Right : 0;

    /// <summary>
    /// Línea del cursor: aquella a la que se llevó o, si no, la última del párrafo que empieza en o antes de su desplazamiento; en una
    /// fórmula partida, la de su primer trozo.
    /// </summary>
    private (int Page, TextPrimitive? Line)? CaretLine(TextPosition? at = null)
    {
        if ((at ?? Caret) is not { } caret || LinesOf(caret.Paragraph) is not { Count: > 0 } lines)
        {
            return null;
        }

        if (at is null && _caretLine is { } chosen && lines.Find(l => ReferenceEquals(l.Line, chosen)) is { Line: not null } kept)
        {
            return kept;
        }

        var found = lines[0];
        var opens = true; // Tras un salto, la línea es siempre otra.
        foreach (var line in lines)
        {
            if (line.Line.First <= caret.Offset && (opens || line.Line.StartsBy(caret.Offset)))
            {
                found = line;
            }

            opens = line.Line.Line.NewLineLength > 0;
        }

        return found;
    }

    /// <summary>Líneas de texto de una página, también las de dentro de las formas.</summary>
    private IEnumerable<TextPrimitive> PageLines(int page) =>
        ItemsOf(page).SelectMany(i => i switch
        {
            TextPrimitive line => [line],
            ShapePrimitive shape => shape.Lines(),
            _ => Enumerable.Empty<TextPrimitive>(),
        });

    /// <summary>
    /// Forma con texto bajo un punto, por dentro de su borde: ahí un clic escribe en ella en lugar de seleccionarla
    /// (el borde sigue sirviendo para moverla), como en Word.
    /// </summary>
    private ShapePrimitive? TextShapeAt(int page, Point point) =>
        ItemsOf(page).OfType<ShapePrimitive>()
            .LastOrDefault(s => s.Box.Deflate(BorderGrip).Contains(IsWriting(s) ? point : s.Unturned(point)) && s.Lines().Any());

    /// <summary>Ancho del borde de una forma con texto por el que se agarra para moverla.</summary>
    private const double BorderGrip = 5;

    /// <summary>Líneas de los párrafos editables de una página.</summary>
    private Dictionary<BlockPath, List<TextPrimitive>> LinesOn(int page)
    {
        if (_story is null && _note is null)
        {
            return _bodyLines.GetValue(Pages[page], _ => Read());
        }

        if (!_storyLines.TryGetValue(page, out var known))
        {
            // Un encabezado o pie se repite en muchas páginas: se edita en la de su cursor.
            _storyLines[page] = known = _story is null || page == _storyPage ? Read() : [];
        }

        return known;

        Dictionary<BlockPath, List<TextPrimitive>> Read()
        {
            var lines = new Dictionary<BlockPath, List<TextPrimitive>>();
            foreach (var line in PageLines(page))
            {
                var path = new BlockPath(line.Path);
                if (!lines.TryGetValue(path, out var list))
                {
                    if (Document.BlockAt(path) is not Paragraph)
                    {
                        continue;
                    }

                    lines[path] = list = [];
                }

                list.Add(line);
            }

            return lines;
        }
    }

    /// <summary>Las líneas de un párrafo, que van en páginas seguidas. Se busca desde donde estaba el anterior hacia los dos lados.</summary>
    private List<(int Page, TextPrimitive Line)> LinesOf(BlockPath paragraph)
    {
        var found = new List<(int Page, TextPrimitive Line)>();
        var near = Math.Clamp(_nearPage, 0, Math.Max(Pages.Length - 1, 0));
        for (var distance = 0; distance < Pages.Length; distance++)
        {
            foreach (var page in distance == 0 ? [near] : (ReadOnlySpan<int>)[near - distance, near + distance])
            {
                if (page < 0 || page >= Pages.Length || !LinesOn(page).ContainsKey(paragraph))
                {
                    continue;
                }

                _nearPage = page;
                var first = page;
                while (first > 0 && LinesOn(first - 1).ContainsKey(paragraph))
                {
                    first--;
                }

                for (var p = first; p < Pages.Length && LinesOn(p).TryGetValue(paragraph, out var lines); p++)
                {
                    found.AddRange(lines.Select(l => (p, l)));
                }

                return found;
            }
        }

        return found;
    }

    private static int WordBoundary(string text, int offset, int direction)
    {
        var i = offset;
        if (direction > 0)
        {
            while (i < text.Length && char.IsLetterOrDigit(text[i]))
            {
                i++;
            }

            while (i < text.Length && !char.IsLetterOrDigit(text[i]))
            {
                i++;
            }
        }
        else
        {
            while (i > 0 && !char.IsLetterOrDigit(text[i - 1]))
            {
                i--;
            }

            while (i > 0 && char.IsLetterOrDigit(text[i - 1]))
            {
                i--;
            }
        }

        return i;
    }
}
