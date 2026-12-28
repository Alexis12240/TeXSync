namespace TeXSync.Pdfium;

/// <summary>
/// Los símbolos de las letras de matemáticas de TeX que un PDF no dice cuáles son: PDFium da entonces su código en esa letra, que
/// siempre es el mismo.
/// </summary>
internal static class TeXSymbols
{
    /// <summary>
    /// Los de la letra de símbolos grandes (cmex), en el orden de sus códigos; un espacio donde no hay ninguno que interese. Los
    /// paréntesis hechos de trozos usan los de Unicode para eso.
    /// </summary>
    private const string Large =
        "()[]⌊⌋⌈⌉{}⟨⟩|‖/\\" +
        "()()[]⌊⌋⌈⌉{}⟨⟩/\\" +
        "()[]⌊⌋⌈⌉{}⟨⟩/\\/\\" +
        "⎛⎞⎡⎤⎣⎦⎢⎥⎧⎫⎩⎭⎨⎬⎪ " +
        "⎝⎠⎜⎟⟨⟩⨆⨆∮∮⨀⨀⨁⨁⨂⨂" +
        "∑∏∫⋃⋂⨄⋀⋁∑∏∫⋃⋂⨄⋀⋁" +
        "∐∐ˆˆˆ˜˜˜[]⌊⌋⌈⌉{}" +
        "√√√√            ";

    /// <summary>Los trozos de paréntesis que algunas letras ponen en la zona de uso privado, desde U+F8EB.</summary>
    private const string Pieces = "⎛⎜⎝⎡⎢⎣⎧⎨⎩⎪ ⎞⎟⎠⎤⎥⎦⎫⎬⎭";

    /// <summary>El símbolo que es ese código; <c>null</c> si vale el que da el PDF.</summary>
    /// <param name="width">Lo que avanza, respecto a su tamaño: un «(» que lo es de verdad mide menos que la llave que tiene su código.</param>
    public static string? Of(PdfFont font, uint code, double width)
    {
        if (font.IsExtension)
        {
            if ((code is '(' or ')' && Math.Abs(width - 0.8056) > 0.008) || (code is '[' or '\\' or ']' && width < 1.05))
            {
                return null;
            }

            return code is >= 0xF8EB and < 0xF8FF ? Known(Pieces[(int)(code - 0xF8EB)]) : code < Large.Length ? Known(Large[(int)code]) : null;
        }

        // Las rayas con las que TeX tacha un signo o empieza una flecha: se juntan con lo que las sigue.
        var isSymbol = font.Name.StartsWith("CMSY", StringComparison.OrdinalIgnoreCase) || font.Name.Contains("MathSymbols", StringComparison.OrdinalIgnoreCase);
        return isSymbol ? code switch { '6' => "\u0338", '7' => "↦", _ => null } : null;

        static string? Known(char symbol) => symbol == ' ' ? null : symbol.ToString();
    }
}
