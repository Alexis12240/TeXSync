namespace TeXSync.Model;

/// <summary>
/// Ecuación dentro de un párrafo, guardada en LaTeX: la representación común de todos los formatos
/// (ADR-0024). Para el cursor es un objeto, como una imagen, así que no tiene texto plano.
/// </summary>
/// <param name="Latex">Fórmula en LaTeX, sin delimitadores (<c>\frac{a}{b}</c>, no <c>$\frac{a}{b}$</c>).</param>
/// <param name="Display">
/// Verdadero si es una ecuación de bloque (<c>\[ … \]</c> en LaTeX, <c>m:oMathPara</c> en Word): ocupa su propia
/// línea, centrada, con fracciones y límites a tamaño completo.
/// </param>
public sealed record Equation(string Latex, bool Display = false) : Inline
{
    public override string PlainText => string.Empty;

    protected override ulong ContentFingerprint => new Fnv64().Add("eq").Add(Latex).Add(Display).Value;
}
