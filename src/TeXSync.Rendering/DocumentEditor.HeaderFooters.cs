using System.Collections.Immutable;
using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Edición de encabezados y pies, como en Word: doble clic sobre el texto o bajo él entra en el encabezado o el pie
/// de esa página (lo crea si no hay), el cuerpo queda atenuado y doble clic en el cuerpo o Esc vuelve a él. Se edita
/// con las mismas operaciones que el cuerpo, sobre <see cref="Editing.StoryDocument"/>.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Encabezado o pie en edición; <c>null</c> en el cuerpo.</summary>
    private HeaderFooter? _story;

    /// <summary>Página donde se edita el encabezado o pie (se repite en muchas): en ella van el cursor y la selección.</summary>
    private int _storyPage;

    /// <summary>Cursor del cuerpo al entrar en el encabezado o pie, para volver a él.</summary>
    private TextPosition? _bodyCaret;

    /// <summary>Se está editando un encabezado o pie.</summary>
    public bool InHeaderFooter => _story is not null;

    /// <summary>Lo que se edita es un pie de página (si no, un encabezado).</summary>
    public bool InFooter => _story is not null && _storyPage < Pages.Length && ReferenceEquals(Pages[_storyPage].Footer.Story, _story);

    /// <summary>Página del encabezado o pie en edición, para mostrarla.</summary>
    public int StoryPageIndex => _storyPage;

    /// <summary>Primera página diferente en la sección de la página del encabezado o pie en edición.</summary>
    public bool DifferentFirstPage => _story is not null && SectionHeaders(Pages[_storyPage].Section).TitlePage;

    /// <summary>Páginas pares e impares diferentes (ajuste de todo el documento).</summary>
    public bool DifferentOddAndEven => Whole.EvenAndOddHeaders;

    /// <summary>
    /// Doble clic: en la zona del encabezado o del pie entra en él; editando uno, en el cuerpo vuelve al cuerpo.
    /// Devuelve <c>true</c> si cambió de modo.
    /// </summary>
    public bool DoubleClick(int page, Point point)
    {
        if (page < 0 || page >= Pages.Length)
        {
            return false;
        }

        var area = AreaAt(page, point);
        if (_story is null)
        {
            if (area is not { } footer)
            {
                return false;
            }

            EditHeaderFooter(page, footer);
            Press(page, point, extend: false);
            return true;
        }

        if (area is null)
        {
            CloseHeaderFooter();
            return true;
        }

        return false;
    }

    /// <summary>Entra en el encabezado o el pie de una página; si no tiene, lo crea en su sección (Insertar › Encabezado).</summary>
    public void EditHeaderFooter(int page, bool footer)
    {
        if (page < 0 || page >= Pages.Length)
        {
            return;
        }

        // Ya en él: no cambia nada (el cursor se queda donde está).
        if (_story is not null && page == _storyPage && footer == InFooter)
        {
            return;
        }

        var shown = footer ? Pages[page].Footer : Pages[page].Header;
        _bodyCaret = _story is null ? Caret : _bodyCaret;
        _lastEdit = null;
        if (shown.Story is { } story)
        {
            _storyPage = page;
            Apply(new State(Whole, story, Whole.StoryDocument(story).Start(), null, null));
            return;
        }

        var (document, created) = Whole.AddStory(Pages[page].Section, shown.Slot);
        PushUndo(Snapshot());
        _storyPage = page;
        Apply(new State(document, created, new TextPosition(BlockPath.Top(0), 0), null, null));
    }

    /// <summary>Vuelve al cuerpo (Cerrar encabezado y pie de página), con el cursor donde estaba.</summary>
    public void CloseHeaderFooter()
    {
        if (_story is null)
        {
            return;
        }

        _lastEdit = null;
        var caret = _bodyCaret;
        _bodyCaret = null;
        Apply(new State(Whole, null, caret, null, null));
    }

    /// <summary>Activa o desactiva Primera página diferente en la sección del encabezado o pie en edición.</summary>
    public void SetDifferentFirstPage(bool on)
    {
        if (_story is null || DifferentFirstPage == on)
        {
            return;
        }

        var page = _storyPage;
        var footer = InFooter;
        PushUndo(Snapshot());
        Apply(new State(Whole.SetTitlePage(Pages[page].Section, on), null, _bodyCaret, null, null));
        EditHeaderFooter(page, footer);
    }

    /// <summary>Activa o desactiva Páginas pares e impares diferentes en todo el documento.</summary>
    public void SetDifferentOddAndEven(bool on)
    {
        if (_story is null || Whole.EvenAndOddHeaders == on)
        {
            return;
        }

        var page = _storyPage;
        var footer = InFooter;
        PushUndo(Snapshot());
        Apply(new State(Whole with { EvenAndOddHeaders = on }, null, _bodyCaret, null, null));
        EditHeaderFooter(Math.Min(page, Pages.Length - 1), footer);
    }

    /// <summary>Inserta el número de página (campo PAGE) en el cursor, como Insertar › Número de página.</summary>
    public void InsertPageNumber() => Edit(null, (document, at) => document.InsertInline(at, new Model.TextRun("1") { Field = "PAGE" }));

    /// <summary>
    /// Número de página arriba o abajo de la página del cursor, centrado en un párrafo propio, como Número de página ›
    /// Principio o Final de página.
    /// </summary>
    public void AddPageNumber(bool footer)
    {
        EditHeaderFooter(_story is null ? CaretBox()?.Page ?? 0 : _storyPage, footer);
        MoveToDocumentEdge(end: true, extend: false);
        if (Caret is { } caret && Document.ParagraphAt(caret.Paragraph).PlainText.Length > 0)
        {
            Enter();
        }

        SetAlignment(ParagraphAlignment.Center);
        InsertPageNumber();
    }

    /// <summary>Elementos editables de una página: los del cuerpo o los del encabezado o pie en edición.</summary>
    private ImmutableArray<Primitive> ItemsOf(int page)
    {
        if (_note is { } note)
        {
            return page < Pages.Length ? [.. Pages[page].Items.OfType<NotesPrimitive>().SelectMany(n => n.ItemsOf(note))] : [];
        }

        if (_story is null)
        {
            return Pages[page].Items;
        }

        var laid = Pages[page];
        return ReferenceEquals(laid.Header.Story, _story) ? laid.Header.Items
            : ReferenceEquals(laid.Footer.Story, _story) ? laid.Footer.Items
            : [];
    }

    /// <summary>Página donde editar el encabezado o pie: la preferida si lo muestra, o la primera que lo muestre.</summary>
    private int StoryPage(int preferred)
    {
        if (_story is null)
        {
            return 0;
        }

        bool Shows(int page) => ReferenceEquals(Pages[page].Header.Story, _story) || ReferenceEquals(Pages[page].Footer.Story, _story);
        if (preferred < Pages.Length && Shows(preferred))
        {
            return preferred;
        }

        for (var page = 0; page < Pages.Length; page++)
        {
            if (Shows(page))
            {
                return page;
            }
        }

        return Math.Min(preferred, Math.Max(Pages.Length - 1, 0));
    }

    /// <summary>Zona bajo un punto: <c>false</c> la del encabezado, <c>true</c> la del pie, <c>null</c> el cuerpo.</summary>
    private bool? AreaAt(int page, Point point) =>
        Pages[page].AreaOf(footer: false).Contains(point) ? false
        : Pages[page].AreaOf(footer: true).Contains(point) ? true
        : null;

    /// <summary>
    /// Clic editando un encabezado o pie: en una zona de encabezado o pie pasa a ese (el de esa página); en el cuerpo
    /// no hace nada. Devuelve <c>true</c> si el clic sigue y coloca el cursor.
    /// </summary>
    private bool PressStory(int page, Point point)
    {
        if (page < 0 || page >= Pages.Length || AreaAt(page, point) is not { } footer)
        {
            return false;
        }

        var shown = footer ? Pages[page].Footer : Pages[page].Header;
        if (!ReferenceEquals(shown.Story, _story))
        {
            EditHeaderFooter(page, footer);
        }
        else if (page != _storyPage)
        {
            _storyPage = page;
            _lines = null;
        }

        return true;
    }

    /// <summary>Encabezados y pies de la sección que cierra un párrafo (<c>null</c>, la última).</summary>
    private HeaderSet SectionHeaders(int? section) =>
        section is { } index && Whole.Blocks[index] is Paragraph { Section: { } closing } ? closing.Headers : Whole.Headers;
}
