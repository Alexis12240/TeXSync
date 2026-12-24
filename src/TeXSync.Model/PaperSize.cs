namespace TeXSync.Model;

/// <summary>Grupo de la lista de tamaños de papel.</summary>
public enum PaperGroup
{
    Common,
    SeriesA,
    SeriesB,
    Other,
    Envelope,
}

/// <summary>Un tamaño de papel con nombre, en milímetros y en vertical.</summary>
/// <param name="Latex">Nombre de la opción de LaTeX que lo pide (<c>a4paper</c>); <c>null</c> si no tiene.</param>
public sealed record PaperSize(string Name, double Width, double Height, PaperGroup Group, string? Latex = null)
{
    /// <summary>El lado más largo que admite una página de Word: 22 in.</summary>
    public const double LongestInWord = 558.8;

    /// <summary>
    /// Los tamaños de Word (los de sus impresoras incluidos), los de imprenta habituales y los que tienen nombre en LaTeX.
    /// </summary>
    public static IReadOnlyList<PaperSize> All { get; } =
    [
        new("Carta", 215.9, 279.4, PaperGroup.Common, "letterpaper"),
        new("Oficio", 215.9, 355.6, PaperGroup.Common, "legalpaper"),
        new("Oficio (México)", 215.9, 340, PaperGroup.Common),
        new("A4", 210, 297, PaperGroup.Common, "a4paper"),
        new("A5", 148, 210, PaperGroup.Common, "a5paper"),
        new("Media carta", 139.7, 215.9, PaperGroup.Common, "statementpaper"),
        new("Ejecutivo", 184.15, 266.7, PaperGroup.Common, "executivepaper"),
        new("Tabloide", 279.4, 431.8, PaperGroup.Common, "ansibpaper"),
        new("Libro 17 × 24 cm", 170, 240, PaperGroup.Common),

        new("A0", 841, 1189, PaperGroup.SeriesA, "a0paper"),
        new("A1", 594, 841, PaperGroup.SeriesA, "a1paper"),
        new("A2", 420, 594, PaperGroup.SeriesA, "a2paper"),
        new("A3", 297, 420, PaperGroup.SeriesA, "a3paper"),
        new("A6", 105, 148, PaperGroup.SeriesA, "a6paper"),

        new("B0 (ISO)", 1000, 1414, PaperGroup.SeriesB, "b0paper"),
        new("B1 (ISO)", 707, 1000, PaperGroup.SeriesB, "b1paper"),
        new("B2 (ISO)", 500, 707, PaperGroup.SeriesB, "b2paper"),
        new("B3 (ISO)", 353, 500, PaperGroup.SeriesB, "b3paper"),
        new("B4 (ISO)", 250, 353, PaperGroup.SeriesB, "b4paper"),
        new("B5 (ISO)", 176, 250, PaperGroup.SeriesB, "b5paper"),
        new("B6 (ISO)", 125, 176, PaperGroup.SeriesB, "b6paper"),
        new("B0 (JIS)", 1030, 1456, PaperGroup.SeriesB, "b0j"),
        new("B1 (JIS)", 728, 1030, PaperGroup.SeriesB, "b1j"),
        new("B2 (JIS)", 515, 728, PaperGroup.SeriesB, "b2j"),
        new("B3 (JIS)", 364, 515, PaperGroup.SeriesB, "b3j"),
        new("B4 (JIS)", 257, 364, PaperGroup.SeriesB, "b4j"),
        new("B5 (JIS)", 182, 257, PaperGroup.SeriesB, "b5j"),
        new("B6 (JIS)", 128, 182, PaperGroup.SeriesB, "b6j"),

        new("Folio", 215.9, 330.2, PaperGroup.Other),
        new("Cuarto", 215, 275, PaperGroup.Other),
        new("10 × 14 in", 254, 355.6, PaperGroup.Other),
        new("ANSI C", 431.8, 558.8, PaperGroup.Other, "ansicpaper"),
        new("ANSI D", 558.8, 863.6, PaperGroup.Other, "ansidpaper"),
        new("ANSI E", 863.6, 1117.6, PaperGroup.Other, "ansiepaper"),
        new("Súper A3", 329, 483, PaperGroup.Other),
        new("16K", 184, 260, PaperGroup.Other),
        new("32K", 130, 184, PaperGroup.Other),
        new("Postal japonesa", 100, 148, PaperGroup.Other),
        new("Ficha 3 × 5 in", 76.2, 127, PaperGroup.Other),
        new("Ficha 4 × 6 in", 101.6, 152.4, PaperGroup.Other),
        new("Ficha 5 × 8 in", 127, 203.2, PaperGroup.Other),

        new("Sobre n.º 9", 98.4, 225.4, PaperGroup.Envelope),
        new("Sobre n.º 10", 104.8, 241.3, PaperGroup.Envelope),
        new("Sobre n.º 11", 114.3, 263.5, PaperGroup.Envelope),
        new("Sobre n.º 12", 120.7, 279.4, PaperGroup.Envelope),
        new("Sobre n.º 14", 127, 292.1, PaperGroup.Envelope),
        new("Sobre 6 3/4", 92.1, 165.1, PaperGroup.Envelope),
        new("Sobre Monarca", 98.4, 190.5, PaperGroup.Envelope),
        new("Sobre DL", 110, 220, PaperGroup.Envelope),
        new("Sobre Italia", 110, 230, PaperGroup.Envelope),
        new("Sobre C3", 324, 458, PaperGroup.Envelope, "c3paper"),
        new("Sobre C4", 229, 324, PaperGroup.Envelope, "c4paper"),
        new("Sobre C5", 162, 229, PaperGroup.Envelope, "c5paper"),
        new("Sobre C6", 114, 162, PaperGroup.Envelope, "c6paper"),
        new("Sobre C65", 114, 229, PaperGroup.Envelope),
    ];

    /// <summary>Los que caben en una página de Word, que son los que se ofrecen.</summary>
    public static IEnumerable<PaperSize> Offered => All.Where(p => p.Height <= LongestInWord);

    /// <summary>El tamaño con nombre de una página, en cualquier orientación; <c>null</c> si es personalizado.</summary>
    public static PaperSize? Of(PageSetup page)
    {
        var (width, height) = (page.Width.Inches * 25.4, page.Height.Inches * 25.4);
        var (shortSide, longSide) = (Math.Min(width, height), Math.Max(width, height));
        return All.FirstOrDefault(p => Math.Abs(p.Width - shortSide) < 0.5 && Math.Abs(p.Height - longSide) < 0.5);
    }

    /// <summary>El tamaño que pide una opción de LaTeX: <c>a4paper</c>, o <c>a4</c> como en KOMA-Script.</summary>
    public static PaperSize? OfLatex(string option) => All.FirstOrDefault(p => p.Latex is { } name && (name == option || name == option + "paper"));
}
