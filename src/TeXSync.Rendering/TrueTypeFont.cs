using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace TeXSync.Rendering;

/// <summary>
/// Pasa una letra OpenType con trazos de PostScript (<c>CFF</c>) a trazos de TrueType, en memoria. Ni Word ni el que escribe los
/// PDF incrustan las primeras: uno pone otra letra y el otro deja cada carácter como un dibujo suelto. Lo demás del archivo
/// (anchos, medidas, caracteres, ligaduras y pares) se queda como está, y el nombre de la versión dice que se ha convertido.
/// </summary>
internal static class TrueTypeFont
{
    /// <summary>Lo más que se aparta un trazo del original, en milésimas del tamaño de la letra.</summary>
    private const double Tolerance = 0.4;

    public static byte[] From(byte[] openType)
    {
        var tables = Tables(openType);
        if (!tables.Remove("CFF "))
        {
            return openType;
        }

        tables.Remove("VORG");
        tables.Remove("DSIG");
        using var data = SKData.CreateCopy(openType);
        using var typeface = SKTypeface.FromData(data) ?? throw new InvalidDataException("La letra no se puede leer.");
        var head = tables["head"];
        var count = BinaryPrimitives.ReadUInt16BigEndian(tables["maxp"].AsSpan(4));
        using var font = new SKFont(typeface, BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(18))) { Hinting = SKFontHinting.None, Subpixel = true, LinearMetrics = true };

        var (glyphs, offsets) = (new MemoryStream(), new byte[(count + 1) * 4]);
        var metrics = tables["hmtx"];
        int full = BinaryPrimitives.ReadUInt16BigEndian(tables["hhea"].AsSpan(34));
        var (mostPoints, mostContours) = (0, 0);
        for (var glyph = 0; glyph < count; glyph++)
        {
            using var path = font.GetGlyphPath((ushort)glyph);
            var contours = path is null ? [] : Contours(path);
            if (contours.Count > 0)
            {
                Write(glyphs, contours);
                (mostPoints, mostContours) = (Math.Max(mostPoints, contours.Sum(c => c.Count)), Math.Max(mostContours, contours.Count));

                // El margen izquierdo es donde empieza el trazo: si no, se movería.
                BinaryPrimitives.WriteInt16BigEndian(metrics.AsSpan(glyph < full ? (glyph * 4) + 2 : (full * 4) + ((glyph - full) * 2)), (short)contours.Min(c => c.Min(p => p.X)));
            }

            BinaryPrimitives.WriteUInt32BigEndian(offsets.AsSpan((glyph + 1) * 4), (uint)glyphs.Length);
        }

        // Latin Modern trae el espacio duro la mitad más ancho que el normal; en LaTeX, «~» mide lo que un espacio.
        int hard = typeface.GetGlyph('\u00A0'), space = typeface.GetGlyph(' ');
        if (hard > 0 && hard < full && space > 0 && space < full)
        {
            metrics.AsSpan(space * 4, 2).CopyTo(metrics.AsSpan(hard * 4));
        }

        var limits = new byte[32];
        BinaryPrimitives.WriteUInt32BigEndian(limits, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(limits.AsSpan(4), count);
        BinaryPrimitives.WriteUInt16BigEndian(limits.AsSpan(6), (ushort)mostPoints);
        BinaryPrimitives.WriteUInt16BigEndian(limits.AsSpan(8), (ushort)mostContours);
        BinaryPrimitives.WriteUInt16BigEndian(limits.AsSpan(14), 2); // maxZones

        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(8), 0);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1); // Posiciones de 32 bits en loca.
        (tables["glyf"], tables["loca"], tables["maxp"], tables["name"]) = (glyphs.ToArray(), offsets, limits, Renamed(tables["name"]));
        return Join(tables);
    }

    // ---------------------------------------------------------------- Trazos

    private readonly record struct Point(int X, int Y, bool OnCurve);

    private static List<List<Point>> Contours(SKPath path)
    {
        var contours = new List<List<Point>>();
        List<Point>? current = null;
        using var iterator = path.CreateRawIterator();
        var p = new SKPoint[4];
        for (var verb = iterator.Next(p); verb != SKPathVerb.Done; verb = iterator.Next(p))
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    contours.Add(current = []);
                    Add(p[0].X, p[0].Y, true);
                    break;
                case SKPathVerb.Line:
                    Add(p[1].X, p[1].Y, true);
                    break;
                case SKPathVerb.Quad:
                    Add(p[1].X, p[1].Y, false);
                    Add(p[2].X, p[2].Y, true);
                    break;
                case SKPathVerb.Cubic:
                    Cubic(p[0], p[1], p[2], p[3]);
                    break;
            }
        }

        foreach (var contour in contours)
        {
            if (contour.Count > 1 && contour[^1] == contour[0])
            {
                contour.RemoveAt(contour.Count - 1);
            }
        }

        contours.RemoveAll(c => c.Count < 3);
        return contours;

        void Add(double x, double y, bool onCurve)
        {
            var point = new Point((int)Math.Round(x), (int)Math.Round(-y), onCurve); // En una letra, la altura crece hacia arriba.
            if (current is not null && (current.Count == 0 || current[^1] != point))
            {
                current.Add(point);
            }
        }

        // Una curva de PostScript son varias de TrueType: tantas como hagan falta para no apartarse de ella.
        void Cubic(SKPoint a, SKPoint b, SKPoint c, SKPoint d)
        {
            double Third(float a, float b, float c, float d) => d - (3.0 * c) + (3.0 * b) - a;
            var error = Math.Sqrt(3) / 36 * Math.Sqrt(Math.Pow(Third(a.X, b.X, c.X, d.X), 2) + Math.Pow(Third(a.Y, b.Y, c.Y, d.Y), 2));
            var parts = Math.Clamp((int)Math.Ceiling(Math.Cbrt(error / Tolerance)), 1, 8);
            for (var i = 0; i < parts; i++)
            {
                var (from, to) = ((double)i / parts, (double)(i + 1) / parts);
                var (start, end) = (At(from), At(to));
                var (tangent, back) = (Slope(from), Slope(to));
                var step = (to - from) / 3;
                double Control(double start, double tangent, double back, double end) => ((3 * (start + (tangent * step) + end - (back * step))) - start - end) / 4;
                Add(Control(start.X, tangent.X, back.X, end.X), Control(start.Y, tangent.Y, back.Y, end.Y), false);
                Add(end.X, end.Y, true);
            }

            (double X, double Y) At(double t)
            {
                double Value(double a, double b, double c, double d) => (Math.Pow(1 - t, 3) * a) + (3 * Math.Pow(1 - t, 2) * t * b) + (3 * (1 - t) * t * t * c) + (t * t * t * d);
                return (Value(a.X, b.X, c.X, d.X), Value(a.Y, b.Y, c.Y, d.Y));
            }

            (double X, double Y) Slope(double t)
            {
                double Value(double a, double b, double c, double d) => 3 * ((Math.Pow(1 - t, 2) * (b - a)) + (2 * (1 - t) * t * (c - b)) + (t * t * (d - c)));
                return (Value(a.X, b.X, c.X, d.X), Value(a.Y, b.Y, c.Y, d.Y));
            }
        }
    }

    private static void Write(MemoryStream output, List<List<Point>> contours)
    {
        Span<byte> two = stackalloc byte[2];
        void Number(int value, Span<byte> two)
        {
            BinaryPrimitives.WriteInt16BigEndian(two, (short)value);
            output.Write(two);
        }

        var points = contours.SelectMany(c => c).ToList();
        Number(contours.Count, two);
        Number(points.Min(p => p.X), two);
        Number(points.Min(p => p.Y), two);
        Number(points.Max(p => p.X), two);
        Number(points.Max(p => p.Y), two);
        var last = -1;
        foreach (var contour in contours)
        {
            Number(last += contour.Count, two);
        }

        Number(0, two); // Sin instrucciones.
        foreach (var point in points)
        {
            output.WriteByte((byte)(point.OnCurve ? 1 : 0));
        }

        var previous = 0;
        foreach (var point in points)
        {
            Number(point.X - previous, two);
            previous = point.X;
        }

        previous = 0;
        foreach (var point in points)
        {
            Number(point.Y - previous, two);
            previous = point.Y;
        }

        while (output.Length % 4 != 0)
        {
            output.WriteByte(0);
        }
    }

    // ---------------------------------------------------------------- Archivo

    private static SortedDictionary<string, byte[]> Tables(byte[] font)
    {
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)); i++)
        {
            var entry = font.AsSpan(12 + (i * 16));
            tables[Encoding.ASCII.GetString(entry[..4])] = font.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(entry[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(entry[12..])).ToArray();
        }

        return tables;
    }

    /// <summary>La tabla de nombres con la nota de que es una conversión, detrás del nombre de la versión.</summary>
    private static byte[] Renamed(byte[] names)
    {
        const int version = 5;
        var note = "; converted to TrueType outlines by TeXSync";
        int count = BinaryPrimitives.ReadUInt16BigEndian(names.AsSpan(2)), storage = BinaryPrimitives.ReadUInt16BigEndian(names.AsSpan(4));
        var output = new List<byte>(names);
        for (var i = 0; i < count; i++)
        {
            var record = 6 + (i * 12);
            if (BinaryPrimitives.ReadUInt16BigEndian(names.AsSpan(record + 6)) != version)
            {
                continue;
            }

            var (length, offset) = (BinaryPrimitives.ReadUInt16BigEndian(names.AsSpan(record + 8)), BinaryPrimitives.ReadUInt16BigEndian(names.AsSpan(record + 10)));
            var isWide = BinaryPrimitives.ReadUInt16BigEndian(names.AsSpan(record)) is 0 or 3;
            byte[] text = [.. names.AsSpan(storage + offset, length), .. (isWide ? Encoding.BigEndianUnicode : Encoding.ASCII).GetBytes(note)];
            var place = new byte[4];
            BinaryPrimitives.WriteUInt16BigEndian(place, (ushort)text.Length);
            BinaryPrimitives.WriteUInt16BigEndian(place.AsSpan(2), (ushort)(output.Count - storage));
            for (var b = 0; b < 4; b++)
            {
                output[record + 8 + b] = place[b];
            }

            output.AddRange(text);
        }

        return [.. output];
    }

    private static byte[] Join(SortedDictionary<string, byte[]> tables)
    {
        var start = 12 + (tables.Count * 16);
        var font = new byte[start + tables.Values.Sum(t => (t.Length + 3) & ~3)];
        var log = (int)Math.Log2(tables.Count);
        BinaryPrimitives.WriteUInt32BigEndian(font, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(4), (ushort)tables.Count);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(6), (ushort)(16 << log));
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(8), (ushort)log);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(10), (ushort)((tables.Count * 16) - (16 << log)));
        var (at, head) = (start, 0);
        foreach (var (index, (name, table)) in tables.Index())
        {
            table.CopyTo(font, at);
            var entry = font.AsSpan(12 + (index * 16));
            Encoding.ASCII.GetBytes(name, entry);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], Sum(font.AsSpan(at, (table.Length + 3) & ~3)));
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(entry[12..], (uint)table.Length);
            head = name == "head" ? at : head;
            at += (table.Length + 3) & ~3;
        }

        BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(head + 8), unchecked(0xB1B0AFBA - Sum(font)));
        return font;
    }

    private static uint Sum(ReadOnlySpan<byte> data)
    {
        var sum = 0u;
        for (var i = 0; i < data.Length; i += 4)
        {
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data[i..]));
        }

        return sum;
    }
}
