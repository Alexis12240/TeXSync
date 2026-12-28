namespace TeXSync.Formats.Pdf;

/// <summary>
/// Los tipos de letra de este equipo: los de Windows, los de Office y los que lleva TeXSync. Los da quien dibuja; así un PDF se abre
/// con su letra si está instalada, y con la que más se parece si no.
/// </summary>
/// <param name="Families">Sus nombres, como los pide un documento.</param>
/// <param name="Measure">Las medidas de uno; <c>null</c> si no se puede leer.</param>
public sealed record PdfFonts(IReadOnlyCollection<string> Families, Func<string, bool, bool, PdfFontMeasure?> Measure)
{
    /// <summary>Lo que mide de alto una fórmula en su propio renglón, en veces su letra; <c>null</c> si no se sabe.</summary>
    public Func<string, double?>? FormulaHeight { get; init; }
}

/// <summary>Lo que miden las letras de un tipo, respecto a su tamaño.</summary>
/// <param name="Above">Lo que un renglón sencillo sube de su línea base, como en Word.</param>
/// <param name="Below">Lo que baja.</param>
/// <param name="Advance">El ancho de una letra; <c>null</c> si no la tiene.</param>
public sealed record PdfFontMeasure(double Above, double Below, Func<string, double?> Advance);
