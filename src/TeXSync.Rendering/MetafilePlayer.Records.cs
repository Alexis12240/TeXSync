using System.Text;
using Avalonia;
using Avalonia.Media;

namespace TeXSync.Rendering;

/// <summary>Los registros de EMF y de WMF y la orden de GDI que repite cada uno.</summary>
internal sealed partial class MetafilePlayer
{
    private int Int(int at) => Int(_data, at);

    private short Short(int at) => Short(_data, at);

    /// <summary>Puntos de 16 o 32 bits, sin pasar del final del registro.</summary>
    private List<Point> Points(int at, int count, bool small, int end)
    {
        count = Math.Clamp(count, 0, Math.Max(end - at, 0) / (small ? 4 : 8));
        return [.. Enumerable.Range(0, count).Select(i => small ? new Point(Short(at + (i * 4)), Short(at + (i * 4) + 2)) : EmfPoint(at + (i * 8)))];
    }

    /// <summary>Varios polígonos o líneas con sus cuentas de puntos.</summary>
    private void PaintMany(IEnumerable<int> counts, List<Point> points, bool close)
    {
        var figures = new Figures();
        var from = 0;
        foreach (var wanted in counts)
        {
            var count = Math.Clamp(wanted, 0, points.Count - from);
            figures.Add(points.GetRange(from, count), Logical(), close);
            from += count;
        }

        Paint(figures, fill: close);
    }

    // ---- EMF

    private void PlayEmf()
    {
        var at = 0;
        while (at + 8 <= _data.Length)
        {
            var (type, size) = (Int(at), Int(at + 4));
            if (size < 8 || at + (long)size > _data.Length || type == 14)
            {
                return;
            }

            Emf(type, at, at + size);
            at += size;
        }
    }

    private Rect EmfRect(int at) => new Rect(EmfPoint(at), EmfPoint(at + 8)).Normalize();

    private Point EmfPoint(int at) => new(Int(at), Int(at + 4));

    private Rect EmfBox(int at) => new(Int(at), Int(at + 4), Int(at + 8), Int(at + 12));

    private void Emf(int type, int at, int end)
    {
        // Los registros 85 a 91 son los 2 a 8 con puntos de 16 bits.
        var small = type is >= 85 and <= 91;
        type = small ? type - 83 : type;
        var index = Int(at + 8);
        switch (type)
        {
            case 2:
                var curve = Points(at + 28, Int(at + 24), small, end);
                if (curve.Count > 0)
                {
                    var figures = new Figures();
                    figures.Move(curve[0].Transform(Logical()));
                    figures.AddCurves(curve, 1, Logical());
                    Paint(figures, fill: false);
                }

                break;
            case 3 or 4:
                Paint(Polyline(Points(at + 28, Int(at + 24), small, end), Logical(), close: type == 3), fill: type == 3);
                break;
            case 5 or 6:
                Continue(Points(at + 28, Int(at + 24), small, end), curves: type == 5);
                break;
            case 7 or 8:
                var parts = Math.Clamp(Int(at + 24), 0, (end - at) / 4);
                PaintMany(Enumerable.Range(0, parts).Select(i => Int(at + 32 + (i * 4))), Points(at + 32 + (parts * 4), Int(at + 28), small, end), close: type == 8);
                break;
            case 9:
                _state.WindowExtent = EmfPoint(at + 8);
                break;
            case 10:
                _state.WindowOrigin = EmfPoint(at + 8);
                break;
            case 11:
                _state.ViewportExtent = EmfPoint(at + 8);
                break;
            case 12:
                _state.ViewportOrigin = EmfPoint(at + 8);
                break;
            case 17:
                _state.MapMode = index;
                break;
            case 18:
                _state.Opaque = index == 2;
                break;
            case 19:
                _state.Winding = index == 2;
                break;
            case 22:
                _state.TextAlign = index;
                break;
            case 24:
                _state.TextColor = Rgb(index);
                break;
            case 25:
                _state.Background = Rgb(index);
                break;
            case 27:
                _state.Position = EmfPoint(at + 8);
                _recording?.Move(_state.Position.Transform(Logical()));
                break;
            case 29 or 30:
                Clip(Polygon(EmfRect(at + 8), Logical()).ToGeometry(false), type == 30 ? 1 : 4);
                break;
            case 31:
                _state.ViewportExtent = Scaled(_state.ViewportExtent, at + 8);
                break;
            case 32:
                _state.WindowExtent = Scaled(_state.WindowExtent, at + 8);
                break;
            case 33:
                Save();
                break;
            case 34:
                Restore(index);
                break;
            case 35 or 36:
                double Cell(int i) => BitConverter.Int32BitsToSingle(Int(at + 8 + (i * 4)));
                var world = new Matrix(Cell(0), Cell(1), Cell(2), Cell(3), Cell(4), Cell(5));
                _state.World = (type == 35 ? 4 : Int(at + 32)) switch
                {
                    1 => Matrix.Identity,
                    2 => world * _state.World,
                    3 => _state.World * world,
                    _ => world,
                };
                break;
            case 37:
                Select(index < 0 ? Stock(index & 0x7FFFFFFF) : _objects.GetValueOrDefault(index));
                break;
            case 38:
                _objects[index] = MakePen(Int(at + 12), Int(at + 16), Int(at + 24), cosmetic: false);
                break;
            case 39:
                _objects[index] = MakeBrush(Int(at + 12), Int(at + 16));
                break;
            case 40:
                _objects.Remove(index);
                break;
            case 93 or 94:
                _objects[index] = PatternBrush(Dib(at + Int(at + 16), at + Int(at + 24)));
                break;
            case 95:
                _objects[index] = MakePen(Int(at + 28), Int(at + 32), Int(at + 40), cosmetic: (Int(at + 28) & 0x10000) == 0);
                break;
            case 82 when end - at >= 104:
                _objects[index] = MakeFont(Encoding.Unicode.GetString(_data, at + 40, 64), Int(at + 12), Int(at + 20), Int(at + 28), at + 32);
                break;
            case 42:
                Ellipse(EmfRect(at + 8), 0);
                break;
            case 43:
                Box(EmfRect(at + 8));
                break;
            case 44:
                Box(EmfRect(at + 8), Int(at + 24), Int(at + 28));
                break;
            case 45 or 46 or 47 or 55:
                Ellipse(EmfRect(at + 8), type == 55 ? 4 : type - 44, EmfPoint(at + 24), EmfPoint(at + 32));
                break;
            case 54:
                Continue([EmfPoint(at + 8)], curves: false);
                break;
            case 57:
                _state.Clockwise = index == 2;
                break;
            case 59:
                _recording = new Figures();
                break;
            case 60:
                (_path, _recording) = (_recording, null);
                break;
            case 61:
                _recording?.Close();
                break;
            case 62 or 63 or 64:
                if (_path is { } path)
                {
                    Paint(path, fill: type != 64, stroke: type != 62);
                }

                _path = null;
                break;
            case 67:
                if (_path is { } outline)
                {
                    Clip(outline.ToGeometry(_state.Winding), index);
                }

                _path = null;
                break;
            case 68:
                (_path, _recording) = (null, null);
                break;
            case 71 or 74:
                var brush = type == 71 ? (_objects.GetValueOrDefault(Int(at + 28)) as BrushObject)?.Fill : _state.Brush.Fill;
                if (brush is not null)
                {
                    Clipped(() => _context.DrawGeometry(brush, null, Region(at + (type == 71 ? 32 : 28), end)));
                }

                break;
            case 75:
                Clip(index == 0 ? null : Region(at + 16, end), Int(at + 12));
                break;
            case 76 or 77 or 114:
                EmfBlit(type, at);
                break;
            case 80:
                Blit(Dib(at + Int(at + 48), at + Int(at + 56)), EmfBox(at + 32), new Rect(Int(at + 24), Int(at + 28), Int(at + 40), Int(at + 44)), 0x00CC0020);
                break;
            case 81:
                Blit(Dib(at + Int(at + 48), at + Int(at + 56)), EmfBox(at + 32), new Rect(Int(at + 24), Int(at + 28), Int(at + 72), Int(at + 76)), Int(at + 68));
                break;
            case 83 or 84:
                EmfText(at, end, wide: type == 84);
                break;
        }
    }

    /// <summary>Multiplica un tamaño por las dos fracciones de un registro de escala.</summary>
    private Vector Scaled(Vector extent, int at) => new(extent.X * Int(at) / Nonzero(Int(at + 4)), extent.Y * Int(at + 8) / Nonzero(Int(at + 12)));

    private void EmfBlit(int type, int at)
    {
        var target = EmfBox(at + 24);
        var rop = Int(at + 40);
        if (Int(at + 88) == 0)
        {
            PatternBlit(target, rop);
            return;
        }

        var size = type == 76 ? target.Size : new Size(Int(at + 100), Int(at + 104));
        var blend = type == 114;
        var perPixel = blend && (rop >> 24) != 0;
        Blit(Dib(at + Int(at + 84), at + Int(at + 92), perPixel), new Rect(EmfPoint(at + 44), size), target, blend ? 0x00CC0020 : rop, perPixel,
            blend ? ((rop >> 16) & 0xFF) / 255.0 : 1);
    }

    private void EmfText(int at, int end, bool wide)
    {
        var count = Int(at + 44);
        var start = at + (long)Int(at + 48);
        var bytes = wide ? count * 2L : count;

        // Con índices de letra (0x10) no hay texto: dependen del tipo de letra de quien lo grabó.
        if ((Int(at + 52) & 0x10) != 0 || count <= 0 || start < at || start + bytes > end)
        {
            return;
        }

        var text = wide ? Encoding.Unicode.GetString(_data, (int)start, (int)bytes) : Ansi(_data.AsSpan((int)start, count));
        var offset = Int(at + 72);
        var advances = offset > 0 && at + offset + (count * 4L) <= end ? Enumerable.Range(0, count).Select(i => (double)Int(at + offset + (i * 4))) : [];
        Text(text, EmfPoint(at + 36), [.. advances]);
    }

    /// <summary>Región: rectángulos en coordenadas de dispositivo.</summary>
    private StreamGeometry Region(int at, int end)
    {
        var figures = new Figures();
        var first = at + Math.Max(Int(at), 32);
        for (var i = 0; i < Int(at + 8) && first + ((i + 1) * 16L) <= end; i++)
        {
            figures.Items.AddRange(Polygon(EmfRect(first + (i * 16)), _page).Items);
        }

        return figures.ToGeometry(winding: true);
    }

    // ---- WMF

    private void PlayWmf()
    {
        foreach (var (function, at, end) in WmfRecords(_data))
        {
            Wmf(function, at, end);
        }
    }

    /// <summary>Los registros de un WMF: su función y dónde están sus datos.</summary>
    private static IEnumerable<(int Function, int At, int End)> WmfRecords(byte[] data)
    {
        // Detrás de la cabecera «colocable» (22 bytes), si la hay, y de la del metarchivo.
        var at = (Pictures.IsPlaceable(data) ? 22 : 0) + 18;
        while (at + 6 <= data.Length)
        {
            var size = Int(data, at) * 2L;
            var function = (ushort)Short(data, at + 4);
            if (size < 6 || at + size > data.Length || function == 0)
            {
                yield break;
            }

            yield return (function, at + 6, at + (int)size);
            at += (int)size;
        }
    }

    /// <summary>Tamaño de un WMF sin cabecera «colocable»: la primera ventana que fija.</summary>
    private static Rect WmfWindow(byte[] data)
    {
        Point origin = default;
        foreach (var (function, at, _) in WmfRecords(data))
        {
            var point = new Point(Short(data, at + 2), Short(data, at));
            if (function == 0x020B)
            {
                origin = point;
            }
            else if (function == 0x020C)
            {
                return new Rect(origin, origin + point).Normalize();
            }
        }

        return default;
    }

    /// <summary>Guarda un objeto en el primer número libre.</summary>
    private void Store(object item)
    {
        var index = 0;
        while (_objects.ContainsKey(index))
        {
            index++;
        }

        _objects[index] = item;
    }

    /// <summary>Punto guardado con la y delante, como casi todos los de WMF.</summary>
    private Point WmfPoint(int at) => new(Short(at + 2), Short(at));

    /// <summary>Caja guardada como abajo, derecha, arriba, izquierda.</summary>
    private Rect WmfRect(int at) => new Rect(WmfPoint(at + 4), WmfPoint(at)).Normalize();

    /// <summary>Caja guardada como alto, ancho, arriba, izquierda.</summary>
    private Rect WmfBox(int at) => new(WmfPoint(at + 4), new Size(Short(at + 2), Short(at)));

    private void Wmf(int function, int at, int end)
    {
        switch (function)
        {
            case 0x0201:
                _state.Background = Rgb(Int(at));
                break;
            case 0x0209:
                _state.TextColor = Rgb(Int(at));
                break;
            case 0x0102:
                _state.Opaque = Short(at) == 2;
                break;
            case 0x0106:
                _state.Winding = Short(at) == 2;
                break;
            case 0x012E:
                _state.TextAlign = Short(at);
                break;
            case 0x020B:
                _state.WindowOrigin = WmfPoint(at);
                break;
            case 0x020C:
                _state.WindowExtent = WmfPoint(at);
                break;
            case 0x0214:
                _state.Position = WmfPoint(at);
                break;
            case 0x0213:
                Continue([WmfPoint(at)], curves: false);
                break;
            case 0x0415 or 0x0416:
                Clip(Polygon(WmfRect(at), Logical()).ToGeometry(false), function == 0x0416 ? 1 : 4);
                break;
            case 0x0418:
                Ellipse(WmfRect(at), 0);
                break;
            case 0x041B:
                Box(WmfRect(at));
                break;
            case 0x061C:
                Box(WmfRect(at + 4), Short(at + 2), Short(at));
                break;
            case 0x0817 or 0x0830 or 0x081A:
                Ellipse(WmfRect(at + 8), function switch { 0x0817 => 1, 0x0830 => 2, _ => 3 }, WmfPoint(at + 4), WmfPoint(at));
                break;
            case 0x0324 or 0x0325:
                Paint(Polyline(Points(at + 2, Short(at), small: true, end), Logical(), close: function == 0x0324), fill: function == 0x0324);
                break;
            case 0x0538:
                var parts = Math.Clamp((int)Short(at), 0, (end - at) / 2);
                PaintMany(Enumerable.Range(0, parts).Select(i => (int)Short(at + 2 + (i * 2))), Points(at + 2 + (parts * 2), int.MaxValue, small: true, end), close: true);
                break;
            case 0x001E:
                Save();
                break;
            case 0x0127:
                Restore(Short(at));
                break;
            case 0x012D:
                Select(_objects.GetValueOrDefault((ushort)Short(at)));
                break;
            case 0x01F0:
                _objects.Remove((ushort)Short(at));
                break;
            case 0x02FA:
                Store(MakePen(Short(at), Short(at + 2), Int(at + 6), cosmetic: false));
                break;
            case 0x02FC:
                Store(MakeBrush(Short(at), Int(at + 2)));
                break;
            case 0x02FB when end - at >= 18:
                Store(MakeFont(Ansi(_data.AsSpan(at + 18, Math.Min(32, end - at - 18))), Short(at), Short(at + 4), Short(at + 8), at + 10));
                break;
            case 0x01F9 or 0x0142:
                Store(PatternBrush(function == 0x0142 ? Dib(at + 4, null) : null));
                break;
            case 0x00F7 or 0x06FF or 0x02FB:
                Store(new OtherObject());
                break;
            case 0x0521:
                var length = Math.Clamp((int)Short(at), 0, end - at - 2);
                Text(Ansi(_data.AsSpan(at + 2, length)), WmfPoint(at + 2 + ((length + 1) / 2 * 2)), []);
                break;
            case 0x0A32:
                WmfText(at, end);
                break;
            case 0x061D:
                PatternBlit(WmfBox(at + 4), Int(at));
                break;
            case 0x0940 when end - at > 24:
                var target = WmfBox(at + 8);
                Blit(Dib(at + 16, null), new Rect(WmfPoint(at + 4), target.Size), target, Int(at));
                break;
            case 0x0B41 when end - at > 28:
                Blit(Dib(at + 20, null), WmfBox(at + 4), WmfBox(at + 12), Int(at));
                break;
            case 0x0F43:
                Blit(Dib(at + 22, null), WmfBox(at + 6), WmfBox(at + 14), Int(at));
                break;
        }
    }

    private void WmfText(int at, int end)
    {
        var count = Short(at + 4);
        var start = at + 8 + ((Short(at + 6) & 6) != 0 ? 8 : 0);
        if (count <= 0 || start + count > end)
        {
            return;
        }

        var spacing = start + ((count + 1) / 2 * 2);
        var advances = spacing + (count * 2) <= end ? Enumerable.Range(0, count).Select(i => (double)Short(spacing + (i * 2))) : [];
        Text(Ansi(_data.AsSpan(start, count)), WmfPoint(at), [.. advances]);
    }
}
