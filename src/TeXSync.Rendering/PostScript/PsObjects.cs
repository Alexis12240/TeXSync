using System.Globalization;
using System.Text;

namespace TeXSync.Rendering.PostScript;

/// <summary>Un error de PostScript (<c>undefined</c>, <c>typecheck</c>...): lo atrapa <c>stopped</c> o detiene el dibujo.</summary>
internal sealed class PsError : Exception
{
    public PsError(string name) : base(name) => Kind = name;

    public PsError()
    {
        Kind = "unknownerror";
    }

    public PsError(string message, Exception inner) : base(message, inner) => Kind = message;

    public string Kind { get; }
}

/// <summary>Lo lanza <c>exit</c> para salir del bucle que lo contiene.</summary>
internal sealed class PsExit : Exception
{
    public PsExit() : base("exit")
    {
    }

    public PsExit(string message) : base(message)
    {
    }

    public PsExit(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>Un nombre: literal (<c>/moveto</c>) o ejecutable (<c>moveto</c>). Dos nombres con el mismo texto son la misma clave.</summary>
internal sealed class PsName : IEquatable<PsName>
{
    public PsName(string text, bool executable)
    {
        Text = text;
        Executable = executable;
    }

    public string Text { get; }

    public bool Executable { get; }

    public PsName Literal => Executable ? new PsName(Text, false) : this;

    public bool Equals(PsName? other) => other is not null && other.Text == Text;

    public override bool Equals(object? obj) => obj is PsName other && Equals(other);

    public override int GetHashCode() => Text.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => Text;
}

/// <summary>Una cadena: bytes que se pueden cambiar y compartir con sus trozos (<c>getinterval</c>).</summary>
internal sealed class PsString
{
    public PsString(byte[] buffer, int start, int length, bool executable = false)
    {
        Buffer = buffer;
        Start = start;
        Length = length;
        Executable = executable;
    }

    public PsString(byte[] bytes) : this(bytes, 0, bytes.Length)
    {
    }

    public byte[] Buffer { get; }

    public int Start { get; }

    public int Length { get; }

    public bool Executable { get; init; }

    public Span<byte> Span => Buffer.AsSpan(Start, Length);

    public string Text => Encoding.Latin1.GetString(Span);

    public static PsString Of(string text) => new(Encoding.Latin1.GetBytes(text));
}

/// <summary>Una matriz; ejecutable, es un procedimiento (<c>{ ... }</c>). Comparte sus elementos con sus trozos.</summary>
internal sealed class PsArray
{
    public PsArray(object[] items, int start, int length, bool executable = false)
    {
        Items = items;
        Start = start;
        Length = length;
        Executable = executable;
    }

    public PsArray(object[] items, bool executable = false) : this(items, 0, items.Length, executable)
    {
    }

    public object[] Items { get; }

    public int Start { get; }

    public int Length { get; }

    public bool Executable { get; init; }

    public object this[int index]
    {
        get => (uint)index < (uint)Length ? Items[Start + index] : throw new PsError("rangecheck");
        set => Items[(uint)index < (uint)Length ? Start + index : throw new PsError("rangecheck")] = value;
    }

    public IEnumerable<object> All()
    {
        for (var i = 0; i < Length; i++)
        {
            yield return Items[Start + i];
        }
    }
}

/// <summary>Un diccionario. Las cadenas se guardan como nombres y los reales enteros como enteros, como en PostScript.</summary>
internal sealed class PsDict
{
    private readonly Dictionary<object, object> _entries = [];

    public PsDict(int capacity = 0) => Capacity = capacity;

    public int Capacity { get; }

    public int Count => _entries.Count;

    public IEnumerable<KeyValuePair<object, object>> Entries => _entries;

    public static object Key(object key) => key switch
    {
        PsString s => new PsName(s.Text, false),
        PsName n => n.Executable ? n.Literal : n,
        double d when d == Math.Floor(d) && Math.Abs(d) < int.MaxValue => (int)d,
        _ => key,
    };

    public bool TryGet(object key, out object value) => _entries.TryGetValue(Key(key), out value!);

    public object? Find(string name) => _entries.GetValueOrDefault(new PsName(name, false));

    public void Put(object key, object value)
    {
        if (_entries.Count > 1_000_000)
        {
            throw new PsError("dictfull");
        }

        _entries[Key(key)] = value;
    }

    public void Put(string name, object value) => Put(new PsName(name, false), value);

    public bool Remove(object key) => _entries.Remove(Key(key));

    public bool Contains(object key) => _entries.ContainsKey(Key(key));
}

/// <summary>Un operador de la máquina.</summary>
internal sealed class PsOperator(string name, Action<PsMachine> run)
{
    public string Name { get; } = name;

    public Action<PsMachine> Run { get; } = run;

    public override string ToString() => "--" + Name + "--";
}

internal sealed class PsMark
{
    public static readonly PsMark Instance = new();

    private PsMark()
    {
    }
}

internal sealed class PsNull
{
    public static readonly PsNull Instance = new();

    private PsNull()
    {
    }
}

/// <summary>Lo que devuelve <c>save</c>: el estado gráfico de ese momento.</summary>
internal sealed class PsSave(int depth)
{
    public int Depth { get; } = depth;
}

/// <summary>La identidad de una fuente definida (<c>/FID</c>).</summary>
internal sealed class PsFontId
{
}

/// <summary>Un archivo del que se lee: el propio programa (<c>currentfile</c>) o un filtro sobre él.</summary>
internal abstract class PsFile
{
    public bool Executable { get; init; }

    /// <summary>El siguiente byte, o -1 al final.</summary>
    public abstract int Read();

    public virtual void Close()
    {
    }

    public int Read(Span<byte> into)
    {
        var count = 0;
        for (; count < into.Length; count++)
        {
            var b = Read();
            if (b < 0)
            {
                break;
            }

            into[count] = (byte)b;
        }

        return count;
    }
}

internal static class PsFormat
{
    public static string Number(double value) =>
        value == Math.Floor(value) && Math.Abs(value) < 1e15 ? value.ToString("0.0", CultureInfo.InvariantCulture) : value.ToString("R", CultureInfo.InvariantCulture);
}
