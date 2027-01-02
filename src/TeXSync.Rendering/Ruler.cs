using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using TeXSync.Model;
using IndentMarker = TeXSync.Rendering.DocumentEditor.IndentMarker;

namespace TeXSync.Rendering;

/// <summary>
/// Regla horizontal sobre las páginas, como la de Word: los márgenes en gris, la escala en centímetros desde el
/// margen, las marcas de sangría del párrafo del cursor y sus tabulaciones. Se arrastran las sangrías, los
/// márgenes y las tabulaciones; un clic en la regla pone una tabulación del tipo elegido en el cuadro de la
/// izquierda, y arrastrarla fuera la quita.
/// </summary>
internal sealed class Ruler : Control
{
    public const double Thickness = 24;

    /// <summary>Cuadro del tipo de tabulación, a la izquierda.</summary>
    private const double Selector = Thickness;

    /// <summary>Distancia a la que el ratón atrapa una marca.</summary>
    private const double Reach = 5;

    /// <summary>Paso al que se ajustan las marcas al arrastrar (sin Alt): un cuarto de centímetro.</summary>
    private const double Snap = Units.DipPerInch / 2.54 / 4;

    private static readonly IBrush MarginBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xC9, 0xCC, 0xD3));
    private static readonly IBrush Paper = Brushes.White;
    private static readonly IBrush Ink = new ImmutableSolidColorBrush(Color.FromRgb(0x4A, 0x4D, 0x55));
    private static readonly IBrush Marker = new ImmutableSolidColorBrush(Color.FromRgb(0xF4, 0xF5, 0xF7));
    private static readonly IPen InkPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x4A, 0x4D, 0x55)), 1);
    private static readonly ImmutablePen TabPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x22, 0x24, 0x28)), 1.5);
    private static readonly IPen GuidePen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x33, 0x88, 0xFF)), 1, new ImmutableDashStyle([2, 2], 0));

    private static readonly TabAlignment[] Kinds = [TabAlignment.Left, TabAlignment.Center, TabAlignment.Right, TabAlignment.DecimalPoint];

    private readonly DocumentView _view;
    private Drag? _drag;

    /// <summary>Dónde puso una tabulación el último clic: si era el primero de dos, se quita.</summary>
    private double? _added;

    public Ruler(DocumentView view)
    {
        _view = view;
        Height = Thickness;
        ClipToBounds = true;
    }

    /// <summary>Tipo de las tabulaciones que pone un clic.</summary>
    public TabAlignment Kind { get; set; } = TabAlignment.Left;

    /// <summary>Lo que se arrastra: una sangría, una tabulación, un margen o una tabulación nueva.</summary>
    private abstract record Drag(double X)
    {
        public bool Moved { get; init; }
    }

    private sealed record IndentDrag(IndentMarker Marker, double X) : Drag(X);

    private sealed record TabDrag(TabStop Tab, double X, bool Away = false) : Drag(X);

    private sealed record MarginDrag(bool Right, double X) : Drag(X);

    private sealed record NewTab(double X) : Drag(X);

    /// <summary>Hoja en pantalla: dónde empieza y a qué escala.</summary>
    private (DocumentEditor.RulerState State, double Origin, double Zoom)? Frame()
    {
        if (_view.Editor?.Ruler() is not { } state || _view.PageCenter() is not { } center)
        {
            return null;
        }

        var zoom = _view.Zoom;
        return (state, center - (state.PageWidth * zoom / 2), zoom);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        DrawSelector(context);
        if (Frame() is not (var state, var origin, var zoom))
        {
            return;
        }

        double Screen(double x) => origin + (x * zoom);
        var top = 3d;
        var bottom = Thickness - 3;
        using (context.PushClip(new Rect(Selector + 2, 0, Math.Max(Bounds.Width - Selector - 2, 0), Thickness)))
        {
            context.FillRectangle(MarginBrush, new Rect(Screen(0), top, state.PageWidth * zoom, bottom - top));
            context.FillRectangle(Paper, new Rect(Screen(state.Left), top, state.Width * zoom, bottom - top));
            DrawScale(context, state, Screen, top, bottom);
            foreach (var tab in state.Tabs)
            {
                if (_drag is TabDrag { Moved: true } dragged && dragged.Tab == tab)
                {
                    continue;
                }

                DrawTab(context, Screen(state.X(tab)), tab.Alignment, bottom);
            }

            var shown = Preview(state);
            DrawIndents(context, shown, Screen);
            switch (_drag)
            {
                case TabDrag { Moved: true, Away: false } tab:
                    DrawTab(context, Screen(tab.X), tab.Tab.Alignment, bottom);
                    break;
                case NewTab tab:
                    DrawTab(context, Screen(tab.X), Kind, bottom);
                    break;
            }

            if (_drag is { Moved: true } drag)
            {
                context.DrawLine(GuidePen, new Point(Screen(drag.X), 0), new Point(Screen(drag.X), Thickness));
            }
        }
    }

    /// <summary>Estado con la sangría o el margen que se arrastra ya en su sitio, para dibujarlo.</summary>
    private DocumentEditor.RulerState Preview(DocumentEditor.RulerState state) => _drag switch
    {
        IndentDrag { Moved: true, Marker: IndentMarker.FirstLine } d => state with { FirstLine = d.X - state.Left - state.LeftIndent },
        IndentDrag { Moved: true, Marker: IndentMarker.Hanging } d => state with
        {
            LeftIndent = d.X - state.Left,
            FirstLine = state.Left + state.LeftIndent + state.FirstLine - d.X,
        },
        IndentDrag { Moved: true, Marker: IndentMarker.Left } d => state with { LeftIndent = d.X - state.Left },
        IndentDrag { Moved: true, Marker: IndentMarker.Right } d => state with { RightIndent = state.Left + state.Width - d.X },
        MarginDrag { Moved: true, Right: false } d => state with { Width = state.Left + state.Width - d.X, Left = d.X },
        MarginDrag { Moved: true, Right: true } d => state with { Width = d.X - state.Left },
        _ => state,
    };

    /// <summary>Centímetros desde el borde del texto hacia los dos lados, con número cada centímetro.</summary>
    private static void DrawScale(DrawingContext context, DocumentEditor.RulerState state, Func<double, double> screen, double top, double bottom)
    {
        var cm = Units.DipPerInch / 2.54;
        var middle = (top + bottom) / 2;
        var quarters = (int)Math.Ceiling(Math.Max(state.Left, state.PageWidth - state.Left) / cm * 4);
        for (var q = -quarters; q <= quarters; q++)
        {
            var x = state.Left + (q * cm / 4);
            if (x < 0 || x > state.PageWidth || q == 0)
            {
                continue;
            }

            var sx = Math.Round(screen(x)) + 0.5;
            if (q % 4 == 0)
            {
                var label = new FormattedText(
                    Math.Abs(q / 4).ToString(System.Globalization.CultureInfo.CurrentCulture), System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Typeface.Default, 9, Ink);
                context.DrawText(label, new Point(sx - (label.Width / 2), middle - (label.Height / 2)));
            }
            else
            {
                var half = q % 2 == 0 ? 3 : 1.5;
                context.DrawLine(InkPen, new Point(sx, middle - half), new Point(sx, middle + half));
            }
        }
    }

    private static void DrawIndents(DrawingContext context, DocumentEditor.RulerState state, Func<double, double> screen)
    {
        var first = screen(state.X(IndentMarker.FirstLine));
        var left = screen(state.X(IndentMarker.Left));
        var right = screen(state.X(IndentMarker.Right));
        Triangle(context, first, 1.5, 9);
        Triangle(context, left, 17, 12.5);
        context.DrawRectangle(Marker, InkPen, new Rect(left - 4.5, 17, 9, 5.5));
        Triangle(context, right, 19, 12.5);
    }

    /// <summary>Triángulo de sangría con la punta en <paramref name="tip"/>.</summary>
    private static void Triangle(DrawingContext context, double x, double y, double tip)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(x - 4.5, y), true);
            g.LineTo(new Point(x + 4.5, y));
            g.LineTo(new Point(x, tip));
            g.EndFigure(true);
        }

        context.DrawGeometry(Marker, InkPen, geometry);
    }

    /// <summary>Signo de una tabulación: └ izquierda, ┴ centro, ┘ derecha, ┴· decimal.</summary>
    private static void DrawTab(DrawingContext context, double x, TabAlignment alignment, double bottom)
    {
        var y = bottom - 2;
        x = Math.Round(x) + 0.5;
        context.DrawLine(TabPen, new Point(x, y - 7), new Point(x, y));
        switch (alignment)
        {
            case TabAlignment.Left:
                context.DrawLine(TabPen, new Point(x - 0.75, y), new Point(x + 6, y));
                break;
            case TabAlignment.Right:
                context.DrawLine(TabPen, new Point(x - 6, y), new Point(x + 0.75, y));
                break;
            default:
                context.DrawLine(TabPen, new Point(x - 5, y), new Point(x + 5, y));
                if (alignment == TabAlignment.DecimalPoint)
                {
                    context.FillRectangle(TabPen.Brush!, new Rect(x + 2, y - 5, 2, 2));
                }

                break;
        }
    }

    private void DrawSelector(DrawingContext context)
    {
        var box = new Rect(2.5, 2.5, Selector - 5, Thickness - 5);
        context.DrawRectangle(Marker, InkPen, box);
        DrawTab(context, box.Center.X - (Kind == TabAlignment.Left ? 3 : Kind == TabAlignment.Right ? -3 : 0), Kind, box.Bottom - 2);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetPosition(this);
        if (point.X < Selector)
        {
            Kind = Kinds[(Array.IndexOf(Kinds, Kind) + 1) % Kinds.Length];
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (Frame() is not (var state, var origin, var zoom) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var x = (point.X - origin) / zoom;
        var hit = Hit(state, x, point.Y, zoom);
        if (e.ClickCount == 2 && hit is IndentDrag && _view.SetUpParagraph is { } indents)
        {
            (_drag, _added) = (null, null);
            e.Handled = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(indents);
            return;
        }

        if (e.ClickCount == 2 && _view.SetUpPage is { } setUp)
        {
            // El primer clic en la parte blanca puso una tabulación que no se quería.
            if (_added is { } added && state.Tabs.FirstOrDefault(t => Math.Abs(state.X(t) - added) < 1) is { } tab)
            {
                _view.Editor?.MoveTab(tab, null);
            }

            (_drag, _added) = (null, null);
            e.Handled = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(setUp);
            return;
        }

        _added = null;
        _drag = hit;
        if (_drag is not null)
        {
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
        }
    }

    /// <summary>Qué hay bajo el ratón: primero las sangrías y las tabulaciones; luego los bordes de margen.</summary>
    private static Drag? Hit(DocumentEditor.RulerState state, double x, double y, double zoom)
    {
        var reach = Reach / zoom;
        var middle = Thickness / 2;
        IndentMarker[] markers = y < middle
            ? [IndentMarker.FirstLine, IndentMarker.Right]
            : y > Thickness - 7 ? [IndentMarker.Left, IndentMarker.Right] : [IndentMarker.Hanging, IndentMarker.Right];
        foreach (var marker in markers)
        {
            if (Math.Abs(x - state.X(marker)) <= reach)
            {
                return new IndentDrag(marker, state.X(marker));
            }
        }

        foreach (var tab in state.Tabs)
        {
            if (y > middle && x >= state.X(tab) - reach && x <= state.X(tab) + reach)
            {
                return new TabDrag(tab, state.X(tab));
            }
        }

        if (state.Margins)
        {
            if (Math.Abs(x - state.Left) <= reach)
            {
                return new MarginDrag(false, state.Left);
            }

            if (Math.Abs(x - (state.Left + state.Width)) <= reach)
            {
                return new MarginDrag(true, state.Left + state.Width);
            }
        }

        return x > state.Left && x < state.Left + state.Width ? new NewTab(Snapped(state, x, false)) : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (Frame() is not (var state, var origin, var zoom))
        {
            return;
        }

        var x = (point.X - origin) / zoom;
        if (_drag is null)
        {
            Cursor = state.Margins && (Math.Abs(x - state.Left) <= Reach / zoom || Math.Abs(x - state.Left - state.Width) <= Reach / zoom)
                && Hit(state, x, point.Y, zoom) is MarginDrag
                ? new Cursor(StandardCursorType.SizeWestEast)
                : Cursor.Default;
            return;
        }

        var snapped = Snapped(state, x, e.KeyModifiers.HasFlag(KeyModifiers.Alt));
        _drag = _drag switch
        {
            TabDrag tab => tab with { X = snapped, Moved = true, Away = point.Y < -Thickness || point.Y > 2 * Thickness },
            NewTab tab => tab with { X = snapped, Moved = true },
            var drag => drag with { X = snapped, Moved = true },
        };
        InvalidateVisual();
    }

    /// <summary>Ajusta al cuarto de centímetro más cercano, medido desde el borde del texto.</summary>
    private static double Snapped(DocumentEditor.RulerState state, double x, bool free)
    {
        x = Math.Clamp(x, 0, state.PageWidth);
        return free ? x : state.Left + (Math.Round((x - state.Left) / Snap) * Snap);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag is not { } drag || _view.Editor is not { } editor)
        {
            return;
        }

        _drag = null;
        e.Pointer.Capture(null);
        switch (drag)
        {
            case IndentDrag { Moved: true } indent:
                editor.MoveIndent(indent.Marker, indent.X);
                break;
            case TabDrag { Away: true } tab:
                editor.MoveTab(tab.Tab, null);
                break;
            case TabDrag { Moved: true } tab:
                editor.MoveTab(tab.Tab, tab.X);
                break;
            case MarginDrag { Moved: true } margin:
                editor.MoveMargin(margin.Right, margin.X);
                break;
            case NewTab tab:
                _added = tab.Moved || editor.Ruler() is { } now && now.Tabs.Any(t => Math.Abs(now.X(t) - tab.X) < 1) ? null : tab.X;
                editor.AddTab(tab.X, Kind);
                break;
        }

        _view.Focus();
        InvalidateVisual();
        e.Handled = true;
    }
}
