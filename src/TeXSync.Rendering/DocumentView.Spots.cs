using Avalonia;
using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Los sitios de las páginas dichos de forma que valgan en otro equipo, con otra ventana y otro zoom: la hoja y qué parte de ella.</summary>
public sealed partial class DocumentView
{
    /// <summary>Lo que hay en un punto de esta vista: la hoja, desde 0, y el sitio en ella, de 0 a 1; fuera de ella, un poco más o menos.</summary>
    public (int Page, Point Spot)? SpotAt(Point point)
    {
        if (_rows.Count == 0 || _pages.ItemsPanelRoot is not { } panel || this.TranslatePoint(point, panel) is not { } inside)
        {
            return null;
        }

        var page = _rows.Nearest(inside, PanelWidth);
        var place = _rows.Place(page, PanelWidth);
        return (page, new Point((inside.X - place.X) / place.Width, (inside.Y - place.Y) / place.Height));
    }

    /// <summary>Dónde se ve ese sitio en esta vista, aunque quede fuera de lo que se alcanza a ver; <c>null</c> si no hay esa hoja.</summary>
    public Point? PointOf(int page, Point spot)
    {
        if (page < 0 || page >= _rows.Count || _pages.ItemsPanelRoot is not { } panel)
        {
            return null;
        }

        var place = _rows.Place(page, PanelWidth);
        return panel.TranslatePoint(new Point(place.X + (spot.X * place.Width), place.Y + (spot.Y * place.Height)), this);
    }

    /// <summary>Lo último que se escribió es el espacio del final de un párrafo: falta la palabra que sigue.</summary>
    public bool EndsInSpace => _editor is { SelectedImage: null, Caret: { Offset: > 0 } caret } editor && editor.Document.ParagraphAt(caret.Paragraph).PlainText is var text
        && caret.Offset == text.Length && text[^1] == ' ';

    /// <summary>Lleva la vista a ese sitio, con algo de la hoja por encima.</summary>
    public void ShowSpot(int page, Point spot)
    {
        if (page >= 0 && page < _rows.Count)
        {
            var place = _rows.Place(page, PanelWidth);
            ShowPlace(new Rect(0, Math.Max(0, place.Y + (spot.Y * place.Height) - (_scroll.Viewport.Height / 3)), 1, 1));
        }
    }
}
