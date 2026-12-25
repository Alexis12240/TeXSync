using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Cómo se pinta una forma: su relleno por caras, su imagen, su línea con rayas y puntas, y sus efectos.</summary>
internal sealed partial record ShapePrimitive
{
    /// <summary>Radio de las esquinas de un rectángulo redondeado, en fracciones de su lado corto.</summary>
    public double Corner { get; init; } = Shape.DefaultCorner;

    /// <summary>Tiras de una línea compuesta: llena, hueco, llena... en fracciones del grosor; vacío si es de una pieza.</summary>
    public ImmutableArray<double> Bands { get; init; } = [];

    public LineEnd? HeadEnd { get; init; }

    public LineEnd? TailEnd { get; init; }

    public EffectLayers? Effects { get; init; }

    private readonly record struct Contoured(Geometry Outline, bool Filled, bool Stroked, double Tone);

    private void DrawUpright(DrawingContext context)
    {
        var contours = Contours();
        if (Effects is null)
        {
            // La línea va sobre el texto, como en Office.
            DrawFill(context, contours);
            DrawItems(context);
            DrawOutline(context, contours);
            return;
        }

        var hollow = Fill is null && Outline is null && !Items.OfType<ImagePrimitive>().Any();
        Effects.Draw(context, Box, Angle, Outline?.Thickness ?? 0, into =>
        {
            DrawFill(into, contours);
            DrawOutline(into, contours);
        }, hollow ? null : DrawItems, DrawItems);
    }

    private Contoured[] Contours()
    {
        if (Geometry == ShapeGeometry.Line && Paths.IsEmpty)
        {
            var line = new PathStep(PathCommand.Line, 1, 1);
            return [new(Trace(new ShapePath([new PathStep(PathCommand.Move), line], Filled: false)), false, true, 0)];
        }

        // Los trazados de un contorno libre se rellenan y se trazan por separado.
        return Paths.IsEmpty ? [new(Contour(), true, true, 0)] : [.. Paths.Select(p => new Contoured(Trace(p), p.Filled, p.Stroked, p.Tone))];
    }

    private void DrawFill(DrawingContext context, Contoured[] contours)
    {
        foreach (var contour in contours.Where(c => c.Filled))
        {
            if (Fill is { } fill)
            {
                context.DrawGeometry(ShapeBrushes.OnBox(fill, Box, contour.Outline.Bounds), null, contour.Outline);
                if (contour.Tone != 0)
                {
                    context.DrawGeometry(new SolidColorBrush(contour.Tone > 0 ? Colors.White : Colors.Black, Math.Abs(contour.Tone) * fill.Opacity), null, contour.Outline);
                }
            }

            foreach (var picture in Items.OfType<ImagePrimitive>())
            {
                // Una imagen se recorta con el contorno de su forma y se voltea con ella.
                var center = Box.Center;
                var flip = Matrix.CreateTranslation(-center.X, -center.Y) * Matrix.CreateScale(FlipHorizontal ? -1 : 1, FlipVertical ? -1 : 1) * Matrix.CreateTranslation(center.X, center.Y);
                using (Geometry == ShapeGeometry.Rectangle && Paths.IsEmpty ? default : context.PushGeometryClip(contour.Outline))
                using (context.PushTransform(FlipHorizontal || FlipVertical ? flip : Matrix.Identity))
                {
                    picture.Draw(context);
                }
            }
        }
    }

    private void DrawOutline(DrawingContext context, Contoured[] contours)
    {
        if (Outline is not { } pen)
        {
            return;
        }

        for (var i = 0; i < contours.Length; i++)
        {
            if (!contours[i].Stroked)
            {
                continue;
            }

            var outline = contours[i].Outline;
            if (HeadEnd is not null || TailEnd is not null)
            {
                outline = DrawEnds(context, pen, Paths.IsEmpty ? null : Paths[i]) ?? outline;
            }

            var brush = ShapeBrushes.OnBox(pen.Brush!, Box, outline.Bounds.Inflate(pen.Thickness / 2));
            if (Bands.IsEmpty)
            {
                context.DrawGeometry(null, ReferenceEquals(brush, pen.Brush) ? pen : new Pen(brush, pen.Thickness, pen.DashStyle, pen.LineCap, pen.LineJoin), outline);
            }
            else
            {
                DrawBands(context, brush, pen, outline);
            }
        }
    }

    /// <summary>
    /// Una línea compuesta: de fuera adentro, cada tira es lo que hay entre dos distancias al borde exterior. En una línea
    /// abierta, que no tiene dentro, las tiras van simétricas.
    /// </summary>
    private void DrawBands(DrawingContext context, IBrush brush, IPen pen, Geometry outline)
    {
        Geometry Wide(double part) => outline.GetWidenedGeometry(new Pen(Brushes.Black, Math.Max(pen.Thickness * part, 0.01), pen.DashStyle, pen.LineCap, pen.LineJoin));
        var full = Wide(1);
        var outer = new CombinedGeometry(GeometryCombineMode.Exclude, full, outline);
        Geometry Until(double part) => part >= 1 ? full
            : part >= 0.5 ? new CombinedGeometry(GeometryCombineMode.Union, outer, Wide((2 * part) - 1))
            : new CombinedGeometry(GeometryCombineMode.Exclude, outer, Wide(1 - (2 * part)));
        var start = 0d;
        for (var i = 0; i < Bands.Length; i++)
        {
            var end = start + Bands[i];
            if (i % 2 == 0)
            {
                context.DrawGeometry(brush, null, start <= 0 ? Until(end) : new CombinedGeometry(GeometryCombineMode.Exclude, Until(end), Until(start)));
            }

            start = end;
        }
    }

    /// <summary>
    /// Dibuja las puntas de un trazado abierto y devuelve el trazado acortado, para que la línea no asome por la punta;
    /// <c>null</c> si está cerrado y no lleva.
    /// </summary>
    private StreamGeometry? DrawEnds(DrawingContext context, IPen pen, ShapePath? path)
    {
        var steps = path?.Steps ?? [new PathStep(PathCommand.Move), new PathStep(PathCommand.Line, 1, 1)];
        if (steps.Length < 2 || steps.Any(s => s.Command == PathCommand.Close))
        {
            return null;
        }

        var (first, last) = (steps[1], steps[^1]);
        var before = steps[^2];
        var (start, end) = (At(steps[0].X, steps[0].Y), At(last.X, last.Y));
        var after = first.Command == PathCommand.Curve ? At(first.X1, first.Y1) : At(first.X, first.Y);
        var previous = last.Command == PathCommand.Curve ? At(last.X2, last.Y2) : At(before.X, before.Y);
        var cut = steps.ToBuilder();
        if (HeadEnd is { } head)
        {
            var by = DrawEnd(context, pen, head, after, start);
            cut[0] = Shift(cut[0], by);
        }

        if (TailEnd is { } tail)
        {
            var by = DrawEnd(context, pen, tail, previous, end);
            cut[^1] = Shift(cut[^1], by);
        }

        return Trace(new ShapePath(cut.ToImmutable(), Filled: false));

        PathStep Shift(PathStep step, Vector by) => step with
        {
            X = step.X + ((FlipHorizontal ? -by.X : by.X) / Math.Max(Box.Width, 1e-6)),
            Y = step.Y + ((FlipVertical ? -by.Y : by.Y) / Math.Max(Box.Height, 1e-6)),
        };
    }

    /// <summary>Dibuja una punta y devuelve cuánto se acorta la línea en ese extremo.</summary>
    private static Vector DrawEnd(DrawingContext context, IPen pen, LineEnd end, Point from, Point tip)
    {
        var direction = tip - from;
        var distance = Math.Sqrt((direction.X * direction.X) + (direction.Y * direction.Y));
        if (distance < 1e-6)
        {
            return default;
        }

        // Dos, tres o cinco veces el grosor de la línea, que cuenta al menos 2 pt.
        static double Times(int size) => size switch { 1 => 2, 3 => 5, _ => 3 };
        var unit = Math.Max(pen.Thickness, Units.FromPoints(2));
        var (length, side) = (unit * Times(end.Length), unit * Times(end.Width) / 2);
        var along = direction / distance;
        var across = new Vector(-along.Y, along.X);
        Point Place(double back, double sideways) => tip - (along * back) + (across * sideways);
        void Fill(params (double Back, double Side)[] points)
        {
            var geometry = new StreamGeometry();
            using (var figure = geometry.Open())
            {
                figure.BeginFigure(Place(points[0].Back, points[0].Side), isFilled: true);
                foreach (var (back, sideways) in points.Skip(1))
                {
                    figure.LineTo(Place(back, sideways));
                }

                figure.EndFigure(isClosed: true);
            }

            context.DrawGeometry(pen.Brush, null, geometry);
        }

        switch (end.Kind)
        {
            case LineEndKind.Stealth:
                Fill((0, 0), (length, side), (length * 0.6, 0), (length, -side));
                return along * (-length * 0.6);
            case LineEndKind.Diamond:
                Fill((-length / 2, 0), (0, side), (length / 2, 0), (0, -side));
                return default;
            case LineEndKind.Oval:
                using (context.PushTransform(new Matrix(along.X, along.Y, across.X, across.Y, tip.X, tip.Y)))
                {
                    context.DrawEllipse(pen.Brush, null, default, length / 2, side);
                }

                return default;
            case LineEndKind.Arrow:
                var open = new Pen(pen.Brush, pen.Thickness, null, PenLineCap.Round, PenLineJoin.Round);
                context.DrawLine(open, Place(length, side), tip);
                context.DrawLine(open, Place(length, -side), tip);
                return along * (-pen.Thickness / 2);
            default:
                Fill((0, 0), (length, side), (length, -side));
                return along * -Math.Min(length, distance);
        }
    }
}
