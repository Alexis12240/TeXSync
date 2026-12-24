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

    /// <summary>La página que ocupa más alto de la ventana; si varias se ven igual, la primera.</summary>
    private int? MostVisiblePage()
    {
        (int Page, double Height)? best = null;
        foreach (var index in _pages.GetRealizedContainers().Select(_pages.IndexFromContainer).Order())
        {
            if (_pages.ContainerFromIndex(index) is not { } container || container.TranslatePoint(default, _scroll) is not { } top)
            {
                continue;
            }

            var seen = Math.Min(top.Y + container.Bounds.Height, _scroll.Viewport.Height) - Math.Max(top.Y, 0);
            if (seen > (best?.Height ?? 0) + 0.5)
            {
                best = (index + 1, seen);
            }
        }

        return best?.Page;
    }
}
