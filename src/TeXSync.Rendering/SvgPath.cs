using Avalonia;
using Avalonia.Media;

namespace TeXSync.Rendering;

/// <summary>El contorno de un elemento de SVG y sus vértices, donde van las marcas (puntas de flecha).</summary>
internal sealed class SvgPath
{
    /// <param name="In">Dirección con que se llega; cero si nada llega.</param>
    /// <param name="Out">Dirección con que se sale.</param>
    public readonly record struct Vertex(Point Point, Vector In, Vector Out);

    private readonly StreamGeometry _geometry = new();
    private readonly StreamGeometryContext _out;
    private readonly List<Vertex> _vertices = [];
    private Point _start;
    private Point _at;
    private bool _open;

    private SvgPath(bool evenOdd)
    {
        _out = _geometry.Open();
        _out.SetFillRule(evenOdd ? FillRule.EvenOdd : FillRule.NonZero);
    }

    /// <summary>Los datos de un <c>&lt;path&gt;</c>. Como en los navegadores, un error corta ahí el dibujo.</summary>
    public static (Geometry Geometry, List<Vertex> Vertices) Parse(string data, bool evenOdd)
    {
        var path = new SvgPath(evenOdd);
        path.Read(data);
        return path.Close();
    }

    public static (Geometry Geometry, List<Vertex> Vertices) Polygon(List<double> points, bool closed, bool evenOdd)
    {
        var path = new SvgPath(evenOdd);
        for (var i = 0; i + 1 < points.Count; i += 2)
        {
            var point = new Point(points[i], points[i + 1]);
            if (i == 0)
            {
                path.Move(point);
            }
            else
            {
                path.Line(point);
            }
        }

        if (closed)
        {
            path.Finish();
        }

        return path.Close();
    }

    private (Geometry Geometry, List<Vertex> Vertices) Close()
    {
        if (_open)
        {
            _out.EndFigure(false);
        }

        _out.Dispose();
        return (_geometry, _vertices);
    }

    private void Read(string data)
    {
        var reader = new SvgText(data);
        var command = '\0';
        var last = '\0';
        var control = default(Point);
        Span<Point> points = stackalloc Point[3];
        while (reader.Skip())
        {
            if (char.IsAsciiLetter(reader.Current))
            {
                command = reader.Take();
            }
            else if (command is '\0' or 'z' or 'Z')
            {
                return;
            }

            if (_vertices.Count == 0 && command is not ('m' or 'M'))
            {
                return;
            }

            var origin = char.IsAsciiLetterLower(command) ? _at : default;
            var kind = char.ToUpperInvariant(command);
            if (kind == 'Z')
            {
                Finish();
                last = kind;
                continue;
            }

            if (kind == 'H' || kind == 'V')
            {
                if (reader.Next() is not { } value)
                {
                    return;
                }

                Line(kind == 'H' ? new Point(origin.X + value, _at.Y) : new Point(_at.X, origin.Y + value));
                last = kind;
                continue;
            }

            if (kind == 'A')
            {
                if (reader.Next() is not { } rx || reader.Next() is not { } ry || reader.Next() is not { } angle || reader.Flag() is not { } large
                    || reader.Flag() is not { } sweep || reader.Next() is not { } x || reader.Next() is not { } y)
                {
                    return;
                }

                Arc(Math.Abs(rx), Math.Abs(ry), angle * Math.PI / 180, large, sweep, origin + new Point(x, y));
                last = kind;
                continue;
            }

            var count = kind switch { 'M' or 'L' or 'T' => 1, 'S' or 'Q' => 2, 'C' => 3, _ => 0 };
            for (var i = 0; i < count; i++)
            {
                if (reader.Next() is not { } x || reader.Next() is not { } y)
                {
                    return;
                }

                points[i] = origin + new Point(x, y);
            }

            var mirrored = _at + (_at - control);
            switch (kind)
            {
                case 'M':
                    Move(points[0]);
                    command = command == 'm' ? 'l' : 'L'; // Los pares siguientes son líneas.
                    break;
                case 'L':
                    Line(points[0]);
                    break;
                case 'C':
                    control = points[1];
                    Curve(points[0], points[1], points[2]);
                    break;
                case 'S':
                    control = points[0];
                    Curve(last is 'C' or 'S' ? mirrored : _at, points[0], points[1]);
                    break;
                case 'Q':
                    control = points[0];
                    Quadratic(points[0], points[1]);
                    break;
                case 'T':
                    control = last is 'Q' or 'T' ? mirrored : _at;
                    Quadratic(control, points[0]);
                    break;
                default:
                    return;
            }

            last = kind;
        }
    }

    private void Move(Point point)
    {
        if (_open)
        {
            _out.EndFigure(false);
            _open = false;
        }

        (_start, _at) = (point, point);
        _vertices.Add(new Vertex(point, default, default));
    }

    /// <summary>Empieza el trazo, también al seguir dibujando después de cerrar una figura.</summary>
    private void Begin()
    {
        if (!_open)
        {
            _out.BeginFigure(_at, true);
            _open = true;
        }
    }

    private void Line(Point to)
    {
        Begin();
        _out.LineTo(to);
        Reach(to, to - _at, to - _at);
    }

    private void Quadratic(Point control, Point to) =>
        Curve(_at + ((control - _at) * (2 / 3.0)), to + ((control - to) * (2 / 3.0)), to);

    private void Curve(Point a, Point b, Point to)
    {
        Begin();
        _out.CubicBezierTo(a, b, to);
        var leave = a != _at ? a - _at : b != _at ? b - _at : to - _at;
        var arrive = b != to ? to - b : a != to ? to - a : to - _at;
        Reach(to, leave, arrive);
    }

    private void Reach(Point to, Vector leave, Vector arrive)
    {
        _vertices[^1] = _vertices[^1] with { Out = leave };
        _vertices.Add(new Vertex(to, arrive, default));
        _at = to;
    }

    private void Finish()
    {
        Begin();
        _out.EndFigure(true);
        _open = false;
        if (_at != _start)
        {
            Reach(_start, _start - _at, _start - _at);
        }
    }

    /// <summary>Un arco de elipse entre dos puntos, como curvas de un cuarto de vuelta como mucho (SVG, apéndice B.2.4).</summary>
    private void Arc(double rx, double ry, double angle, bool large, bool sweep, Point to)
    {
        if (rx == 0 || ry == 0 || to == _at)
        {
            Line(to);
            return;
        }

        var turn = Matrix.CreateRotation(angle);
        var half = (Vector)((_at - to) * 0.5).Transform(Matrix.CreateRotation(-angle));
        var excess = (half.X * half.X / (rx * rx)) + (half.Y * half.Y / (ry * ry));
        if (excess > 1)
        {
            (rx, ry) = (rx * Math.Sqrt(excess), ry * Math.Sqrt(excess));
        }

        var below = (rx * rx * half.Y * half.Y) + (ry * ry * half.X * half.X);
        var factor = (large == sweep ? -1 : 1) * Math.Sqrt(Math.Max(((rx * rx * ry * ry) - below) / below, 0));
        var center = new Point(factor * rx * half.Y / ry, -factor * ry * half.X / rx);
        var first = Math.Atan2((half.Y - center.Y) / ry, (half.X - center.X) / rx);
        var sweepAngle = Math.Atan2((-half.Y - center.Y) / ry, (-half.X - center.X) / rx) - first;
        sweepAngle += sweep && sweepAngle < 0 ? 2 * Math.PI : !sweep && sweepAngle > 0 ? -2 * Math.PI : 0;

        // De la circunferencia de radio 1 a la elipse girada en su sitio.
        var place = Matrix.CreateScale(rx, ry) * Matrix.CreateTranslation(center.X, center.Y) * turn * Matrix.CreateTranslation((_at.X + to.X) / 2, (_at.Y + to.Y) / 2);
        var count = Math.Max((int)Math.Ceiling((Math.Abs(sweepAngle) / (Math.PI / 2)) - 1e-9), 1);
        var step = sweepAngle / count;
        var reach = 4 / 3.0 * Math.Tan(step / 4);
        var vertices = _vertices.Count;
        for (var i = 0; i < count; i++)
        {
            var (a, b) = (first + (i * step), first + ((i + 1) * step));
            var (p, q) = (new Point(Math.Cos(a), Math.Sin(a)), new Point(Math.Cos(b), Math.Sin(b)));
            var end = i == count - 1 ? to : q.Transform(place);
            Curve(new Point(p.X - (reach * p.Y), p.Y + (reach * p.X)).Transform(place), new Point(q.X + (reach * q.Y), q.Y - (reach * q.X)).Transform(place), end);
        }

        // Los puntos intermedios no son vértices del dibujo.
        _vertices.RemoveRange(vertices, _vertices.Count - 1 - vertices);
    }
}
