using System.Globalization;
using System.Text;

namespace TeXSync.Rendering.PostScript;

/// <summary>El texto de un programa, que se lee símbolo a símbolo y del que también leen los datos de las imágenes (<c>currentfile</c>).</summary>
internal sealed class PsSource : PsFile
{
    private readonly byte[] _bytes;
    private readonly int _end;

    public PsSource(byte[] bytes, int start, int end)
    {
        _bytes = bytes;
        Position = start;
        _end = end;
    }

    public int Position { get; set; }

    public override int Read() => Position < _end ? _bytes[Position++] : -1;

    public int Peek() => Position < _end ? _bytes[Position] : -1;

    public override void Close() => Position = _end;

    private static bool IsSpace(int b) => b is ' ' or '\t' or '\r' or '\n' or '\f' or 0;

    private static bool IsDelimiter(int b) => b is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';

    /// <summary>El siguiente objeto, o <c>null</c> al final. Los procedimientos se leen enteros.</summary>
    public object? Next(int depth = 0)
    {
        while (true)
        {
            var b = Read();
            switch (b)
            {
                case -1:
                    return null;
                case '%':
                    while (Peek() is not (-1 or '\r' or '\n'))
                    {
                        Position++;
                    }

                    continue;
                case '(':
                    return LiteralString();
                case '<':
                    if (Peek() == '<')
                    {
                        Position++;
                        return new PsName("<<", true);
                    }

                    if (Peek() == '~')
                    {
                        Position++;
                        return Ascii85String();
                    }

                    return HexString();
                case '>':
                    if (Peek() == '>')
                    {
                        Position++;
                        return new PsName(">>", true);
                    }

                    throw new PsError("syntaxerror");
                case '[':
                case ']':
                    return new PsName(((char)b).ToString(), true);
                case '{':
                    return Procedure(depth);
                case '}':
                    throw new PsError("syntaxerror");
                case ')':
                    throw new PsError("syntaxerror");
                default:
                    if (IsSpace(b))
                    {
                        continue;
                    }

                    return Word(b);
            }
        }
    }

    private PsArray Procedure(int depth)
    {
        if (depth > 100)
        {
            throw new PsError("limitcheck");
        }

        var items = new List<object>();
        while (true)
        {
            var save = Position;
            var b = SkipSpace();
            if (b == '}')
            {
                Position++;
                return new PsArray([.. items], executable: true);
            }

            Position = save;
            items.Add(Next(depth + 1) ?? throw new PsError("syntaxerror"));
        }
    }

    private int SkipSpace()
    {
        while (true)
        {
            var b = Peek();
            if (IsSpace(b))
            {
                Position++;
            }
            else if (b == '%')
            {
                while (Peek() is not (-1 or '\r' or '\n'))
                {
                    Position++;
                }
            }
            else
            {
                return b;
            }
        }
    }

    private object Word(int first)
    {
        var text = new StringBuilder();
        var literal = first == '/';
        var immediate = false;
        if (literal && Peek() == '/')
        {
            Position++;
            immediate = true;
        }

        if (!literal)
        {
            text.Append((char)first);
        }

        while (Peek() is var b && b >= 0 && !IsSpace(b) && !IsDelimiter(b))
        {
            text.Append((char)b);
            Position++;
            if (text.Length > 10_000)
            {
                throw new PsError("limitcheck");
            }
        }

        // El espacio que termina el símbolo se consume: tras él empiezan los datos de una imagen.
        if (IsSpace(Peek()))
        {
            var b = Read();
            if (b == '\r' && Peek() == '\n')
            {
                Position++;
            }
        }

        var word = text.ToString();
        if (literal)
        {
            return immediate ? new ImmediateName(word) : new PsName(word, false);
        }

        return Number(word) ?? new PsName(word, true);
    }

    /// <summary>Un número entero, real o con base (<c>16#FF</c>), o <c>null</c> si no lo es.</summary>
    public static object? Number(string word)
    {
        if (word.Length == 0 || !(char.IsAsciiDigit(word[0]) || word[0] is '+' or '-' or '.'))
        {
            return null;
        }

        var hash = word.IndexOf('#', StringComparison.Ordinal);
        if (hash > 0 && int.TryParse(word.AsSpan(0, hash), NumberStyles.None, CultureInfo.InvariantCulture, out var radix) && radix is >= 2 and <= 36)
        {
            long value = 0;
            foreach (var c in word.AsSpan(hash + 1))
            {
                var digit = char.IsAsciiDigit(c) ? c - '0' : char.IsAsciiLetter(c) ? char.ToLowerInvariant(c) - 'a' + 10 : 99;
                if (digit >= radix)
                {
                    return null;
                }

                value = (value * radix + digit) & 0xFFFFFFFF;
            }

            return (int)(uint)value;
        }

        if (int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
        {
            return whole;
        }

        return double.TryParse(word, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var real)
            && !double.IsNaN(real) ? real : null;
    }

    private PsString LiteralString()
    {
        var bytes = new List<byte>();
        var depth = 1;
        while (true)
        {
            var b = Read();
            switch (b)
            {
                case -1:
                    return new PsString([.. bytes]);
                case '(':
                    depth++;
                    break;
                case ')':
                    if (--depth == 0)
                    {
                        return new PsString([.. bytes]);
                    }

                    break;
                case '\\':
                    b = Read();
                    switch (b)
                    {
                        case 'n': b = '\n'; break;
                        case 'r': b = '\r'; break;
                        case 't': b = '\t'; break;
                        case 'b': b = '\b'; break;
                        case 'f': b = '\f'; break;
                        case '\r':
                            if (Peek() == '\n')
                            {
                                Position++;
                            }

                            continue;
                        case '\n':
                            continue;
                        case >= '0' and <= '7':
                            var code = b - '0';
                            for (var i = 0; i < 2 && Peek() is >= '0' and <= '7'; i++)
                            {
                                code = code * 8 + (Read() - '0');
                            }

                            b = code & 0xFF;
                            break;
                        case -1:
                            return new PsString([.. bytes]);
                    }

                    break;
            }

            bytes.Add((byte)b);
            if (bytes.Count > 64_000_000)
            {
                throw new PsError("limitcheck");
            }
        }
    }

    private PsString HexString()
    {
        var bytes = new List<byte>();
        var high = -1;
        while (Read() is var b && b is not (-1 or '>'))
        {
            var digit = Hex(b);
            if (digit < 0)
            {
                continue;
            }

            if (high < 0)
            {
                high = digit;
            }
            else
            {
                bytes.Add((byte)(high * 16 + digit));
                high = -1;
            }
        }

        if (high >= 0)
        {
            bytes.Add((byte)(high * 16));
        }

        return new PsString([.. bytes]);
    }

    public static int Hex(int b) => b switch
    {
        >= '0' and <= '9' => b - '0',
        >= 'a' and <= 'f' => b - 'a' + 10,
        >= 'A' and <= 'F' => b - 'A' + 10,
        _ => -1,
    };

    private PsString Ascii85String()
    {
        var decoder = new Ascii85Filter(this);
        var bytes = new List<byte>();
        while (decoder.Read() is var b && b >= 0)
        {
            bytes.Add((byte)b);
        }

        return new PsString([.. bytes]);
    }
}

/// <summary>Un nombre <c>//así</c>: se sustituye por su valor al leerlo.</summary>
internal sealed class ImmediateName(string text)
{
    public string Text { get; } = text;
}
