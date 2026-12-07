namespace TeXSync.Formats.Docx;

/// <summary>
/// Instantánea de un .docx importado. Guarda el paquete original comprimido y el texto de
/// <c>word/document.xml</c>; cada nodo del modelo apunta a su fragmento original por rangos de caracteres,
/// sin copiar texto. Así lo que no se edita se reescribe byte a byte.
/// </summary>
internal sealed class DocxSource
{
    public required byte[] Package { get; init; }

    public required string DocumentPartName { get; init; }

    /// <summary>Contenido original de <c>document.xml</c>.</summary>
    public required string Xml { get; init; }

    /// <summary>Prefijo del espacio de nombres de WordprocessingML (casi siempre <c>w</c>).</summary>
    public required string W { get; init; }

    /// <summary>Declaraciones xmlns del elemento raíz, para interpretar fragmentos sueltos.</summary>
    public required string RootNamespaces { get; init; }

    /// <summary>Todo lo anterior al primer bloque del cuerpo.</summary>
    public required Range Head { get; init; }

    /// <summary>Todo lo posterior al último bloque: <c>w:sectPr</c> final y cierres.</summary>
    public required Range Tail { get; init; }

    public List<Fragment> Fragments { get; } = [];

    /// <summary>Claves de los bloques del cuerpo en su orden original.</summary>
    public List<int> BlockKeys { get; } = [];

    /// <summary>Verdadero si el archivo original empezaba con BOM UTF-8.</summary>
    public required bool HadBom { get; init; }

    public ReadOnlySpan<char> Slice(Range range) => Xml.AsSpan()[range];

    public int Add(Fragment fragment)
    {
        Fragments.Add(fragment);
        return Fragments.Count - 1;
    }
}

/// <summary>
/// Fragmento original de un nodo. <see cref="Whole"/> incluye el espacio previo al elemento;
/// los demás rangos describen sus partes para reconstruirlo cuando cambia solo una de ellas.
/// </summary>
/// <param name="Whole">Desde el final del hermano anterior hasta el final del elemento.</param>
/// <param name="Open">Etiqueta de apertura con sus atributos (rsid, paraId...).</param>
/// <param name="Properties">Propiedades originales (<c>w:pPr</c> o <c>w:rPr</c>), si existen.</param>
/// <param name="Close">Lo que sigue al último hijo hasta el final del elemento.</param>
/// <param name="StyleId">Estilo de párrafo original, para saber si <c>w:pPr</c> sigue valiendo.</param>
/// <param name="Format">Formato directo original de un fragmento de texto.</param>
internal sealed record Fragment(
    Range Whole,
    Range Open,
    Range? Properties,
    Range Close,
    string? StyleId = null,
    TeXSync.Model.RunFormat Format = default);
