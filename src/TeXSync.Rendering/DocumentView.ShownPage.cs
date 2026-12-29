using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace TeXSync.Rendering;

/// <summary>La página que se enseña en la barra de estado: la del cursor o, tras desplazarse, la que se ve.</summary>
public sealed partial class DocumentView
{
    /// <summary>Página que se ve tras desplazarse; <c>null</c> mientras manda la del cursor.</summary>
    private int? _scrolledTo;

    /// <summary>Desplazamientos de la propia vista en curso, para mostrar el cursor: no son de quien lee.</summary>
    private int _revealing;

    /// <summary>
    /// Página en la que se está, empezando en 1: al desplazarse, la que más se ve; al escribir o mover el cursor, la suya.
    /// 0 sin documento.
    /// </summary>
    public int ShownPage => _scrolledTo is { } page ? Math.Min(page, PageCount) : CaretPage;

    /// <summary>Se produce cuando el desplazamiento cambia <see cref="ShownPage"/>.</summary>
    public event EventHandler? ShownPageChanged;

    /// <summary>Vuelve a la página del cursor; lo que se desplace la vista para mostrarlo no cuenta.</summary>
    private void FollowCaret()
    {
        _scrolledTo = null;
        _revealing++;

        // Después de que la vista se coloque, que es cuando avisa de que se movió.
        Dispatcher.UIThread.Post(() => _revealing--, DispatcherPriority.Background);
    }

    private void OnScrolled(ScrollChangedEventArgs e)
    {
        if (_revealing > 0 || Math.Abs(e.OffsetDelta.Y) < 0.5 || MostVisiblePage() is not { } page || page == ShownPage)
        {
            return;
        }

        _scrolledTo = page;
        ShownPageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>La página que más se ve, desde 1, y su sitio en la vista: lo que hace falta para seguirla si la vista cambia de tamaño.</summary>
    public (int Page, Rect Place)? SheetInView => MostVisiblePage() is { } page && PlaceOf(page) is { } place ? (page, place) : null;

    /// <summary>El sitio de una página en la vista; <c>null</c> si no existe.</summary>
    public Rect? PlaceOf(int page) => page < 1 || page > _rows.Count ? null : _rows.Place(page - 1, PanelWidth).Translate(-(Vector)_scroll.Offset).Translate(_scroll.TranslatePoint(default, this) ?? default);

    /// <summary>La página que ocupa más alto de la ventana; si varias se ven igual, la primera.</summary>
    private int? MostVisiblePage()
    {
        if (_rows.Count == 0)
        {
            return null;
        }

        (int Page, double Height)? best = null;
        var view = Viewport;
        var (first, last) = _rows.Between(view.Y, view.Bottom);
        for (var index = first; index <= last; index++)
        {
            var place = _rows.Place(index, PanelWidth);
            var seen = Math.Min(place.Bottom, view.Bottom) - Math.Max(place.Y, view.Y);
            if (seen > (best?.Height ?? 0) + 0.5)
            {
                best = (index + 1, seen);
            }
        }

        return best?.Page;
    }
}
