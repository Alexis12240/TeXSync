using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>El sitio por el que va la vista, para que otra (el código, otra copia de las páginas) la siga.</summary>
public sealed partial class DocumentView
{
    /// <summary>Se produce al desplazarse, por quien lee o por la propia vista.</summary>
    public event EventHandler? Scrolled;

    /// <summary>El primer bloque del cuerpo que se ve entero o casi; <c>null</c> sin documento.</summary>
    public int? TopBlock
    {
        get
        {
            if (_slideHeight > 0)
            {
                return SlideInView;
            }

            var view = Viewport;
            var (first, last) = _rows.Count > 0 ? _rows.Between(view.Y, view.Bottom) : (0, -1);
            for (var index = first; index <= last; index++)
            {
                var seen = (view.Y - _rows.Place(index, PanelWidth).Y) / Zoom;
                if (_slots[index].Page.Items.Where(i => i.Path.Length > 0 && i.Bounds.Top >= seen - 6).MinBy(i => i.Bounds.Top) is { } item)
                {
                    return item.Path[0];
                }
            }

            return null;
        }
    }

    /// <summary>
    /// El bloque que se lee: el primero que se ve o, con varias hojas por fila, donde se mira más de una a la vez, el del
    /// cursor o de lo elegido si está a la vista.
    /// </summary>
    public int? ReadingBlock
    {
        get
        {
            if (_slideHeight == 0 && _rows.Columns > 1 && _editor?.BodyBlock is { } block)
            {
                var view = Viewport;
                var (first, last) = _rows.Between(view.Y, view.Bottom);
                for (var index = first; index <= last; index++)
                {
                    if (_slots[index].Page.Items.Any(i => i.Path.Length > 0 && i.Path[0] == block))
                    {
                        return block;
                    }
                }
            }

            return TopBlock;
        }
    }

    /// <summary>Desplaza la vista hasta que <paramref name="block"/> quede arriba. No mueve el cursor.</summary>
    public void ShowBlock(int block)
    {
        if (_slideHeight > 0)
        {
            ShowSlide(block);
            return;
        }

        for (var page = 0; page < _slots.Count; page++)
        {
            if (_slots[page].Page.Items.Where(i => i.Path.Length > 0 && i.Path[0] >= block).MinBy(i => (i.Path[0], i.Bounds.Top)) is not { } item)
            {
                continue;
            }

            _pages.ScrollIntoView(page);
            _scroll.UpdateLayout();
            if (page == 0 && !_slots[0].Page.Items.Any(i => i.Path.Length > 0 && i.Bounds.Top < item.Bounds.Top))
            {
                _scroll.Offset = _scroll.Offset.WithY(0); // Con el margen de la primera hoja.
                return;
            }

            if (_pages.ContainerFromIndex(page)?.TranslatePoint(new Point(0, item.Bounds.Top * Zoom), _scroll) is { } at)
            {
                _scroll.Offset = _scroll.Offset.WithY(Math.Max(0, _scroll.Offset.Y + at.Y - 8));
            }

            return;
        }
    }

    /// <summary>El bloque del cursor en el cuerpo; <c>null</c> si está en otro sitio.</summary>
    public int? CaretBlock => _editor is { InHeaderFooter: false, InNote: false, Caret: { } caret } ? caret.Paragraph.Steps[0] : null;

    /// <summary>
    /// Pone el cursor en <paramref name="block"/>, detrás de <paramref name="before"/> si el párrafo lo tiene (lo escrito antes
    /// del cursor en su código) o, si no, al final. No desplaza la vista.
    /// </summary>
    public void PlaceCaret(int block, string before)
    {
        ArgumentNullException.ThrowIfNull(before);
        _editor?.PlaceCaret(block, before);
    }

    /// <summary>La página <paramref name="index"/>, desde 0, para dibujarla en pequeño; <c>null</c> si no existe.</summary>
    public PrintSheet? SheetOf(int index) =>
        _editor is { } editor && index >= 0 && index < editor.Pages.Length ? new PrintSheet(editor.Pages[index].Size, [(editor.Pages[index], Matrix.Identity)]) : null;

    /// <summary>¿Es <paramref name="sheet"/> la página <paramref name="index"/> tal como está ahora?</summary>
    public bool IsCurrent(PrintSheet? sheet, int index) =>
        sheet is { Pages: [var shown, ..] } && _editor is { } editor && index < editor.Pages.Length && ReferenceEquals(shown.Page, editor.Pages[index]);
}
