namespace TeXSync.Model;

/// <summary>
/// Qué es un documento. Lo dice su formato o su clase al abrirlo o crearlo (ADR-0033), nunca su página: cambiar el tamaño,
/// la orientación o los márgenes no lo cambia. Solo cambia al convertirlo.
/// </summary>
public enum DocumentKind
{
    /// <summary>Texto que fluye de página en página: Word y las clases <c>article</c>, <c>report</c> y <c>book</c> de LaTeX.</summary>
    Article,

    /// <summary>Diapositivas: PowerPoint y la clase <c>beamer</c> de LaTeX.</summary>
    Presentation,
}
