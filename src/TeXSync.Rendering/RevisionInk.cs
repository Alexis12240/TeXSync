using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace TeXSync.Rendering;

/// <summary>
/// Color de los cambios de cada autor. El primero del documento lleva el verde y el rojo de siempre; los demás, uno propio para lo que
/// insertan y lo que borran, como en Word. No hay azules: se confundirían con los vínculos, que también van subrayados.
/// </summary>
internal static class RevisionInk
{
    private static readonly IBrush[] Others = [.. new uint[] { 0xFF7E22CE, 0xFFB45309, 0xFF0E7490, 0xFFBE185D, 0xFF4D7C0F, 0xFF7C4A2D, 0xFF4B5563 }.Select(c => new ImmutableSolidColorBrush(c))];

    /// <param name="author">Su turno, desde 1.</param>
    public static IBrush Of(string author) => Others[(int.Parse(author, CultureInfo.InvariantCulture) - 1) % Others.Length];
}
