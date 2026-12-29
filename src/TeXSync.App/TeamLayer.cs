using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using TeXSync.Collaboration;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Las flechitas de los demás sobre el código y las páginas, con su nombre y su color, y su cursor y lo que tienen elegido en el
/// código. Si alguien está más arriba o más abajo de lo que se ve, un botón en el borde lleva ahí. Lo demás deja pasar el ratón.
/// </summary>
internal sealed class TeamLayer : Canvas
{
    private static readonly Color[] Colors = [.. new[] { "#A63A6B", "#0F766E", "#1D5FD1", "#B45309", "#7E22CE", "#4D7C0F", "#C42B2B", "#475569" }.Select(Color.Parse)];

    private static readonly Geometry Arrow = Geometry.Parse("M 0,0 L 5.4,17.2 L 8.6,9.8 L 16,7.4 Z");

    private readonly Dictionary<byte, Mark> _marks = [];
    private readonly Drawing _drawing;
    private Func<CharId, int?> _find = _ => null;
    private CodeEditor? _code;
    private DocumentView? _pages;
    private bool _moving;

    public TeamLayer()
    {
        ClipToBounds = true;
        _drawing = new Drawing(this);
        Children.Add(_drawing);
        SizeChanged += (_, e) => (_drawing.Width, _drawing.Height) = (e.NewSize.Width, e.NewSize.Height);
    }

    /// <summary>Se pidió ir a donde está alguien.</summary>
    public Action<byte>? GoTo { get; set; }

    /// <summary>Si se ven las flechitas; los cursores se ven siempre.</summary>
    public bool ShowsArrows
    {
        get;
        set
        {
            field = value;
            Refresh();
        }
    } = true;

    public static Color ColorOf(byte id) => Colors[id % Colors.Length];

    public void Start(CodeEditor code, DocumentView pages, Func<CharId, int?> find)
    {
        (_code, _pages, _find) = (code, pages, find);
        IsVisible = true;
    }

    public void Stop()
    {
        IsVisible = false;
        _marks.Clear();
        Refresh();
    }

    public Glance? LastOf(byte id) => _marks.TryGetValue(id, out var mark) ? mark.Glance : null;

    public void Look(Person person, Glance glance)
    {
        if (!_marks.TryGetValue(person.Id, out var mark))
        {
            _marks[person.Id] = mark = new Mark(new SolidColorBrush(ColorOf(person.Id)), person.Name);
        }

        // Sigue desde donde se veía: va suave hasta el sitio nuevo.
        var was = mark.Shown;
        mark.Glance = glance;
        mark.Shown = PlaceOf(glance);
        mark.Behind = Motion.Enabled && was is { } from && mark.Shown is { } to ? from + mark.Behind - to : default;
        Refresh();
    }

    /// <summary>Quien se fue o perdió la conexión deja de verse.</summary>
    public void Keep(IEnumerable<Person> people)
    {
        var here = people.Where(p => p.Connected).Select(p => p.Id).ToHashSet();
        foreach (var gone in _marks.Keys.Where(id => !here.Contains(id)).ToList())
        {
            _marks.Remove(gone);
        }

        Refresh();
    }

    /// <summary>Algo se movió: se desplazó, cambió el texto o el tamaño.</summary>
    public void Refresh()
    {
        if (!_moving && TopLevel.GetTopLevel(this) is { } window)
        {
            _moving = true;
            window.RequestAnimationFrame(Move);
        }
    }

    private static FormattedText Label(string text) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, weight: FontWeight.SemiBold), 12, Brushes.White) { MaxTextWidth = 180, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    private void Move(TimeSpan time)
    {
        _moving = false;
        var now = Stopwatch.GetTimestamp();
        var again = false;
        foreach (var mark in _marks.Values)
        {
            mark.Shown = PlaceOf(mark.Glance);
            var passed = Math.Min(64, Stopwatch.GetElapsedTime(mark.Moved, now).TotalMilliseconds);
            mark.Moved = now;
            mark.Behind *= Math.Exp(-passed / 55);
            if (mark.Behind.SquaredLength < 0.05)
            {
                mark.Behind = default;
            }

            again |= mark.Behind != default;
        }

        _drawing.InvalidateVisual();
        PlaceEdges();
        if (again)
        {
            Refresh();
        }
    }

    /// <summary>Dónde se ve una flechita en esta capa, aunque quede fuera; <c>null</c> si su lado no está abierto.</summary>
    private Point? PlaceOf(Glance glance) => glance.Side switch
    {
        Side.Code when _code is { IsEffectivelyVisible: true } code && _find(glance.Near) is { } offset && code.PointOf(offset, new Vector(glance.X, glance.Y)) is { } point => code.TranslatePoint(point, this),
        Side.Pages when _pages is { IsEffectivelyVisible: true } pages && pages.PointOf(glance.Page, new Point(glance.X, glance.Y)) is { } point => pages.TranslatePoint(point, this),
        _ => null,
    };

    private Rect? AreaOf(Side side)
    {
        Visual? view = side == Side.Code ? _code : _pages;
        if (view is not { IsEffectivelyVisible: true } || view.TranslatePoint(default, this) is not { } origin)
        {
            return null;
        }

        return side == Side.Code ? _code!.TextPlace.Area.Translate(origin) : new Rect(origin, view.Bounds.Size);
    }

    /// <summary>Pone en el borde a quien está fuera de lo que se ve.</summary>
    private void PlaceEdges()
    {
        var rows = new Dictionary<(Side, bool), int>();
        foreach (var (id, mark) in _marks)
        {
            var up = false;
            var shown = ShowsArrows && mark.Shown is { } at && AreaOf(mark.Glance.Side) is { } area && ((up = at.Y < area.Top) || at.Y > area.Bottom);
            if (!shown)
            {
                mark.Edge?.IsVisible = false;
                continue;
            }

            if (mark.Edge is null)
            {
                mark.Edge = new Button { Classes = { "teamEdge" }, Background = mark.Brush, Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeight.SemiBold, Padding = new Thickness(10, 4), CornerRadius = new CornerRadius(12) };
                mark.Edge.Click += (_, _) => GoTo?.Invoke(id);
                Children.Add(mark.Edge);
            }

            var place = AreaOf(mark.Glance.Side)!.Value;
            var row = rows[(mark.Glance.Side, up)] = rows.GetValueOrDefault((mark.Glance.Side, up)) + 1;
            mark.Edge.Content = $"{mark.Name} {(up ? "↑" : "↓")}";
            AutomationProperties.SetName(mark.Edge, $"Ir a donde está {mark.Name}");
            mark.Edge.IsVisible = true;
            mark.Edge.Measure(Size.Infinity);
            SetLeft(mark.Edge, place.Center.X - (mark.Edge.DesiredSize.Width / 2));
            SetTop(mark.Edge, up ? place.Top + 8 + ((row - 1) * 30) : place.Bottom - 8 - (row * 30));
        }

        foreach (var edge in Children.OfType<Button>().Where(b => _marks.Values.All(m => m.Edge != b)).ToList())
        {
            Children.Remove(edge);
        }
    }

    private sealed class Mark(SolidColorBrush brush, string name)
    {
        public readonly SolidColorBrush Brush = brush;
        public readonly string Name = name;
        public readonly FormattedText Tag = Label(name);
        public Glance Glance;
        public Point? Shown;

        /// <summary>Cuánto le falta para llegar a <see cref="Shown"/>.</summary>
        public Vector Behind;
        public long Moved;
        public Button? Edge;
    }

    /// <summary>Lo que solo se mira.</summary>
    private sealed class Drawing : Control
    {
        private readonly TeamLayer _owner;

        public Drawing(TeamLayer owner)
        {
            _owner = owner;
            IsHitTestVisible = false;
        }

        public override void Render(DrawingContext context)
        {
            if (_owner._code is { IsEffectivelyVisible: true } code && _owner.AreaOf(Side.Code) is { } text && code.TranslatePoint(default, _owner) is { } origin)
            {
                using var clip = context.PushClip(text);
                foreach (var mark in _owner._marks.Values)
                {
                    DrawCaret(context, code, origin, mark);
                }
            }

            if (!_owner.ShowsArrows)
            {
                return;
            }

            foreach (var mark in _owner._marks.Values)
            {
                if (mark.Shown is { } place && _owner.AreaOf(mark.Glance.Side) is { } area && area.Inflate(new Thickness(0, 0, 0, 4)).Contains(place))
                {
                    DrawArrow(context, area, place + mark.Behind, mark);
                }
            }
        }

        private void DrawCaret(DrawingContext context, CodeEditor code, Point origin, Mark mark)
        {
            if (mark.Glance.Caret is not { } name || _owner._find(name) is not { } caret || code.PointOf(caret) is not { } top)
            {
                return;
            }

            if (mark.Glance.Anchor is { } anchor && _owner._find(anchor) is { } from && from != caret)
            {
                var tint = new SolidColorBrush(mark.Brush.Color, 0.22);
                foreach (var box in code.RectanglesOf(Math.Min(from, caret), Math.Max(from, caret)))
                {
                    context.FillRectangle(tint, box.Translate(origin));
                }
            }

            var at = top + origin;
            var line = code.TextPlace.Line;
            context.FillRectangle(mark.Brush, new Rect(at.X - 0.5, at.Y, 2, line));

            // El nombre solo si no hay flechita que lo diga: taparía la línea de arriba sin necesidad.
            if (mark.Glance.Side == Side.None || !_owner.ShowsArrows)
            {
                var text = mark.Tag;
                var tag = new Rect(at.X - 0.5, at.Y - text.Height - 1, text.Width + 8, text.Height + 1);
                if (tag.Top < 0)
                {
                    tag = tag.WithY(at.Y + line);
                }

                context.DrawRectangle(mark.Brush, null, new RoundedRect(tag, 3));
                context.DrawText(text, tag.TopLeft + new Point(4, 0.5));
            }
        }

        private static void DrawArrow(DrawingContext context, Rect area, Point place, Mark mark)
        {
            using var clip = context.PushClip(area);
            var text = mark.Tag;
            var tag = new Rect(place.X + 13, place.Y + 16, text.Width + 16, text.Height + 6);
            tag = tag.WithX(Math.Min(tag.X, area.Right - tag.Width - 4)).WithY(Math.Min(tag.Y, area.Bottom - tag.Height - 4));
            context.DrawRectangle(mark.Brush, null, new RoundedRect(tag, 10));
            context.DrawText(text, tag.TopLeft + new Point(8, 3));
            using var moved = context.PushTransform(Matrix.CreateTranslation(place.X, place.Y));
            context.DrawGeometry(mark.Brush, new Pen(Brushes.White, 1.6, lineJoin: PenLineJoin.Round), Arrow);
        }
    }
}
