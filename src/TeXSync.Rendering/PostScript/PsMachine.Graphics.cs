using Avalonia;
using Avalonia.Media;

namespace TeXSync.Rendering.PostScript;

/// <summary>El estado gráfico y los operadores que trazan, rellenan y recortan.</summary>
internal sealed partial class PsMachine
{
    private readonly List<State> _states = [];
    private State _g = new();
    private DrawingContext? _context;
    private Matrix _device = Matrix.Identity;
    private Rect _page;
    private bool _painted;

    private enum Segment
    {
        Move,
        Line,
        Curve,
        Close,
    }

    /// <summary>Un tramo del trayecto, en coordenadas del dispositivo, como lo guarda PostScript.</summary>
    private readonly record struct PathOp(Segment Kind, Point A, Point B = default, Point C = default);

    private sealed class State
    {
        public Matrix Ctm { get; set; } = Matrix.Identity;

        public List<PathOp> Path { get; set; } = [];

        public Point? Current { get; set; }

        public Point Start { get; set; }

        public Color Color { get; set; } = Colors.Black;

        public string Space { get; set; } = "DeviceGray";

        public int Components { get; set; } = 1;

        public PsArray? Indexed { get; set; }

        public double LineWidth { get; set; } = 1;

        public PenLineCap Cap { get; set; } = PenLineCap.Flat;

        public PenLineJoin Join { get; set; } = PenLineJoin.Miter;

        public double Miter { get; set; } = 10;

        public double[] Dash { get; set; } = [];

        public double DashOffset { get; set; }

        public PsDict? Font { get; set; }

        public Geometry? Clip { get; set; }

        public State Clone()
        {
            var copy = (State)MemberwiseClone();
            copy.Path = [.. Path];
            return copy;
        }
    }

    private void GSave()
    {
        if (_states.Count > 1000)
        {
            throw new PsError("limitcheck");
        }

        _states.Add(_g);
        _g = _g.Clone();
    }

    private void GRestore()
    {
        if (_states.Count > 0)
        {
            _g = _states[^1];
            _states.RemoveAt(_states.Count - 1);
        }
    }

    // ---- Matrices

    private static Matrix ToMatrix(PsArray array) => array.Length == 6
        ? new Matrix(ToReal(array[0]), ToReal(array[1]), ToReal(array[2]), ToReal(array[3]), ToReal(array[4]), ToReal(array[5]))
        : throw new PsError("rangecheck");

    private static PsArray Fill(PsArray array, Matrix m)
    {
        if (array.Length != 6)
        {
            throw new PsError("rangecheck");
        }

        (array[0], array[1], array[2], array[3], array[4], array[5]) = (m.M11, m.M12, m.M21, m.M22, m.M31, m.M32);
        return array;
    }

    private static PsArray NewMatrix(Matrix m) => Fill(new PsArray(new object[6]), m);

    private static Matrix Inverse(Matrix m) => m.TryInvert(out var inverse) ? inverse : throw new PsError("undefinedresult");

    private static Point Delta(Matrix m, double x, double y) => new(x * m.M11 + y * m.M21, x * m.M12 + y * m.M22);

    /// <summary>Un operador como <c>translate</c>: con una matriz arriba la rellena; si no, cambia la actual.</summary>
    private void Transforming(object? target, Func<Matrix> make)
    {
        if (target is PsArray array)
        {
            Push(Fill(array, make()));
        }
        else
        {
            _g.Ctm = make() * _g.Ctm;
        }
    }

    private void Point(Func<Point, Matrix, Point> map, bool inverse)
    {
        var matrix = Peek() is PsArray ? ToMatrix(Pop<PsArray>()) : _g.Ctm;
        var y = Real();
        var x = Real();
        var result = map(new Point(x, y), inverse ? Inverse(matrix) : matrix);
        Push(result.X);
        Push(result.Y);
    }

    // ---- Trayectos

    private Point CurrentPoint => _g.Current ?? throw new PsError("nocurrentpoint");

    private void MoveTo(Point device)
    {
        if (_g.Path.Count > 0 && _g.Path[^1].Kind == Segment.Move)
        {
            _g.Path.RemoveAt(_g.Path.Count - 1);
        }

        Add(new PathOp(Segment.Move, device));
        _g.Current = _g.Start = device;
    }

    private void LineTo(Point device)
    {
        _ = CurrentPoint;
        Add(new PathOp(Segment.Line, device));
        _g.Current = device;
    }

    private void CurveTo(Point a, Point b, Point c)
    {
        _ = CurrentPoint;
        Add(new PathOp(Segment.Curve, a, b, c));
        _g.Current = c;
    }

    private void Add(PathOp op)
    {
        if (_g.Path.Count > 2_000_000)
        {
            throw new PsError("limitcheck");
        }

        _g.Path.Add(op);
    }

    private Point User(double x, double y) => new Point(x, y).Transform(_g.Ctm);

    /// <summary>Un arco de circunferencia en curvas de Bézier de un cuarto como mucho, en coordenadas de usuario.</summary>
    private void Arc(double x, double y, double r, double from, double to, bool clockwise)
    {
        if (clockwise)
        {
            while (to > from)
            {
                to -= 360;
            }
        }
        else
        {
            while (to < from)
            {
                to += 360;
            }
        }

        Point At(double degrees) => User(x + r * Math.Cos(degrees * Math.PI / 180), y + r * Math.Sin(degrees * Math.PI / 180));

        var start = At(from);
        if (_g.Current is null)
        {
            MoveTo(start);
        }
        else
        {
            LineTo(start);
        }

        var pieces = Math.Max(1, (int)Math.Ceiling(Math.Abs(to - from) / 90 - 1e-9));
        var step = (to - from) / pieces;
        for (var i = 0; i < pieces; i++)
        {
            var (a, b) = ((from + step * i) * Math.PI / 180, (from + step * (i + 1)) * Math.PI / 180);
            var k = 4.0 / 3 * Math.Tan((b - a) / 4);
            var (ca, sa, cb, sb) = (Math.Cos(a), Math.Sin(a), Math.Cos(b), Math.Sin(b));
            CurveTo(
                User(x + r * (ca - k * sa), y + r * (sa + k * ca)),
                User(x + r * (cb + k * sb), y + r * (sb - k * cb)),
                User(x + r * cb, y + r * sb));
        }
    }

    /// <summary><c>arct</c> y <c>arcto</c>: el arco tangente a las rectas hacia (x1, y1) y de allí a (x2, y2).</summary>
    private (Point, Point) TangentArc(double x1, double y1, double x2, double y2, double r)
    {
        var p0 = CurrentPoint.Transform(Inverse(_g.Ctm));
        var (ux, uy, vx, vy) = (p0.X - x1, p0.Y - y1, x2 - x1, y2 - y1);
        var (lu, lv) = (Math.Sqrt(ux * ux + uy * uy), Math.Sqrt(vx * vx + vy * vy));
        if (lu == 0 || lv == 0)
        {
            LineTo(User(x1, y1));
            return (new Point(x1, y1), new Point(x1, y1));
        }

        (ux, uy, vx, vy) = (ux / lu, uy / lu, vx / lv, vy / lv);
        var cross = ux * vy - uy * vx;
        var angle = Math.Acos(Math.Clamp(ux * vx + uy * vy, -1, 1));
        if (Math.Abs(cross) < 1e-9 || angle == 0)
        {
            LineTo(User(x1, y1));
            return (new Point(x1, y1), new Point(x1, y1));
        }

        var distance = r / Math.Tan(angle / 2);
        var t1 = new Point(x1 + ux * distance, y1 + uy * distance);
        var t2 = new Point(x1 + vx * distance, y1 + vy * distance);
        var (bx, by) = (ux + vx, uy + vy);
        var lb = Math.Sqrt(bx * bx + by * by);
        var centre = new Point(x1 + bx / lb * r / Math.Sin(angle / 2), y1 + by / lb * r / Math.Sin(angle / 2));
        var from = Math.Atan2(t1.Y - centre.Y, t1.X - centre.X) * 180 / Math.PI;
        var to = Math.Atan2(t2.Y - centre.Y, t2.X - centre.X) * 180 / Math.PI;
        Arc(centre.X, centre.Y, r, from, to, clockwise: cross > 0);
        return (t1, t2);
    }

    private static StreamGeometry Geometry(List<PathOp> path, Matrix map, FillRule rule, bool filled)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.SetFillRule(rule);
        var open = false;
        var start = default(Point);
        foreach (var op in path)
        {
            switch (op.Kind)
            {
                case Segment.Move:
                    if (open)
                    {
                        context.EndFigure(false);
                    }

                    start = op.A.Transform(map);
                    context.BeginFigure(start, filled);
                    open = true;
                    break;
                case Segment.Line:
                case Segment.Curve:
                    if (!open)
                    {
                        context.BeginFigure(start, filled);
                        open = true;
                    }

                    if (op.Kind == Segment.Line)
                    {
                        context.LineTo(op.A.Transform(map));
                    }
                    else
                    {
                        context.CubicBezierTo(op.A.Transform(map), op.B.Transform(map), op.C.Transform(map));
                    }

                    break;
                case Segment.Close:
                    if (open)
                    {
                        context.EndFigure(true);
                        open = false;
                    }

                    break;
            }
        }

        if (open)
        {
            context.EndFigure(false);
        }

        return geometry;
    }

    private void NewPath()
    {
        _g.Path = [];
        _g.Current = null;
    }

    // ---- Pintar

    private IBrush Brush => new SolidColorBrush(_g.Color);

    private void Paint(Action<DrawingContext> draw)
    {
        if (_context is not { } context)
        {
            return;
        }

        _painted = true;
        if (_g.Clip is { } clip)
        {
            using (context.PushGeometryClip(clip))
            {
                draw(context);
            }
        }
        else
        {
            draw(context);
        }
    }

    private void FillPath(FillRule rule)
    {
        if (_g.Path.Count > 0)
        {
            var geometry = Geometry(_g.Path, Matrix.Identity, rule, filled: true);
            var brush = Brush;
            Paint(c => c.DrawGeometry(brush, null, geometry));
        }

        NewPath();
    }

    private void StrokePath()
    {
        if (_g.Path.Count > 0 && _g.Ctm.TryInvert(out var inverse))
        {
            // El trayecto vuelve a coordenadas de usuario para que el grosor y los guiones se deformen como la matriz actual.
            var geometry = Geometry(_g.Path, inverse, FillRule.NonZero, filled: false);
            var scale = Math.Sqrt(Math.Abs(_g.Ctm.M11 * _g.Ctm.M22 - _g.Ctm.M12 * _g.Ctm.M21));
            var width = Math.Max(_g.LineWidth, scale > 0 ? 1 / scale : 0);
            var dash = _g.Dash.Length > 0 && _g.Dash.Any(d => d > 0)
                ? new DashStyle(_g.Dash.Select(d => d / width), _g.DashOffset / width)
                : null;
            var pen = new Pen(Brush, width, dash, _g.Cap, _g.Join, _g.Miter);
            var ctm = _g.Ctm;
            Paint(c =>
            {
                using (c.PushTransform(ctm))
                {
                    c.DrawGeometry(null, pen, geometry);
                }
            });
        }

        NewPath();
    }

    private void ClipPath(FillRule rule)
    {
        var geometry = Geometry(_g.Path, Matrix.Identity, rule, filled: true);
        _g.Clip = _g.Clip is { } before ? new CombinedGeometry(GeometryCombineMode.Intersect, before, geometry) : geometry;
    }

    private IEnumerable<Rect> Rectangles()
    {
        var top = Pop();
        if (top is PsArray array)
        {
            var numbers = array.All().Select(ToReal).ToArray();
            for (var i = 0; i + 3 < numbers.Length; i += 4)
            {
                yield return new Rect(numbers[i], numbers[i + 1], numbers[i + 2], numbers[i + 3]);
            }

            yield break;
        }

        var h = ToReal(top);
        var w = Real();
        var y = Real();
        var x = Real();
        yield return new Rect(x, y, w, h);
    }

    private void Rectangle(Rect r)
    {
        MoveTo(User(r.X, r.Y));
        LineTo(User(r.X + r.Width, r.Y));
        LineTo(User(r.X + r.Width, r.Y + r.Height));
        LineTo(User(r.X, r.Y + r.Height));
        Add(new PathOp(Segment.Close, default));
        _g.Current = _g.Start;
    }

    // ---- Color

    private void SetColor(double[] values)
    {
        if (_g.Indexed is { } lookup && values.Length > 0)
        {
            var table = lookup.Length > 3 ? lookup[3] : null;
            var baseComponents = Components(lookup.Length > 1 ? lookup[1] : new PsName("DeviceRGB", false));
            var index = (int)values[0];
            if (table is PsString bytes)
            {
                var start = index * baseComponents;
                values = start + baseComponents <= bytes.Length
                    ? [.. bytes.Span.Slice(start, baseComponents).ToArray().Select(b => b / 255.0)]
                    : new double[baseComponents];
            }

            SetDeviceColor(values, baseComponents);
            return;
        }

        if (_g.Space == "Separation")
        {
            var tint = values.Length > 0 ? values[0] : 1;
            SetDeviceColor([1 - tint], 1);
            return;
        }

        SetDeviceColor(values, values.Length);
    }

    private void SetDeviceColor(double[] v, int components)
    {
        static byte B(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
        _g.Color = components switch
        {
            1 => Color.FromRgb(B(v[0]), B(v[0]), B(v[0])),
            3 => Color.FromRgb(B(v[0]), B(v[1]), B(v[2])),
            4 => Color.FromRgb(B(1 - Math.Min(1, v[0] + v[3])), B(1 - Math.Min(1, v[1] + v[3])), B(1 - Math.Min(1, v[2] + v[3]))),
            _ => Colors.Black,
        };
    }

    private static int Components(object space) => space switch
    {
        PsName { Text: "DeviceGray" or "CalGray" or "Indexed" or "Separation" or "Pattern" or "G" } => 1,
        PsName { Text: "DeviceRGB" or "CalRGB" or "Lab" or "RGB" } => 3,
        PsName { Text: "DeviceCMYK" or "CMYK" } => 4,
        PsArray { Length: > 0 } a when a[0] is PsName { Text: "ICCBased" } && a.Length > 1 && a[1] is PsDict d && d.Find("N") is int n => n,
        PsArray { Length: > 1 } a when a[0] is PsName { Text: "DeviceN" } && a[1] is PsArray names => names.Length,
        PsArray { Length: > 0 } a when a[0] is PsName { Text: "Indexed" or "Separation" or "Pattern" } => 1,
        PsArray { Length: > 0 } a => Components(a[0]),
        _ => 1,
    };

    private void SetColorSpace(object space)
    {
        _g.Indexed = space is PsArray { Length: > 0 } indexed && indexed[0] is PsName { Text: "Indexed" } ? indexed : null;
        _g.Space = space switch
        {
            PsName n => n.Text,
            PsArray { Length: > 0 } a when a[0] is PsName n => n.Text,
            _ => "DeviceGray",
        };
        _g.Components = Components(space);
        SetColor(_g.Space switch
        {
            "DeviceCMYK" => [0, 0, 0, 1],
            "Separation" => [1],
            _ => new double[_g.Components],
        });
    }

    private double[] Numbers(int count)
    {
        var values = new double[count];
        for (var i = count - 1; i >= 0; i--)
        {
            values[i] = Real();
        }

        return values;
    }

    private void GraphicsOperators()
    {
        Define("gsave", m => m.GSave());
        Define("grestore", m => m.GRestore());
        Define("grestoreall", m =>
        {
            while (m._states.Count > 0)
            {
                m.GRestore();
            }
        });
        Define("initgraphics", m =>
        {
            m._g = new State { Ctm = m._device };
        });
        Define("currentgstate", m => m.Push(new PsDict()));
        Define("gstate", m => m.Push(new PsDict()));
        Define("setgstate", m => m.Pop());

        // Matrices.
        Define("matrix", m => m.Push(NewMatrix(Matrix.Identity)));
        Define("identmatrix", m => m.Push(Fill(m.Pop<PsArray>(), Matrix.Identity)));
        Define("currentmatrix", m => m.Push(Fill(m.Pop<PsArray>(), m._g.Ctm)));
        Define("defaultmatrix", m => m.Push(Fill(m.Pop<PsArray>(), m._device)));
        Define("setmatrix", m => m._g.Ctm = ToMatrix(m.Pop<PsArray>()));
        Define("initmatrix", m => m._g.Ctm = m._device);
        Define("concat", m => m._g.Ctm = ToMatrix(m.Pop<PsArray>()) * m._g.Ctm);
        Define("concatmatrix", m =>
        {
            var into = m.Pop<PsArray>();
            var b = ToMatrix(m.Pop<PsArray>());
            var a = ToMatrix(m.Pop<PsArray>());
            m.Push(Fill(into, a * b));
        });
        Define("invertmatrix", m =>
        {
            var into = m.Pop<PsArray>();
            m.Push(Fill(into, Inverse(ToMatrix(m.Pop<PsArray>()))));
        });
        Define("translate", m =>
        {
            var target = m.Peek() is PsArray ? m.Pop() : null;
            var y = m.Real();
            var x = m.Real();
            m.Transforming(target, () => Matrix.CreateTranslation(x, y));
        });
        Define("scale", m =>
        {
            var target = m.Peek() is PsArray ? m.Pop() : null;
            var y = m.Real();
            var x = m.Real();
            m.Transforming(target, () => Matrix.CreateScale(x, y));
        });
        Define("rotate", m =>
        {
            var target = m.Peek() is PsArray ? m.Pop() : null;
            var angle = m.Real();
            m.Transforming(target, () => Matrix.CreateRotation(angle * Math.PI / 180));
        });
        Define("transform", m => m.Point((p, matrix) => p.Transform(matrix), inverse: false));
        Define("itransform", m => m.Point((p, matrix) => p.Transform(matrix), inverse: true));
        Define("dtransform", m => m.Point((p, matrix) => Delta(matrix, p.X, p.Y), inverse: false));
        Define("idtransform", m => m.Point((p, matrix) => Delta(matrix, p.X, p.Y), inverse: true));

        // Trayectos.
        Define("newpath", m => m.NewPath());
        Define("moveto", m =>
        {
            var y = m.Real();
            m.MoveTo(m.User(m.Real(), y));
        });
        Define("rmoveto", m =>
        {
            var y = m.Real();
            var x = m.Real();
            m.MoveTo(m.CurrentPoint + Delta(m._g.Ctm, x, y));
        });
        Define("lineto", m =>
        {
            var y = m.Real();
            m.LineTo(m.User(m.Real(), y));
        });
        Define("rlineto", m =>
        {
            var y = m.Real();
            var x = m.Real();
            m.LineTo(m.CurrentPoint + Delta(m._g.Ctm, x, y));
        });
        Define("curveto", m =>
        {
            var v = m.Numbers(6);
            m.CurveTo(m.User(v[0], v[1]), m.User(v[2], v[3]), m.User(v[4], v[5]));
        });
        Define("rcurveto", m =>
        {
            var v = m.Numbers(6);
            var p = m.CurrentPoint;
            var ctm = m._g.Ctm;
            m.CurveTo(p + Delta(ctm, v[0], v[1]), p + Delta(ctm, v[2], v[3]), p + Delta(ctm, v[4], v[5]));
        });
        Define("closepath", m =>
        {
            if (m._g.Current is not null && m._g.Path.Count > 0 && m._g.Path[^1].Kind != Segment.Close)
            {
                m.Add(new PathOp(Segment.Close, default));
                m._g.Current = m._g.Start;
            }
        });
        Define("arc", m =>
        {
            var v = m.Numbers(5);
            m.Arc(v[0], v[1], v[2], v[3], v[4], clockwise: false);
        });
        Define("arcn", m =>
        {
            var v = m.Numbers(5);
            m.Arc(v[0], v[1], v[2], v[3], v[4], clockwise: true);
        });
        Define("arct", m =>
        {
            var v = m.Numbers(5);
            m.TangentArc(v[0], v[1], v[2], v[3], v[4]);
        });
        Define("arcto", m =>
        {
            var v = m.Numbers(5);
            var (t1, t2) = m.TangentArc(v[0], v[1], v[2], v[3], v[4]);
            m.Push(t1.X);
            m.Push(t1.Y);
            m.Push(t2.X);
            m.Push(t2.Y);
        });
        Define("currentpoint", m =>
        {
            var p = m.CurrentPoint.Transform(Inverse(m._g.Ctm));
            m.Push(p.X);
            m.Push(p.Y);
        });
        Define("pathbbox", m =>
        {
            if (m._g.Path.Count == 0)
            {
                throw new PsError("nocurrentpoint");
            }

            var points = m._g.Path.Where(o => o.Kind != Segment.Close).SelectMany(o => o.Kind == Segment.Curve ? new[] { o.A, o.B, o.C } : [o.A]).ToList();
            var box = new Rect(points[0], points[0]);
            foreach (var p in points)
            {
                box = box.Union(new Rect(p, p));
            }

            var user = box.TransformToAABB(Inverse(m._g.Ctm));
            m.Push(user.Left);
            m.Push(user.Top);
            m.Push(user.Right);
            m.Push(user.Bottom);
        });
        foreach (var name in (string[])["flattenpath", "reversepath", "strokepath"])
        {
            Define(name, _ => { });
        }

        Define("clippath", m =>
        {
            var box = m._g.Clip?.Bounds ?? m._page;
            m.NewPath();
            var inverse = Inverse(m._g.Ctm);
            m.Rectangle(box.TransformToAABB(inverse));
        });
        Define("initclip", m => m._g.Clip = null);
        Define("clip", m => m.ClipPath(FillRule.NonZero));
        Define("eoclip", m => m.ClipPath(FillRule.EvenOdd));

        // Pintar.
        Define("fill", m => m.FillPath(FillRule.NonZero));
        Define("eofill", m => m.FillPath(FillRule.EvenOdd));
        Define("stroke", m => m.StrokePath());
        Define("rectfill", m =>
        {
            var rectangles = m.Rectangles().ToList();
            m.GSave();
            m.NewPath();
            rectangles.ForEach(m.Rectangle);
            m.FillPath(FillRule.NonZero);
            m.GRestore();
        });
        Define("rectstroke", m =>
        {
            if (m.Peek() is PsArray { Length: 6 } matrixFirst && m._stack.Count > 1 && IsNumber(m.Peek(1)))
            {
                m.Pop(); // Matriz para el grosor: se ignora.
            }

            var rectangles = m.Rectangles().ToList();
            m.GSave();
            m.NewPath();
            rectangles.ForEach(m.Rectangle);
            m.StrokePath();
            m.GRestore();
        });
        Define("rectclip", m =>
        {
            var rectangles = m.Rectangles().ToList();
            m.NewPath();
            rectangles.ForEach(m.Rectangle);
            m.ClipPath(FillRule.NonZero);
            m.NewPath();
        });

        // Trazo.
        Define("setlinewidth", m => m._g.LineWidth = Math.Abs(m.Real()));
        Define("currentlinewidth", m => m.Push(m._g.LineWidth));
        Define("setlinecap", m => m._g.Cap = m.Int() switch
        {
            1 => PenLineCap.Round,
            2 => PenLineCap.Square,
            _ => PenLineCap.Flat,
        });
        Define("currentlinecap", m => m.Push((int)m._g.Cap switch
        {
            _ when m._g.Cap == PenLineCap.Round => 1,
            _ when m._g.Cap == PenLineCap.Square => 2,
            _ => 0,
        }));
        Define("setlinejoin", m => m._g.Join = m.Int() switch
        {
            1 => PenLineJoin.Round,
            2 => PenLineJoin.Bevel,
            _ => PenLineJoin.Miter,
        });
        Define("currentlinejoin", m => m.Push(m._g.Join == PenLineJoin.Round ? 1 : m._g.Join == PenLineJoin.Bevel ? 2 : 0));
        Define("setmiterlimit", m => m._g.Miter = Math.Max(1, m.Real()));
        Define("currentmiterlimit", m => m.Push(m._g.Miter));
        Define("setdash", m =>
        {
            m._g.DashOffset = m.Real();
            m._g.Dash = [.. m.Pop<PsArray>().All().Select(ToReal).Select(Math.Abs)];
        });
        Define("currentdash", m =>
        {
            m.Push(new PsArray([.. m._g.Dash.Select(d => (object)d)]));
            m.Push(m._g.DashOffset);
        });

        // Color.
        Define("setgray", m =>
        {
            m.SetColorSpace(new PsName("DeviceGray", false));
            m.SetColor([m.Real()]);
        });
        Define("setrgbcolor", m =>
        {
            var v = m.Numbers(3);
            m.SetColorSpace(new PsName("DeviceRGB", false));
            m.SetColor(v);
        });
        Define("setcmykcolor", m =>
        {
            var v = m.Numbers(4);
            m.SetColorSpace(new PsName("DeviceCMYK", false));
            m.SetColor(v);
        });
        Define("sethsbcolor", m =>
        {
            var v = m.Numbers(3);
            var (h, s, b) = (v[0] * 6 % 6, v[1], v[2]);
            var i = (int)Math.Floor(h);
            var f = h - i;
            var (p, q, t) = (b * (1 - s), b * (1 - s * f), b * (1 - s * (1 - f)));
            m.SetColorSpace(new PsName("DeviceRGB", false));
            m.SetColor(i switch
            {
                0 => [b, t, p],
                1 => [q, b, p],
                2 => [p, b, t],
                3 => [p, q, b],
                4 => [t, p, b],
                _ => [b, p, q],
            });
        });
        Define("currentgray", m =>
        {
            var c = m._g.Color;
            m.Push((0.3 * c.R + 0.59 * c.G + 0.11 * c.B) / 255);
        });
        Define("currentrgbcolor", m =>
        {
            var c = m._g.Color;
            m.Push(c.R / 255.0);
            m.Push(c.G / 255.0);
            m.Push(c.B / 255.0);
        });
        Define("currentcmykcolor", m =>
        {
            var c = m._g.Color;
            m.Push(1 - c.R / 255.0);
            m.Push(1 - c.G / 255.0);
            m.Push(1 - c.B / 255.0);
            m.Push(0.0);
        });
        Define("setcolorspace", m => m.SetColorSpace(m.Pop()));
        Define("currentcolorspace", m => m.Push(new PsArray([new PsName(m._g.Space, false)])));
        Define("setcolor", m =>
        {
            if (m._g.Space == "Pattern")
            {
                while (m._stack.Count > 0 && m.Peek() is not (int or double))
                {
                    m.Pop();
                }

                m.SetDeviceColor([0.5], 1);
                return;
            }

            m.SetColor(m.Numbers(m._g.Components));
        });
        Define("setpattern", m =>
        {
            m.Pop();
            m.SetDeviceColor([0.5], 1);
        });
        Define("currentcolor", m =>
        {
            var c = m._g.Color;
            m.Push(c.R / 255.0);
            m.Push(c.G / 255.0);
            m.Push(c.B / 255.0);
        });
        Define("shfill", m => m.Pop());
    }
}
