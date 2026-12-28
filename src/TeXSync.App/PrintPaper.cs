namespace TeXSync.App;

/// <summary>
/// Cómo cae una página en el papel de la impresora: qué papel se le pide y dónde y a qué tamaño se dibuja. Solo son cuentas;
/// hablar con la impresora es de <see cref="WindowsPrinter"/>.
/// </summary>
internal static class PrintPaper
{
    /// <summary>Lo que se le pide a la impresora: uno de sus papeles o, si no tiene ese tamaño, uno a medida (<paramref name="Id"/> <c>null</c>).</summary>
    /// <param name="Width">Ancho con el papel de pie, en décimas de milímetro.</param>
    /// <param name="Landscape">Impresión horizontal.</param>
    public readonly record struct Request(short? Id, short Width, short Length, bool Landscape);

    /// <summary>Dónde se dibuja la página, en puntos de la impresora desde el borde de lo que puede imprimir.</summary>
    /// <param name="Turned">Girada un cuarto de vuelta: la impresora no aceptó la orientación.</param>
    public readonly record struct Place(int X, int Y, int Width, int Height, bool Turned);

    /// <summary>Dos papeles son el mismo si se llevan menos de 2 mm: cada controlador redondea a su manera.</summary>
    private const int Tolerance = 20;

    /// <summary>El papel para una página, medida en puntos (1/72 in).</summary>
    /// <param name="papers">Los de la impresora, con su medida en décimas de milímetro.</param>
    public static Request Choose(double width, double height, IEnumerable<(short Id, int Width, int Length)> papers)
    {
        var (across, down) = (Tenths(width), Tenths(height));
        var landscape = across > down;
        var (shorter, longer) = landscape ? (down, across) : (across, down);
        var same = papers.Select(p => (p.Id, Off: Math.Max(Math.Abs(p.Width - shorter), Math.Abs(p.Length - longer))))
            .Where(p => p.Off <= Tolerance).OrderBy(p => p.Off).Select(p => (short?)p.Id).FirstOrDefault();
        return new Request(same, (short)Math.Min(shorter, short.MaxValue), (short)Math.Min(longer, short.MaxValue), landscape);
    }

    /// <summary>
    /// La página a su tamaño real sobre el papel que de verdad puso la impresora. Si el papel es otro, centrada y, solo si no
    /// cabe, reducida.
    /// </summary>
    /// <param name="width">Ancho de la página, en puntos (1/72 in).</param>
    /// <param name="dpi">Puntos por pulgada de la impresora.</param>
    /// <param name="paper">El papel entero, en puntos de la impresora.</param>
    /// <param name="margin">Lo que la impresora no alcanza por la izquierda y por arriba.</param>
    public static Place Fit(double width, double height, (int X, int Y) dpi, (int Width, int Height) paper, (int X, int Y) margin)
    {
        var turned = width != height && paper.Width != paper.Height && width > height != paper.Width > paper.Height;
        (width, height) = turned ? (height, width) : (width, height);
        var (across, down) = (width / 72 * dpi.X, height / 72 * dpi.Y);

        // Unos puntos de más son redondeo del papel, no una página mayor: reducirla la dejaría al 99 %.
        var scale = Math.Min(Math.Min((paper.Width + (dpi.X * Slack)) / across, (paper.Height + (dpi.Y * Slack)) / down), 1);
        (across, down) = (across * scale, down * scale);
        return new Place(
            (int)Math.Round(Middle(paper.Width - across, dpi.X)) - margin.X,
            (int)Math.Round(Middle(paper.Height - down, dpi.Y)) - margin.Y,
            (int)Math.Round(across),
            (int)Math.Round(down),
            turned);

        static double Middle(double space, int perInch) => Math.Abs(space) <= perInch * Slack ? 0 : space / 2;
    }

    /// <summary>2 mm, en pulgadas.</summary>
    private const double Slack = Tolerance / 254.0;

    private static int Tenths(double points) => (int)Math.Round(points / 72 * 254);
}
