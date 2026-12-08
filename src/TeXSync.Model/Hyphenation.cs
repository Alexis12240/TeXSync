namespace TeXSync.Model;

/// <summary>
/// División automática de palabras con guiones al final de línea, un ajuste de todo el documento
/// (<c>w:autoHyphenation</c> y compañía en <c>settings.xml</c>). Un párrafo puede excluirse con
/// <see cref="ParagraphStyle.SuppressHyphenation"/>.
/// </summary>
public sealed record Hyphenation
{
    public static Hyphenation Off { get; } = new();

    /// <summary>Dividir las palabras automáticamente.</summary>
    public bool Automatic { get; init; }

    /// <summary>
    /// Zona de división: si el hueco que dejaría la línea sin dividir la palabra siguiente es menor, no se divide.
    /// Cuanto más pequeña, más guiones. Word usa 0,25 pulgadas.
    /// </summary>
    public Length Zone { get; init; } = Length.FromInches(0.25);

    /// <summary>Máximo de líneas seguidas que acaban en guion; 0 = sin límite.</summary>
    public int ConsecutiveLimit { get; init; }

    /// <summary>Dividir también las palabras en mayúsculas.</summary>
    public bool Capitals { get; init; } = true;
}
