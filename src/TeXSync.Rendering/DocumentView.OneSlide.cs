using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace TeXSync.Rendering;

/// <summary>
/// Una diapositiva a la vez, como en PowerPoint: cada una ocupa la ventana entera y la rueda pasa a la siguiente. Al alejar el
/// zoom se vuelven a ver todas seguidas, y al acercarlo, la rueda recorre la que no cabe.
/// </summary>
public sealed partial class DocumentView
{
    private const double Gap = 24;

    /// <summary>Si no llega a esta parte del ancho ni del alto de la ventana, se ha alejado para ver varias.</summary>
    private const double Alone = 0.55;

    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private double _wheel;
    private long _wheeled;
    private double _slideHeight;

    /// <summary>El alto de la ventana y el de la diapositiva para los que están colocadas.</summary>
    private (double Window, double Slide) _spaced;

    /// <summary>Una presentación se enseña de una en una diapositiva.</summary>
    public bool OneSlide { get; set; }

    /// <summary>Cuánto se ha avanzado, de 0 a 1: para llevar juntas dos vistas que no tienen los mismos bloques.</summary>
    public double Progress
    {
        get => _scroll.Extent.Height - _scroll.Viewport.Height is > 1 and var room ? Math.Clamp(_scroll.Offset.Y / room, 0, 1) : 0;
        set => _scroll.Offset = _scroll.Offset.WithY(Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height) * Math.Clamp(value, 0, 1));
    }

    /// <summary>El alto de cada diapositiva con su hueco, si se ven de una en una y caben enteras; 0 si no.</summary>
    private double SlideHeight => OneSlide && HasSlides && _slots.Count > 0 && _scroll.Viewport.Height is > 0 and var view
        && _slots.Max(s => s.Page.Size.Height) * Zoom is var tall && tall <= view && (tall > view * Alone || _slots.Max(s => s.Page.Size.Width) * Zoom > _scroll.Viewport.Width * Alone) ? view : 0;

    /// <summary>Lo que hay de una diapositiva a la siguiente: el alto de la ventana, con los píxeles que se redondeen.</summary>
    private double SlideStep => _slots.Count > 1 && _scroll.Extent.Height > _scroll.Viewport.Height ? (_scroll.Extent.Height - _scroll.Viewport.Height) / (_slots.Count - 1) : _slideHeight;

    /// <summary>La diapositiva que está en la ventana, desde 0.</summary>
    private int SlideInView => Math.Clamp((int)Math.Round(_scroll.Offset.Y / SlideStep), 0, _slots.Count - 1);

    private void BuildOneSlide()
    {
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            if (_slideHeight > 0)
            {
                ShowSlide(SlideInView);
            }
        };
        _scroll.ScrollChanged += (_, e) =>
        {
            if (e.ViewportDelta != default)
            {
                PlaceSheets();
            }
            else if (e.OffsetDelta != default)
            {
                _pages.ItemsPanelRoot?.InvalidateMeasure();
            }

            _settle.Stop();
            if (_slideHeight > 0 && Math.Abs(_scroll.Offset.Y - (SlideInView * SlideStep)) > 0.5)
            {
                _settle.Start(); // La barra o el cursor la dejaron a medias.
            }
        };
    }

    /// <summary>Dónde va cada hoja con el zoom, el documento y la ventana de ahora.</summary>
    private SheetRows _rows = new([], default, Gap);

    internal SheetRows Rows => _rows;

    /// <summary>El trozo de las hojas que se ve.</summary>
    internal Rect Viewport => new(new Point(_scroll.Offset.X, _scroll.Offset.Y), _scroll.Viewport);

    private double PanelWidth => Math.Max(_rows.Extent.Width, _scroll.Viewport.Width);

    /// <summary>Lleva la ventana a un sitio y crea sus hojas.</summary>
    internal void ShowPlace(Rect place)
    {
        _scroll.Offset = _scroll.Offset.WithY(place.Y);
        _pages.ItemsPanelRoot?.InvalidateMeasure();
        _scroll.UpdateLayout();
    }

    /// <summary>Coloca las hojas de nuevo, sin cambiar de diapositiva si se ven de una en una.</summary>
    private void PlaceSheets()
    {
        var height = SlideHeight;
        var spaced = (height, height > 0 ? _slots.Max(s => s.Page.Size.Height) * Zoom : 0);
        var moved = _spaced != spaced;
        var slide = !moved ? 0 : _slideHeight > 0 ? SlideInView : (MostVisiblePage() ?? 1) - 1;
        (_spaced, _slideHeight) = (spaced, height);
        var (old, top) = (_rows, _scroll.Offset.Y);
        _rows = new SheetRows([.. _slots.Select(s => s.Page.Size * Zoom)], _scroll.Viewport, Gap, height);
        _pages.ItemsPanelRoot?.InvalidateMeasure();
        _pages.ItemsPanelRoot?.InvalidateArrange();
        if (!moved)
        {
            if (old.Columns != _rows.Columns && old.Count > 0)
            {
                // Con otras hojas por fila, la primera que se veía sigue arriba.
                var held = Math.Min(old.RowAt(top), _rows.Count - 1);
                _scroll.UpdateLayout();
                _scroll.Offset = _scroll.Offset.WithY(top <= Gap ? 0 : _rows.Place(held, 0).Y + top - old.Place(held, 0).Y);
            }

            return;
        }

        _scroll.UpdateLayout();
        if (height > 0)
        {
            ShowSlide(slide);
        }
        else
        {
            _pages.ScrollIntoView(Math.Clamp(slide, 0, Math.Max(0, _slots.Count - 1)));
        }
    }

    private void ShowSlide(int slide)
    {
        slide = Math.Clamp(slide, 0, _slots.Count - 1);
        _pages.ScrollIntoView(slide);
        _scroll.Offset = _scroll.Offset.WithY(slide * SlideStep);
    }

    /// <summary>Pasa de diapositiva con la rueda o el touchpad, que avisa de trozos de paso.</summary>
    private bool WheelSlide(PointerWheelEventArgs e)
    {
        if (_slideHeight <= 0 || e.Delta.Y == 0)
        {
            return false;
        }

        var now = Environment.TickCount64;
        _wheel = now - _wheeled > 250 || Math.Sign(_wheel) != Math.Sign(e.Delta.Y) ? e.Delta.Y : _wheel + e.Delta.Y;
        _wheeled = now;
        if (Math.Abs(_wheel) >= 1)
        {
            ShowSlide(SlideInView - Math.Sign(_wheel));
            _wheel = 0;
        }

        return true;
    }
}
