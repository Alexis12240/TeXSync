namespace TeXSync.Rendering;

/// <summary>
/// Descomprime las páginas en blanco y negro de los escáneres y faxes: CCITT grupo 3 (de una y dos dimensiones), grupo 4
/// (recomendaciones T.4 y T.6) y la variante RLE de TIFF. El resultado lleva un bit por punto, con 1 en lo negro.
/// </summary>
internal sealed class FaxDecoder
{
    /// <summary>Códigos de los tramos blancos de 0 a 63 puntos, en orden.</summary>
    private const string WhiteEnds =
        "00110101 000111 0111 1000 1011 1100 1110 1111 10011 10100 00111 01000 001000 000011 110100 110101 101010 101011 0100111 0001100 " +
        "0001000 0010111 0000011 0000100 0101000 0101011 0010011 0100100 0011000 00000010 00000011 00011010 00011011 00010010 00010011 " +
        "00010100 00010101 00010110 00010111 00101000 00101001 00101010 00101011 00101100 00101101 00000100 00000101 00001010 00001011 " +
        "01010010 01010011 01010100 01010101 00100100 00100101 01011000 01011001 01011010 01011011 01001010 01001011 00110010 00110011 00110100";

    /// <summary>De 64 a 1728, de 64 en 64: van delante de uno de los anteriores.</summary>
    private const string WhiteTens =
        "11011 10010 010111 0110111 00110110 00110111 01100100 01100101 01101000 01100111 011001100 011001101 011010010 011010011 011010100 " +
        "011010101 011010110 011010111 011011000 011011001 011011010 011011011 010011000 010011001 010011010 011000 010011011";

    private const string BlackEnds =
        "0000110111 010 11 10 011 0011 0010 00011 000101 000100 0000100 0000101 0000111 00000100 00000111 000011000 0000010111 0000011000 " +
        "0000001000 00001100111 00001101000 00001101100 00000110111 00000101000 00000010111 00000011000 000011001010 000011001011 " +
        "000011001100 000011001101 000001101000 000001101001 000001101010 000001101011 000011010010 000011010011 000011010100 000011010101 " +
        "000011010110 000011010111 000001101100 000001101101 000011011010 000011011011 000001010100 000001010101 000001010110 000001010111 " +
        "000001100100 000001100101 000001010010 000001010011 000000100100 000000110111 000000111000 000000100111 000000101000 000001011000 " +
        "000001011001 000000101011 000000101100 000001011010 000001100110 000001100111";

    private const string BlackTens =
        "0000001111 000011001000 000011001001 000001011011 000000110011 000000110100 000000110101 0000001101100 0000001101101 0000001001010 " +
        "0000001001011 0000001001100 0000001001101 0000001110010 0000001110011 0000001110100 0000001110101 0000001110110 0000001110111 " +
        "0000001010010 0000001010011 0000001010100 0000001010101 0000001011010 0000001011011 0000001100100 0000001100101";

    /// <summary>De 1792 a 2560, iguales para los dos colores.</summary>
    private const string LongTens =
        "00000001000 00000001100 00000001101 000000010010 000000010011 000000010100 000000010101 000000010110 000000010111 000000011100 " +
        "000000011101 000000011110 000000011111";

    /// <summary>Bits del código más largo: el índice de las tablas.</summary>
    private const int Longest = 13;

    private static readonly (byte Bits, short Run)[] White = Table(WhiteEnds, WhiteTens);
    private static readonly (byte Bits, short Run)[] Black = Table(BlackEnds, BlackTens);

    private readonly byte[] _data;
    private readonly int _width;

    /// <summary>Siguiente bit por leer.</summary>
    private long _position;

    private FaxDecoder(byte[] data, int width) => (_data, _width) = (data, width);

    private bool AtEnd => _position >= _data.Length * 8L;

    /// <param name="data">Los datos, con el primer punto en el bit más alto.</param>
    /// <param name="compression">La etiqueta Compression de TIFF: 2 (RLE), 3 (grupo 3) o 4 (grupo 4).</param>
    /// <param name="twoDimensional">Grupo 3 con líneas descritas a partir de la anterior.</param>
    public static byte[] Decode(byte[] data, int width, int height, int compression, bool twoDimensional)
    {
        var stride = (width + 7) / 8;
        var result = new byte[stride * height];
        var decoder = new FaxDecoder(data, width);
        List<int> previous = [], current = [];
        for (var y = 0; y < height && !decoder.AtEnd; y++)
        {
            current.Clear();
            var fine = compression switch
            {
                4 => decoder.ByReference(previous, current),
                3 => decoder.StartLine(twoDimensional) ? decoder.ByReference(previous, current) : decoder.ByRuns(current),
                _ => decoder.ByRuns(current),
            };
            if (!fine && compression == 4)
            {
                break; // Final de los datos, o dañados: lo demás depende de esta línea.
            }

            Fill(result.AsSpan(y * stride, stride), current, width);
            if (compression == 2)
            {
                decoder._position = (decoder._position + 7) & ~7;
            }
            else if (!fine)
            {
                decoder.SkipToMark();
            }

            (previous, current) = (current, previous);
        }

        return result;
    }

    private static (byte, short)[] Table(string ends, string tens)
    {
        var table = new (byte, short)[1 << Longest];
        void Add(string codes, int run, int step)
        {
            foreach (var code in codes.Split(' '))
            {
                var free = Longest - code.Length;
                Array.Fill(table, ((byte)code.Length, (short)run), Convert.ToInt32(code, 2) << free, 1 << free);
                run += step;
            }
        }

        Add(ends, 0, 1);
        Add(tens, 64, 64);
        Add(LongTens, 1792, 64);
        return table;
    }

    /// <summary>Pinta de negro desde cada cambio de color par (el primero va de blanco a negro) hasta el siguiente.</summary>
    private static void Fill(Span<byte> row, List<int> changes, int width)
    {
        for (var i = 0; i < changes.Count; i += 2)
        {
            var end = i + 1 < changes.Count ? changes[i + 1] : width;
            for (var x = changes[i]; x < end; x++)
            {
                if ((x & 7) == 0 && end - x >= 8)
                {
                    row[x >> 3] = 0xFF;
                    x += 7;
                }
                else
                {
                    row[x >> 3] |= (byte)(0x80 >> (x & 7));
                }
            }
        }
    }

    /// <summary>Los próximos bits (24 como mucho) sin avanzar; ceros pasado el final.</summary>
    private int Peek(int count)
    {
        var at = (int)(_position >> 3);
        var bits = 0u;
        for (var i = 0; i < 4; i++)
        {
            bits = (bits << 8) | (at + i < _data.Length ? _data[at + i] : 0u);
        }

        return (int)((bits << (int)(_position & 7)) >> (32 - count));
    }

    /// <summary>Largo del tramo siguiente de un color, o -1 si no hay ningún código válido.</summary>
    private int Run(bool black)
    {
        var total = 0;
        while (true)
        {
            var (bits, run) = (black ? Black : White)[Peek(Longest)];
            if (bits == 0)
            {
                return -1;
            }

            _position += bits;
            total += run;
            if (run < 64 || total > _width)
            {
                return total;
            }
        }
    }

    /// <summary>Una línea escrita como tramos blancos y negros alternos.</summary>
    private bool ByRuns(List<int> changes)
    {
        var black = false;
        for (var x = 0; x < _width; black = !black)
        {
            var run = Run(black);
            if (run < 0)
            {
                return false;
            }

            x = Math.Min(x + run, _width);
            changes.Add(x);
        }

        return true;
    }

    /// <summary>Una línea escrita según dónde cambia de color respecto a la anterior.</summary>
    private bool ByReference(List<int> above, List<int> changes)
    {
        var (x, black, next) = (-1, false, 0);
        while (x < _width)
        {
            // Primer cambio de arriba a la derecha de aquí y hacia el color contrario; un paso atrás puede volver a valer.
            next = Math.Max(next - 3, 0);
            next += (next & 1) == (black ? 1 : 0) ? 0 : 1;
            while (next < above.Count && above[next] <= x)
            {
                next += 2;
            }

            var code = Peek(7);
            var (length, shift) = code switch
            {
                >= 0b1000000 => (1, 0),
                >= 0b0110000 => (3, 1),
                >= 0b0100000 => (3, -1),
                >= 0b0010000 => (3, (int?)null),
                >= 0b0001000 => (4, null),
                >= 0b0000110 => (6, 2),
                >= 0b0000100 => (6, -2),
                0b0000011 => (7, 3),
                0b0000010 => (7, -3),
                _ => (0, null),
            };
            _position += length;
            if (shift is { } by)
            {
                x = Math.Clamp((next < above.Count ? above[next] : _width) + by, Math.Max(x, 0), _width);
                changes.Add(x);
                black = !black;
            }
            else if (length == 4)
            {
                // Lo de arriba empieza y acaba dentro de este tramo.
                x = next + 1 < above.Count ? above[next + 1] : _width;
            }
            else if (length == 3 && Run(black) is var first and >= 0 && Run(!black) is var second and >= 0)
            {
                var start = Math.Min(Math.Max(x, 0) + first, _width);
                x = Math.Min(start + second, _width);
                changes.Add(start);
                changes.Add(x);
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Pasa la marca de fin de línea (once ceros o más y un uno), si está; devuelve si la línea va por referencia.</summary>
    private bool StartLine(bool twoDimensional)
    {
        if (Peek(11) != 0)
        {
            return false;
        }

        while (!AtEnd && Peek(1) == 0)
        {
            _position++;
        }

        _position++;
        if (!twoDimensional)
        {
            return false;
        }

        var byReference = Peek(1) == 0;
        _position++;
        return byReference;
    }

    /// <summary>Avanza hasta la siguiente marca de fin de línea.</summary>
    private void SkipToMark()
    {
        while (!AtEnd && Peek(11) != 0)
        {
            _position++;
        }
    }
}
