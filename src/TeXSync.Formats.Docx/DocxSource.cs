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

    /// <summary>Estilos del archivo original: los que el documento cambió o creó se escriben en <c>styles.xml</c>.</summary>
    public TeXSync.Model.StyleSheet? Styles { get; set; }

    /// <summary>Listas del archivo original: las demás del documento son nuevas y se añaden a <c>numbering.xml</c>.</summary>
    public System.Collections.Immutable.ImmutableDictionary<int, TeXSync.Model.ListDefinition> Lists { get; set; } =
        System.Collections.Immutable.ImmutableDictionary<int, TeXSync.Model.ListDefinition>.Empty;

    /// <summary>Contenido original de la parte (<c>document.xml</c>, o el encabezado o pie).</summary>
    public required string Xml { get; init; }

    /// <summary>El archivo no se podía leer como estaba y <see cref="Xml"/> está reparado: se escribe aunque no se edite nada.</summary>
    public bool Recovered { get; set; }

    /// <summary>Prefijo del espacio de nombres de WordprocessingML (casi siempre <c>w</c>).</summary>
    public required string W { get; init; }

    /// <summary>Declaraciones xmlns del elemento raíz y las que solo están más adentro, para interpretar fragmentos sueltos.</summary>
    public required string RootNamespaces { get; init; }

    /// <summary>Todo lo anterior al primer bloque del cuerpo.</summary>
    public required Range Head { get; init; }

    /// <summary>Todo lo posterior al último bloque: <c>w:sectPr</c> final y cierres.</summary>
    public Range Tail { get; set; }

    /// <summary>Clave del fragmento del <c>w:sectPr</c> final (dentro de la cola), si existe.</summary>
    public int? PageKey { get; set; }

    /// <summary>Comienzo original de la última sección, para saber si hay que reescribir su <c>w:type</c>.</summary>
    public TeXSync.Model.SectionStart LastStart { get; set; }

    /// <summary>Huella de los encabezados y pies de la última sección al importar (<see cref="TeXSync.Model.HeaderSet.Fingerprint"/>).</summary>
    public ulong LastHeaders { get; set; } = TeXSync.Model.HeaderSet.Empty.Fingerprint;

    public List<Fragment> Fragments { get; } = [];

    /// <summary>Parte de cada encabezado o pie leído, por la relación con que lo cita su sección. Los ilegibles no están.</summary>
    public Dictionary<string, string> StoryParts { get; } = new(StringComparer.Ordinal);

    /// <summary>División con guiones de <c>settings.xml</c> al importar: si cambia, se reescribe esa parte.</summary>
    public TeXSync.Model.Hyphenation Hyphenation { get; set; } = TeXSync.Model.Hyphenation.Off;

    /// <summary>Pares e impares diferentes al importar: si cambia, se reescribe <c>settings.xml</c>.</summary>
    public bool EvenAndOddHeaders { get; set; }

    /// <summary>Márgenes simétricos y encuadernación al importar: si cambian, se reescribe <c>settings.xml</c>.</summary>
    public TeXSync.Model.PageBinding Binding { get; set; }

    /// <summary>Control de cambios al importar (<c>w:trackRevisions</c>): si cambia, se reescribe <c>settings.xml</c>.</summary>
    public bool TrackRevisions { get; set; }

    /// <summary>Las fuentes al importar (las de Referencias › Administrar fuentes) y la parte que las tiene; si cambian, se reescribe.</summary>
    public System.Collections.Immutable.ImmutableArray<TeXSync.Model.Work> Works { get; set; } = [];

    public TeXSync.Model.CitationStyle CitationStyle { get; set; }

    public string? SourcesPart { get; set; }

    /// <summary>Claves de los bloques del cuerpo (o del encabezado o pie) en su orden original.</summary>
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
/// Fragmento original de un nodo. <see cref="Whole"/> incluye lo previo al elemento desde el hermano anterior
/// (espacios y marcas sin texto, como marcadores); los demás rangos describen sus partes para reconstruirlo
/// cuando cambia solo una de ellas.
/// </summary>
/// <param name="Whole">Desde el final del hermano anterior hasta el final del elemento.</param>
/// <param name="Open">Etiqueta de apertura con sus atributos (rsid, paraId...).</param>
/// <param name="Header">Tras la apertura, hasta el final de sus propiedades (pPr, rPr, tblPr+tblGrid, trPr, tcPr).</param>
/// <param name="Close">Lo que sigue al último hijo modelado hasta el final del elemento.</param>
internal sealed record Fragment(Range Whole, Range Open, Range Header, Range Close)
{
    /// <summary>Elemento de propiedades original (<c>w:pPr</c>, <c>w:rPr</c>, <c>w:tblPr</c>, <c>w:tcPr</c>, <c>w:sectPr</c>).</summary>
    public Range? Properties { get; init; }

    /// <summary>Segunda parte interpretada: <c>w:tblGrid</c> de una tabla o <c>w:drawing</c> de una imagen.</summary>
    public Range? Inner { get; init; }

    /// <summary>Valores modelados al importar, para saber qué propiedades editar (y dejar el resto intacto).</summary>
    public object? Snapshot { get; init; }

    /// <summary>Espacios de nombres en ámbito del elemento interpretado, para leerlo o editarlo suelto.</summary>
    public Namespaces? Scope { get; init; }

    /// <summary>Fragmento de un elemento sin partes internas (vacío o conservado entero).</summary>
    public static Fragment Atomic(int previousEnd, int start, int end) => new(previousEnd..end, start..end, end..end, end..end);
}

/// <summary>
/// Instantánea de una forma (<see cref="TeXSync.Model.Shape.Source"/>): su <c>wps:wsp</c> original, con sus
/// espacios de nombres, la de los párrafos de su cuadro de texto (si tiene) y las huellas de ese texto, de su relleno y de
/// su contorno al importar.
/// </summary>
internal sealed record ShapeSource(string Xml, DocxSource? Story, ulong Text, ulong Fill = 0, ulong Line = 0);

/// <summary>Propiedades modeladas de un párrafo al importarlo.</summary>
internal sealed record ParagraphSnapshot(string? StyleId, TeXSync.Model.ParagraphAlignment? Alignment, TeXSync.Model.ParagraphFormat Format, TeXSync.Model.ListItem? List, TeXSync.Model.Wrapper? Mark = null)
{
    public static ParagraphSnapshot Empty { get; } = new(null, null, TeXSync.Model.ParagraphFormat.None, null);

    /// <summary>Cambio de formato de párrafo controlado (<c>w:pPrChange</c>).</summary>
    public TeXSync.Model.ParagraphRevision? Change { get; init; }
}

/// <summary>Formato de un fragmento de texto al importarlo, cuando lleva un cambio de formato controlado (<c>w:rPrChange</c>).</summary>
internal sealed record RunSnapshot(TeXSync.Model.RunFormat Format, TeXSync.Model.FormatRevision Change);

/// <summary>Propiedades modeladas de una tabla al importarla.</summary>
internal sealed record TableSnapshot(string? StyleId, System.Collections.Immutable.ImmutableArray<TeXSync.Model.Length> Grid, TeXSync.Model.BorderSet Borders);

/// <summary>Propiedades modeladas de una celda al importarla.</summary>
internal sealed record CellSnapshot(int GridSpan, TeXSync.Model.VerticalMerge Merge, TeXSync.Model.BorderSet Borders, TeXSync.Model.CellAlignment VerticalAlignment = TeXSync.Model.CellAlignment.Top, string? Shading = null);
