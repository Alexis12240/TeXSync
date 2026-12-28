using System.Globalization;

namespace TeXSync.Model;

/// <summary>
/// Fecha de un comentario o de un cambio controlado. Word guarda la hora del reloj de quien escribe y le pone detrás una
/// <c>Z</c> que no significa UTC: un comentario de las 21:13 en Cancún es <c>21:13:00Z</c>. Tomarla por UTC lo enseñaba a
/// las 16:13, y escribir UTC de verdad le pondría a Word cinco horas de más.
/// </summary>
public static class ReviewDate
{
    /// <summary>La hora de <paramref name="when"/> en su propio huso, como la escribe Word.</summary>
    public static string Write(DateTimeOffset when) => when.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>El momento en este equipo, con la misma hora que enseña Word; <c>null</c> si no hay fecha o no se entiende.</summary>
    public static DateTimeOffset? Read(string? date) =>
        DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var written) && written.Year is > 1 and < 9999
            ? new DateTimeOffset(DateTime.SpecifyKind(written.DateTime, DateTimeKind.Unspecified))
            : null;
}
