using System.Globalization;

namespace TeXSync.Model;

/// <summary>
/// Lo que quien escribe ve como una letra puede ser varios caracteres: un emoji son dos o más, y una tilde puede ir aparte. El
/// cursor no se detiene en medio, y borrar medio emoji dejaría un texto que no se puede guardar.
/// </summary>
public static class TextElements
{
    /// <summary>Dónde acaba la letra que empieza en <paramref name="offset"/>.</summary>
    public static int After(string text, int offset)
    {
        ArgumentNullException.ThrowIfNull(text);
        return offset >= text.Length ? text.Length : offset + StringInfo.GetNextTextElementLength(text, offset);
    }

    /// <summary>Dónde empieza la letra que acaba en <paramref name="offset"/> o lo contiene.</summary>
    public static int Before(string text, int offset)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = 0;
        for (var next = After(text, 0); next < offset; next = After(text, next))
        {
            start = next;
        }

        return start;
    }

    /// <summary>Hasta dónde borra Retroceso: un emoji entero, pero de una letra con su tilde aparte, solo la tilde, como en Word.</summary>
    public static int Erased(string text, int offset)
    {
        var start = Before(text, offset);
        return text.AsSpan(start, offset - start).IndexOfAnyInRange('\ud800', '\udfff') >= 0 ? start : offset - 1;
    }
}
