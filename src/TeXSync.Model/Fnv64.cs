namespace TeXSync.Model;

/// <summary>Hash FNV-1a de 64 bits, estable entre ejecuciones y plataformas.</summary>
internal readonly record struct Fnv64(ulong Value = Fnv64.Offset)
{
    private const ulong Offset = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    public Fnv64() : this(Offset)
    {
    }

    public Fnv64 Add(string? text)
    {
        var value = Value;
        if (text is null)
        {
            return new Fnv64((value ^ 0xFF) * Prime);
        }

        foreach (var c in text)
        {
            value = (value ^ (byte)c) * Prime;
            value = (value ^ (byte)(c >> 8)) * Prime;
        }

        // Separador para que ("ab", "c") y ("a", "bc") no coincidan.
        return new Fnv64((value ^ 0xFE) * Prime);
    }

    public Fnv64 Add(bool flag) => new((Value ^ (flag ? 1UL : 2UL)) * Prime);

    public Fnv64 Add(ulong number)
    {
        var value = Value;
        for (var i = 0; i < 8; i++)
        {
            value = (value ^ ((number >> (i * 8)) & 0xFF)) * Prime;
        }

        return new Fnv64(value);
    }
}
