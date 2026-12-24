using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Texto curvado, como el «Transformar» de los WordArt: las letras siguen una curva con su tamaño, o se estiran entre la
/// curva de arriba y la de abajo de cada franja del efecto.
/// </summary>
internal static class WarpedText
{
    /// <summary>Tiras en que se parte el ancho del texto: en cada una la deformación es afín.</summary>
    private const int Strips = 240;

    /// <summary>Unas letras, dónde están sin curvar y cómo se pintan.</summary>
    public readonly record struct Letters(Geometry Outline, Matrix At, IBrush? Fill, IPen? Line)
    {
        public Rect Ink => Outline.Bounds.TransformToAABB(At);

        /// <summary>El relleno, referido a todo el texto.</summary>
        public IBrush? Brush(Rect text) => Fill is null ? null : ShapeBrushes.OnBox(Fill, text.Translate(new Vector(-At.M31, -At.M32)), Outline.Bounds);
    }

    /// <param name="paths">Las curvas, en fracciones de la caja: una que se sigue, o parejas.</param>
    /// <param name="lines">Las letras de cada línea, con su línea base.</param>
    /// <param name="flow">Dónde empieza el texto en lo que le sobra a la curva: 0 al principio, 0,5 centrado, 1 al final.</param>
    public static void Draw(DrawingContext context, Rect box, ImmutableArray<ShapePath> paths, IReadOnlyList<(double Baseline, List<Letters> Letters)> lines, double flow)
    {
        var shown = lines.Where(l => l.Letters.Count > 0).ToList();
        if (shown.Count == 0)
        {
            return;
        }

        if (paths.Length is 1 or 3)
        {
            for (var i = 0; i < shown.Count; i++)
            {
                // Con una sola curva las líneas van una tras otra hacia dentro; con tres, cada una en la suya.
                var curve = new Curve(paths[paths.Length == 3 ? Math.Min(i, 2) : 0], box);
                Follow(context, curve, shown[i], paths.Length == 3 ? 0 : shown[i].Baseline - shown[0].Baseline, flow);
            }

            return;
        }

        var bands = paths.Length / 2;
        for (var band = 0; band < bands; band++)
        {
            // Las líneas se reparten entre las franjas; las que sobran van juntas en la última.
            var group = shown.Where((_, i) => Math.Min(i, bands - 1) == band).SelectMany(l => l.Letters).ToList();
            if (group.Count > 0)
            {
                Stretch(context, new Curve(paths[band * 2], box), new Curve(paths[(band * 2) + 1], box), group);
            }
        }
    }

    private static Rect InkOf(IEnumerable<Letters> letters) => letters.Select(l => l.Ink).Aggregate((a, b) => a.Union(b));

    private static void Follow(DrawingContext context, Curve curve, (double Baseline, List<Letters> Letters) line, double down, double flow)
    {
        var ink = InkOf(line.Letters);
        var scale = Math.Min(1, curve.Length / Math.Max(ink.Width, 1));
        var start = Math.Max(curve.Length - (ink.Width * scale), 0) * flow;

        // La línea base queda algo por debajo de la curva, lo mismo en los arcos hacia arriba que hacia abajo.
        var hang = line.Baseline - (0.22 * (line.Baseline - ink.Y));
        foreach (var letter in line.Letters)
        {
            // Cada letra va entera, girada como la curva en su mitad.
            var middle = letter.Ink.Center.X;
            var (point, angle) = curve.At((start + ((middle - ink.X) * scale)) / curve.Length);
            using (context.PushTransform(letter.At * Matrix.CreateTranslation(-middle, -hang + down) * Matrix.CreateScale(scale, scale) * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(point.X, point.Y)))
            {
                context.DrawGeometry(letter.Brush(ink), letter.Line, letter.Outline);
            }
        }
    }

    private static void Stretch(DrawingContext context, Curve upper, Curve lower, List<Letters> letters)
    {
        var ink = InkOf(letters);
        var (width, height) = (Math.Max(ink.Width, 0.1), Math.Max(ink.Height, 0.1));
        Strip(context, letters, ink, (from, to) =>
        {
            var (a, b) = ((from - ink.X) / width, (to - ink.X) / width);
            var (topA, topB, lowA, lowB) = (upper.At(a).Point, upper.At(b).Point, lower.At(a).Point, lower.At(b).Point);
            var across = ((topB - topA) + (lowB - lowA)) / 2 / (to - from);
            var (top, low) = (topA + ((topB - topA) / 2), lowA + ((lowB - lowA) / 2));
            var downward = (low - top) / height;
            var middle = top + ((low - top) / 2);
            var (cx, cy) = ((from + to) / 2, ink.Y + (height / 2));
            return new Matrix(across.X, across.Y, downward.X, downward.Y, middle.X - (across.X * cx) - (downward.X * cy), middle.Y - (across.Y * cx) - (downward.Y * cy));
        });
    }

    /// <summary>Dibuja las letras por tiras verticales, cada una con su transformación; se montan un poco para que no se vea la junta.</summary>
    private static void Strip(DrawingContext context, List<Letters> letters, Rect ink, Func<double, double, Matrix> place)
    {
        var step = Math.Max(ink.Width / Strips, 0.05);
        foreach (var letter in letters)
        {
            var (outline, at, _, line) = letter;
            var brush = letter.Brush(ink);
            var box = outline.Bounds.TransformToAABB(at);
            var reach = (line?.Thickness ?? 0) / 2;
            for (var i = (int)Math.Floor((box.X - ink.X) / step); i <= (int)Math.Floor((box.Right - ink.X) / step); i++)
            {
                var (from, to) = (ink.X + (i * step), ink.X + ((i + 1) * step));
                var matrix = place(from, to);
                var clip = new Rect(from, ink.Y, to - from, ink.Height).Inflate(new Thickness(Math.Min(step, 0.3), reach + 1));
                using (context.PushTransform(matrix))
                using (context.PushClip(clip))
                using (context.PushTransform(at))
                {
                    // El contorno no se deforma con las letras: conserva su grosor.
                    var size = Math.Sqrt(Math.Max(Math.Abs(matrix.GetDeterminant()), 1e-6));
                    context.DrawGeometry(brush, line is null ? null : new Pen(line.Brush, line.Thickness / size, line.DashStyle, line.LineCap, line.LineJoin), outline);
                }
            }
        }
    }

    /// <summary>Una curva muestreada, con la distancia recorrida hasta cada punto.</summary>
    private sealed class Curve
    {
        private const int Steps = 48;
        private readonly List<(Point Point, double Length)> _points = [];

        public Curve(ShapePath path, Rect box)
        {
            Point At(double x, double y) => new(box.X + (x * box.Width), box.Y + (y * box.Height));
            var last = default(Point);
            foreach (var step in path.Steps)
            {
                var end = At(step.X, step.Y);
                if (step.Command == PathCommand.Move)
                {
                    _points.Add((end, 0));
                }
                else if (step.Command == PathCommand.Curve)
                {
                    var (a, b, from) = (At(step.X1, step.Y1), At(step.X2, step.Y2), last);
                    for (var i = 1; i <= Steps; i++)
                    {
                        var t = i / (double)Steps;
                        var s = 1 - t;
                        Add(new Point((s * s * s * from.X) + (3 * s * s * t * a.X) + (3 * s * t * t * b.X) + (t * t * t * end.X), (s * s * s * from.Y) + (3 * s * s * t * a.Y) + (3 * s * t * t * b.Y) + (t * t * t * end.Y)));
                    }
                }
                else if (step.Command == PathCommand.Line)
                {
                    Add(end);
                }

                last = end;
            }

            Length = Math.Max(_points[^1].Length, 1e-6);
        }

        public double Length { get; }

        private void Add(Point point)
        {
            var (before, length) = _points[^1];
            _points.Add((point, length + Point.Distance(before, point)));
        }

        /// <summary>El punto a esa fracción de su largo, y hacia dónde va la curva en él; fuera de ella, se prolonga.</summary>
        public (Point Point, double Angle) At(double fraction)
        {
            var distance = fraction * Length;
            var (low, high) = (1, _points.Count - 1);
            while (low < high)
            {
                var middle = (low + high) / 2;
                (low, high) = _points[middle].Length < distance ? (middle + 1, high) : (low, middle);
            }

            var (from, to) = (_points[low - 1], _points[low]);
            var direction = (to.Point - from.Point) / Math.Max(to.Length - from.Length, 1e-9);
            return (from.Point + (direction * (distance - from.Length)), Math.Atan2(direction.Y, direction.X));
        }
    }
}
