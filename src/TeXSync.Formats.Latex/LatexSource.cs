using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Instantánea de un <c>.tex</c> importado: el texto original y, para cada nodo del modelo, el rango de donde salió.
/// Lo que hay entre dos nodos (órdenes, comentarios, espacios) es su separación y se copia tal cual al guardar, así
/// que todo el archivo queda cubierto sin duplicar texto.
/// </summary>
internal sealed class LatexSource
{
    /// <summary>Texto completo del archivo, con el de los que trae en su sitio (<see cref="LatexIncludes"/>).</summary>
    public required string Text { get; init; }

    public required Encoding Encoding { get; init; }

    /// <summary>Carpeta del archivo, para resolver imágenes; <c>null</c> si no se abrió desde el disco.</summary>
    public string? Directory { get; init; }

    /// <summary>Ruta del archivo; <c>null</c> si no se abrió desde el disco.</summary>
    public string? Path { get; set; }

    /// <summary>
    /// Órdenes que forman las secciones (página, encabezados, numeración, columnas): si las secciones cambian, se quitan
    /// y se escriben las nuevas.
    /// </summary>
    public List<Range> SectionCommands { get; } = [];

    /// <summary>El estilo de página del archivo que da cada juego de encabezados y pies: los normales y pares, o los de primera página.</summary>
    public Dictionary<(HeaderFooter? Header, HeaderFooter? Footer, HeaderFooter? EvenHeader, HeaderFooter? EvenFooter), string> PageStyles { get; } = [];

    /// <summary>Archivos que trae con <c>\input</c>, por el número de su marca.</summary>
    public List<LatexInclude> Includes { get; init; } = [];

    /// <summary>Imágenes y fuentes que el texto cita y aún no están en el disco, por su ruta: se escriben al guardar.</summary>
    public Dictionary<string, ReadOnlyMemory<byte>> Loose { get; init; } = [];

    /// <summary>Fin de línea del archivo, para que lo nuevo use el mismo.</summary>
    public required string NewLine { get; init; }

    /// <summary>Fragmentos por clave de <see cref="Origin"/>: bloque, elemento en línea, fila, celda o ámbito.</summary>
    public List<object> Fragments { get; } = [];

    /// <summary>El cuerpo: lo que hay entre <c>\begin{document}</c> y <c>\end{document}</c>, o todo si es un fragmento.</summary>
    public Story Body { get; set; } = new();

    /// <summary>Los aspectos con nombre (<c>\estiloobjeto</c>) de una presentación con sus objetos en su sitio: el nombre de cada lista de opciones.</summary>
    public Dictionary<string, string> ObjectStyles { get; } = new(StringComparer.Ordinal);

    /// <summary>Presentación con sus objetos en su sitio: cada bloque del cuerpo es una diapositiva entera (<see cref="SlideObjectsReader"/>).</summary>
    public bool IsPlaced { get; set; }

    /// <summary>Documento tal como se importó, para saber si cambiaron la página o los encabezados.</summary>
    public Document? Original { get; set; }

    /// <summary>Ruta escrita en el <c>.tex</c> de cada imagen del archivo, por identificador de recurso.</summary>
    public Dictionary<string, string> Images { get; } = new(StringComparer.Ordinal);

    /// <summary>Los dibujos del documento que aún no ha hecho LaTeX.</summary>
    public List<PendingDrawing> PendingDrawings { get; } = [];

    /// <summary>La orden que cambia a cada fuente que el archivo sabe usar.</summary>
    public Dictionary<string, string> FontCommands { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Órdenes de título por nivel: en <c>book</c> y <c>report</c> el primero es <c>\chapter</c>.</summary>
    public string[] HeadingCommands { get; set; } = LatexCommands.Headings;

    /// <summary>El <c>.bib</c> del documento, con su ruta relativa y su texto al abrirlo; si hay varios, el primero.</summary>
    public string? BibPath { get; set; }

    public string? BibText { get; set; }

    /// <summary>El documento pide su bibliografía a BibTeX (<c>\bibliography</c> o <c>\addbibresource</c>).</summary>
    public bool HasBibliographyFiles { get; set; }

    /// <summary>Cuántos <c>.bib</c> usa: con más de uno, los cambios en las fuentes no se guardan.</summary>
    public int BibFiles { get; set; }

    /// <summary>Sin <c>\begin{document}</c>: es un trozo que otro archivo incluye y no tiene preámbulo.</summary>
    public bool IsFragment { get; set; }

    /// <summary>El archivo va a dos caras: por su clase o por <c>geometry</c>.</summary>
    public bool TwoSided { get; set; }

    /// <summary>El archivo pide la hoja girada (<c>landscape</c>), y <c>geometry</c> gira también el tamaño que se le dé.</summary>
    public bool Landscape { get; set; }

    public T? Find<T>(Node node)
        where T : class =>
        node.Origin is { } origin && origin.Key >= 0 && origin.Key < Fragments.Count ? Fragments[origin.Key] as T : null;

    public T Register<T>(T node, object fragment)
        where T : Node
    {
        Fragments.Add(fragment);
        return (T)((Node)node with { Origin = new Origin(Fragments.Count - 1, node.Fingerprint) });
    }
}

/// <summary>Secuencia de bloques en un rango del archivo: el cuerpo o una celda.</summary>
internal sealed class Story
{
    public int Start { get; set; }

    public int End { get; set; }

    public List<SourceBlock> Blocks { get; } = [];
}

/// <summary>
/// Ámbito que abarca contenido: un entorno, un grupo entre llaves, el argumento de <c>\textbf</c> o de
/// <c>\section</c>, o una declaración como <c>\bfseries</c> hasta el final de su grupo. Los anidados forman la ruta de
/// un nodo; pasar de un nodo a otro consiste en cerrar y abrir los ámbitos que no comparten.
/// </summary>
internal sealed class Scope(Scope? outer, string name)
{
    public Scope? Outer { get; } = outer;

    /// <summary>Nombre del entorno u orden.</summary>
    public string Name { get; } = name;

    public int Depth { get; } = (outer?.Depth ?? 0) + 1;

    /// <summary>Lo que lo abre y lo cierra, tal como está escrito.</summary>
    public string Open { get; set; } = string.Empty;

    public string Close { get; set; } = string.Empty;

    /// <summary>Ocupa sus propias líneas (un entorno); si no, va pegado al contenido.</summary>
    public bool IsEnvironment { get; init; }

    /// <summary>Es el argumento de una orden que abarca un solo párrafo (<c>\section</c>, <c>\caption</c>).</summary>
    public bool IsSingle { get; init; }

    /// <summary>Entorno flotante (<c>figure</c>, <c>table</c>): lo nuevo que le sigue va fuera.</summary>
    public bool IsFloat { get; init; }

    /// <summary>Lista y nivel, si es un entorno de lista.</summary>
    public ListItem? List { get; init; }

    /// <summary>Lo que abre un elemento nuevo de la lista.</summary>
    public string ItemText { get; init; } = "\\item ";

    /// <summary>Alineación que impone a los párrafos.</summary>
    public ParagraphAlignment? Alignment { get; init; }

    /// <summary>Formato de texto acumulado dentro.</summary>
    public RunFormat Format { get; init; }

    /// <summary>Envoltorio del modelo que le corresponde (un vínculo).</summary>
    public Wrapper? Wrapper { get; init; }

    /// <summary>Lo que sube su contenido un <c>\raisebox</c>, tal como está escrito.</summary>
    public string? Raise { get; init; }

    public bool Contains(Scope? other)
    {
        while (other is not null && other.Depth > Depth)
        {
            other = other.Outer;
        }

        return ReferenceEquals(other, this);
    }

    /// <summary>El ámbito más interior que abarca a los dos.</summary>
    public static Scope? Common(Scope? a, Scope? b)
    {
        while (a is not null && !a.Contains(b))
        {
            a = a.Outer;
        }

        return a;
    }
}

/// <summary>
/// Nodo importado: su contenido va de <see cref="Start"/> a <see cref="End"/>; la separación con el anterior empieza
/// donde este acaba.
/// </summary>
internal abstract class SourceItem
{
    public required Node Node { get; set; }

    public required Scope? Scope { get; init; }

    public required int Start { get; init; }

    public required int End { get; init; }
}

/// <summary>Bloque importado. Un párrafo contiene a su vez una secuencia de elementos en línea.</summary>
internal sealed class SourceBlock : SourceItem
{
    /// <summary>La secuencia a la que pertenece y su posición en ella.</summary>
    public required Story Story { get; init; }

    public required int Index { get; init; }

    /// <summary>El anterior que está escrito en el archivo.</summary>
    public SourceBlock? Previous
    {
        get
        {
            var index = Index - 1;
            while (index >= 0 && Story.Blocks[index].IsGenerated)
            {
                index--;
            }

            return index >= 0 ? Story.Blocks[index] : null;
        }
    }

    /// <summary>
    /// Se ve pero no está en el archivo: el título que pone un entorno o una entrada que viene del <c>.bib</c>. Al guardar no
    /// escribe nada.
    /// </summary>
    public bool IsGenerated { get; init; }

    /// <summary>Lo que abre el elemento de lista que empieza en este párrafo (<c>\item</c>, <c>\bibitem{clave}</c>); <c>null</c> si no empieza ninguno.</summary>
    public string? ItemText { get; init; }

    /// <summary>Formato que ya tiene el texto al empezar el párrafo, por declaraciones anteriores.</summary>
    public RunFormat Ambient { get; init; }

    public List<SourceInline> Inlines { get; init; } = [];

    /// <summary>Órdenes sin contenido visible de la separación anterior, que se conservan aunque esta se rehaga.</summary>
    public IReadOnlyList<Range> Extras { get; init; } = [];

    /// <summary>
    /// Título, autor o fecha que muestra <c>\maketitle</c>: el texto está en otro sitio (su rango) y aquí solo está la
    /// orden. <c>null</c> en los demás bloques.
    /// </summary>
    public Range? Remote { get; init; }

    public SourceTable? Table { get; init; }
}

/// <summary>Elemento en línea importado.</summary>
internal sealed class SourceInline : SourceItem
{
    /// <summary>Párrafo al que pertenece (se conoce al terminarlo) y posición en él.</summary>
    public List<SourceInline> Siblings { get; set; } = [];

    public int Index { get; set; }

    /// <summary>Formato que había fuera de los ámbitos del propio párrafo.</summary>
    public RunFormat Ambient { get; init; }

    /// <summary>La fórmula dentro de sus delimitadores; <c>null</c> si no es una ecuación.</summary>
    public Range? Formula { get; init; }

    /// <summary>La fórmula se muestra dentro de <c>aligned</c> o <c>gathered</c>, que en el archivo pone el entorno.</summary>
    public string? FormulaWrapper { get; init; }
}

/// <summary>Tabla importada: sus filas, con el rango de cada una.</summary>
internal sealed class SourceTable
{
    /// <summary>Principio y final de las filas, entre <c>\begin{tabular}{…}</c> y <c>\end{tabular}</c>.</summary>
    public required int Start { get; init; }

    public required int End { get; init; }

    public List<SourceRow> Rows { get; } = [];

    /// <summary>Filas del principio que <c>longtable</c> repite en cada página.</summary>
    public int HeaderRows { get; set; }
}

/// <summary>Fila: el rango incluye las líneas que la preceden (<c>\hline</c>) y su <c>\\</c>.</summary>
internal sealed class SourceRow
{
    public required int Start { get; init; }

    public required int End { get; init; }

    /// <summary>Dónde empieza su primera celda, tras las líneas de arriba.</summary>
    public required int Content { get; init; }

    /// <summary>Acaba en <c>\\</c>; la última fila puede no llevarlo.</summary>
    public required bool IsTerminated { get; init; }

    /// <summary>Contenido de cada celda de la fila que está escrita en el archivo, en orden.</summary>
    public List<Story> Cells { get; } = [];
}
