using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Cuando cambia lo que rodea al documento (un panel, la cinta, las vistas), cada cosa se ve ir desde donde estaba. La ventana se
/// maqueta una sola vez, ya como queda, y lo que se mueve son imágenes: ni la hoja se vuelve a componer en cada cuadro ni hay que
/// esperar para escribir o pulsar. De lo que se cierra queda una foto que se va.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Se está cambiando ya: lo que se cierre o se abra dentro va en el mismo movimiento.</summary>
    private bool _rearranging;

    /// <summary>Las fotos de lo que se cerró, mientras se van.</summary>
    private readonly Dictionary<Control, Image> _ghosts = [];

    /// <summary>Lo que se abre y se cierra a un lado del documento.</summary>
    private Control[] Sides => [NavigationPane, FilesBar, SideBar, Strip, Banner];

    /// <summary>Hace el cambio y mueve hasta su sitio nuevo todo lo que cambió de sitio.</summary>
    /// <param name="views">Cambia lo que se ve del documento, y no solo lo de alrededor.</param>
    /// <param name="ribbon">Cambia la forma de la cinta.</param>
    private void Rearrange(Action change, bool views = false, bool ribbon = false)
    {
        if (_rearranging || _placing || !Motion.Enabled || !IsVisible || !Main.IsVisible || Stage.Bounds is not { Width: > 0, Height: > 0 })
        {
            change();
            return;
        }

        var sides = Sides.Where(s => s.IsVisible).ToDictionary(s => s, s => (Place: PlaceIn(s), Photo: Photo(s)));
        var fixeds = Main.Children.Concat(Stage.Children).Where(c => c.IsVisible && c is not Image && c != Stage).ToDictionary(c => c, PlaceIn);
        var ribbonPhoto = ribbon && RibbonScale.IsVisible && !_ribbonOpen ? Photo(RibbonScale) : null;
        var panes = new Control[] { WritePane, SidePane }.Where(p => views && p.IsVisible).ToDictionary(p => p, p => (Place: PlaceIn(p), Photo: WritePane.IsVisible && SidePane.IsVisible ? Photo(p) : null));
        var notes = NotesPane.IsVisible ? PlaceIn(NotesPane) : default;
        var sheet = LeadingSheet();
        var sheets = views ? [] : SheetViews().Select(v => (View: v, Sheet: SheetOf(v))).Where(v => v.Sheet is not null).Select(v => (v.View, v.Sheet!.Value.Page, v.Sheet.Value.Place)).ToList();
        var pane = SidePane.IsVisible ? PlaceIn(SidePane) : default;

        // Al bajar o crecer, a la hoja le falta por debajo lo que ya no cabe: mientras se mueve, se ve en una foto de antes.
        (Rect Place, Image? Photo) rest = views ? sheet is { View: var read } ? (Place: PlaceIn(read), Photo: Photo(read)) : default : ribbon ? (PlaceIn(Desk), Photo(Desk)) : default;
        _rearranging = true;
        try
        {
            change();
            Main.UpdateLayout();
            if (_placing)
            {
                PlaceViews(); // Su zoom y su sitio, ahora: si esperan, se ve un cuadro sin ellos.
            }

            if (_pdf is { Fits: true } pdf)
            {
                pdf.Fit();
            }

            Main.UpdateLayout();
        }
        finally
        {
            _rearranging = false;
        }

        MoveRibbon(fixeds, ribbonPhoto);
        MoveSides(sides);
        var desk = MoveRest(fixeds);
        MoveNotes(notes, desk);
        if (views)
        {
            MoveViews(sheet, rest, panes, desk);
        }
        else
        {
            MoveSheets(sheets, pane, desk);
            if (desk.Y < -1 && rest.Photo is not null)
            {
                Behind(rest.Photo, default, default, 1);
            }
            else
            {
                Drop(rest.Photo);
            }
        }
    }

    /// <summary>Las notas del orador van bajo la diapositiva y con su ancho.</summary>
    private void MoveNotes(Rect before, Vector desk)
    {
        if (before.Width > 0 && NotesPane.IsVisible && PlaceIn(NotesPane) is { Width: > 0 } now && now != before)
        {
            _ = Motion.CarryAsync(NotesPane, before.Position - now.Position - desk, before.Width / now.Width, Motion.Panel);
        }
    }

    private Rect PlaceIn(Control control) => new(control.TranslatePoint(default, Main) ?? default, control.Bounds.Size);

    /// <summary>La cinta no se mueve: el documento la descubre al bajar y la tapa al subir, como una persiana.</summary>
    private void MoveRibbon(Dictionary<Control, Rect> before, Image? photo)
    {
        var old = before.GetValueOrDefault(RibbonScale);
        var now = RibbonScale.IsVisible ? PlaceIn(RibbonScale) : default;
        var floats = RibbonScale.Margin.Bottom < 0;
        if (photo is null || floats || old.Height <= now.Height + 1)
        {
            Drop(photo);
            if (!floats && now.Height > old.Height + 1)
            {
                Uncover();
            }

            return;
        }

        Leave(RibbonScale, photo, old, default, under: true);

        async void Uncover()
        {
            RibbonScale.ZIndex = -1;
            await Task.Delay(TimeSpan.FromMilliseconds(Motion.Panel + 60));
            RibbonScale.ZIndex = 5;
        }
    }

    /// <summary>Un panel que se abre entra desde su borde y el que se cierra sale por él. Si uno releva a otro, el sitio ya está hecho y solo cambia lo de dentro.</summary>
    private void MoveSides(Dictionary<Control, (Rect Place, Image? Photo)> before)
    {
        var opened = Sides.Where(s => s.IsVisible && !before.ContainsKey(s)).ToList();
        foreach (var (side, (place, photo)) in before)
        {
            if (side.IsVisible)
            {
                Drop(photo);
            }
            else if (photo is not null && opened.Any(o => DockPanel.GetDock(o) == DockPanel.GetDock(side)))
            {
                Leave(side, photo, place, default, fades: true);
            }
            else if (photo is not null)
            {
                Leave(side, photo, place, Outside(side, place.Size));
            }
        }

        foreach (var side in opened)
        {
            if (before.Keys.Any(s => !s.IsVisible && DockPanel.GetDock(s) == DockPanel.GetDock(side)))
            {
                _ = Motion.EnterAsync((side as Border)?.Child, Motion.Near, 0, Motion.Menu);
                continue;
            }

            var from = Recall(side) ?? Outside(side, side.Bounds.Size);
            _ = Motion.CarryAsync(side, from, 1, Motion.Panel);
        }

        static Vector Outside(Control side, Size size) => DockPanel.GetDock(side) switch
        {
            Dock.Left => new(-size.Width, 0),
            Dock.Top => new(0, -size.Height),
            _ => new(size.Width, 0),
        };
    }

    /// <summary>Lo que sigue a la vista y está en otro sitio porque algo creció o menguó encima. Devuelve lo que se mueve el documento.</summary>
    private Vector MoveRest(Dictionary<Control, Rect> before)
    {
        var desk = default(Vector);
        foreach (var (control, old) in before)
        {
            if (!control.IsVisible || control == RibbonScale || control == TitleBar)
            {
                continue;
            }

            // La barra de buscar va pegada a la derecha; lo demás, a la izquierda. Los paneles de un lado solo suben y bajan.
            var now = PlaceIn(control);
            var moved = new Vector(control == FindIsland ? old.X - now.X : 0, old.Y - now.Y);
            if (Math.Abs(moved.X) > 1 || Math.Abs(moved.Y) > 1)
            {
                if (control == Desk)
                {
                    desk = moved;
                }

                _ = Motion.CarryAsync(control, moved, 1, Motion.Panel);
            }
        }

        return desk;
    }

    /// <summary>La hoja que se lee va hasta su sitio y su tamaño nuevos. Devuelve la vista en la que está, si es la misma hoja.</summary>
    /// <param name="rest">La foto de cómo se veía, que la acompaña por detrás.</param>
    /// <param name="desk">Lo que ya se mueve el sitio del documento.</param>
    private Control? MoveSheet((Control View, int Page, Rect Place)? before, (Rect Place, Image? Photo) rest, Vector desk)
    {
        if (before is not { } old || LeadingView() is not { } leads || PlaceOf(leads, old.Page) is not { Width: > 0 } place)
        {
            Drop(rest.Photo);
            return null;
        }

        var now = (View: leads, Place: place);
        if (!MoveSheet(now.View, old.Place, now.Place, desk))
        {
            Drop(rest.Photo);
            return null; // Se ve otra parte: no hay camino que seguir.
        }

        var scale = old.Place.Width / now.Place.Width;
        if (rest.Photo is not null && scale < 0.995)
        {
            Behind(rest.Photo, rest.Place.Position - PlaceIn(Desk).Position, now.Place.Position + ((rest.Place.Position - old.Place.Position) / scale) - rest.Place.Position, 1 / scale);
        }
        else
        {
            Drop(rest.Photo);
        }

        return now.View;
    }

    /// <summary>Lleva una vista a su sitio de forma que su hoja salga de donde se veía. Dice si había un camino que seguir.</summary>
    private bool MoveSheet(Control view, Rect old, Rect now, Vector carried)
    {
        var scale = old.Width / now.Width;
        var corner = PlaceIn(view).Position;
        var from = old.Position - carried - corner - ((now.Position - corner) * scale);
        if (Math.Abs(from.X) > Stage.Bounds.Width * 2 || Math.Abs(from.Y) > Stage.Bounds.Height * 2 || scale is < 0.2 or > 5)
        {
            return false;
        }

        if (Math.Abs(from.X) > 1 || Math.Abs(from.Y) > 1 || Math.Abs(scale - 1) > 0.005)
        {
            _ = Motion.CarryAsync(view, from, scale, Motion.Panel);
        }

        return true;
    }

    /// <summary>Lo de alrededor dejó otro sitio a las vistas: cada una sigue con su hoja, y el otro lado va entero.</summary>
    private void MoveSheets(List<(Control View, int Page, Rect Place)> before, Rect pane, Vector desk)
    {
        var moved = pane.Width > 0 && SidePane.IsVisible ? pane.Position - PlaceIn(SidePane).Position - desk : default(Vector);
        if (moved.Length > 1)
        {
            _ = Motion.CarryAsync(SidePane, moved, 1, Motion.Panel);
            _ = Motion.CarryAsync(SplitGrip, moved, 1, Motion.Panel);
        }

        foreach (var (view, page, place) in before)
        {
            if (OnScreen(view) && PlaceOf(view, page) is { Width: > 0 } now)
            {
                MoveSheet(view, place, now, SideHost.IsVisualAncestorOf(view) ? desk + moved : desk);
            }
        }
    }

    /// <summary>
    /// La hoja sigue a la vista y va a su sitio. Lo que llega a su lado entra por el borde que le toca, y lo que sobra sale por él.
    /// </summary>
    private void MoveViews((Control View, int Page, Rect Place)? sheet, (Rect Place, Image? Photo) rest, Dictionary<Control, (Rect Place, Image? Photo)> before, Vector desk)
    {
        var follows = MoveSheet(sheet, rest, desk);
        var stays = follows is null ? null : follows == SideHost.Child ? SidePane : WritePane;

        // Al quedarse solo el resultado, la hoja que se escribía es la que crece y sale la de al lado; en LaTeX sale el código.
        var leaves = before.Count < 2 || (WritePane.IsVisible && SidePane.IsVisible) ? null : WritePane.IsVisible || !IsLatex ? SidePane : WritePane;
        foreach (var (pane, (place, photo)) in before)
        {
            if (photo is not null && pane == leaves)
            {
                Leave(pane, photo, place, Away(pane, place.Size));
            }
            else
            {
                Drop(photo);
            }
        }

        foreach (var pane in new Control[] { WritePane, SidePane }.Where(p => p.IsVisible && p != stays))
        {
            if (!(WritePane.IsVisible && SidePane.IsVisible))
            {
                if (!before.ContainsKey(pane))
                {
                    _ = Motion.EnterAsync(pane, 0, 0, Motion.Panel); // Lo de antes no tiene nada en común con lo de ahora.
                }
            }
            else if (before.Count < 2)
            {
                var from = Away(pane, pane.Bounds.Size);
                if (before.ContainsKey(pane))
                {
                    continue; // El código, que ya estaba en su sitio.
                }

                _ = Motion.CarryAsync(pane, from, 1, Motion.Panel);
                _ = Motion.CarryAsync(SplitGrip, from, 1, Motion.Panel);
            }
            else if ((Vector)(before[pane].Place.Position - PlaceIn(pane).Position) is { Length: > 40 } swapped)
            {
                _ = Motion.CarryAsync(pane, swapped, 1, Motion.Panel); // Se cambiaron los lados.
            }
        }

        // Hacia qué borde queda cada uno.
        Vector Away(Control pane, Size size) => (_stacked ? new Vector(0, size.Height) : new Vector(size.Width, 0)) * (_swapped == (pane == SidePane) ? -1 : 1);
    }

    /// <summary>Pone detrás de las vistas una foto de cómo estaban, que se mueve con ellas.</summary>
    private async void Behind(Image photo, Point place, Vector to, double scale)
    {
        photo.Margin = new Thickness(place.X, place.Y, -photo.Width, -photo.Height);
        Grid.SetColumnSpan(photo, 3);
        Grid.SetRowSpan(photo, 3);
        Desk.Children.Insert(0, photo);
        SidePane.Classes.Set("clear", !WritePane.IsVisible);
        if (to == default)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Motion.Panel + 60));
        }
        else
        {
            await Motion.SlideAsync(photo, default, to, Motion.Panel, scale: scale);
        }

        SidePane.Classes.Remove("clear");
        Drop(photo);
    }

    /// <summary>La vista que se lee: la de las páginas o, en la vista previa, la del resultado.</summary>
    private Control? LeadingView() => _pdf is { } pdf ? pdf : OnScreen(Pages) ? Pages : OnScreen(_side) && _shownKind == SideKind.Page ? _side : null;

    private (Control View, int Page, Rect Place)? LeadingSheet() => LeadingView() is { } view && SheetOf(view) is { } sheet ? (view, sheet.Page, sheet.Place) : null;

    /// <summary>Las vistas con hojas que hay ahora a cada lado.</summary>
    private IEnumerable<Control> SheetViews() => new Control?[] { _pdf, MainHost.Child, SideHost.Child }.Where(v => v is DocumentView or PdfView && OnScreen(v)).Select(v => v!).Distinct();

    /// <summary>La hoja que más se ve en una vista, y su sitio en la ventana.</summary>
    private (int Page, Rect Place)? SheetOf(Control view) =>
        (view is DocumentView { SheetInView.Page: var shown } ? shown : (view as PdfView)?.ShownPage) is { } page && PlaceOf(view, page) is { } place ? (page, place) : null;

    private Rect? PlaceOf(Control view, int page) =>
        (view is DocumentView pages ? pages.PlaceOf(page) : (view as PdfView)?.PlaceOf(page))?.Translate(view.TranslatePoint(default, Main) ?? default);

    // ---- Las fotos de lo que se cierra ----

    /// <summary>Una foto de algo que se ve; <c>null</c> si no ocupa nada.</summary>
    private Image? Photo(Control control)
    {
        if (control.Bounds is not { Width: >= 1, Height: >= 1 } area)
        {
            return null;
        }

        var picture = new RenderTargetBitmap(PixelSize.FromSize(area.Size, RenderScaling), new Vector(96 * RenderScaling, 96 * RenderScaling));
        picture.Render(control);
        return new Image { Source = picture, Width = area.Width, Height = area.Height, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    }

    /// <summary>Pone la foto donde estaba lo que se cerró y la lleva hasta que no se ve.</summary>
    /// <param name="under">Debajo del documento, que la va tapando.</param>
    /// <param name="over">Justo encima de esta pantalla, en vez de sobre el documento.</param>
    private async void Leave(Control source, Image photo, Rect place, Vector to, bool fades = false, double milliseconds = Motion.Panel, bool under = false, Control? over = null)
    {
        var from = Motion.Drift(source)?.Place ?? default;
        _ = Recall(source);
        _ghosts[source] = photo;
        if (over?.Parent is Panel whole)
        {
            whole.Children.Insert(whole.Children.IndexOf(over) + 1, photo);
        }
        else
        {
            photo.Margin = new Thickness(place.X - PlaceIn(Stage).X, place.Y - PlaceIn(Stage).Y, 0, 0);
            photo.ZIndex = under ? -1 : 1;
            Stage.Children.Add(photo);
        }

        await Motion.SlideAsync(photo, from, to, milliseconds, fades);
        if (_ghosts.GetValueOrDefault(source) == photo)
        {
            _ghosts.Remove(source);
        }

        Drop(photo);
    }

    /// <summary>Lo que se iba vuelve: se quita su foto y se dice por dónde iba.</summary>
    private Vector? Recall(Control source)
    {
        if (!_ghosts.Remove(source, out var photo))
        {
            return null;
        }

        var place = Motion.Drift(photo)?.Place;
        Drop(photo);
        return place;
    }

    private static void Drop(Image? photo)
    {
        if (photo?.Source is RenderTargetBitmap picture)
        {
            (photo.Parent as Panel)?.Children.Remove(photo);
            photo.Source = null;
            picture.Dispose();
        }
    }
}
