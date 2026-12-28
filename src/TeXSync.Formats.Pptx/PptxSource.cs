using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <summary>
/// Instantánea de un <c>.pptx</c> importado: el paquete original y sus diapositivas, con el rango del texto de cada
/// elemento. Cada nodo del modelo apunta con <see cref="Origin.Key"/> a uno de los suyos; una forma, además, con
/// <see cref="Shape.Source"/>, que no se pierde al copiarla ni al agruparla.
/// </summary>
internal sealed class PptxSource
{
    private readonly List<SlideNode> _nodes = [];

    public required byte[] Package { get; init; }

    /// <summary>Parte principal (<c>ppt/presentation.xml</c>).</summary>
    public required string Part { get; init; }

    /// <summary>Tamaño de las diapositivas en el archivo.</summary>
    public required (Length Width, Length Height) Size { get; init; }

    /// <summary>Diapositivas en su orden.</summary>
    public List<SlidePart> Slides { get; } = [];

    /// <summary>Niveles de un texto que no hereda de un marcador de posición.</summary>
    public TextLevel[] Levels { get; set; } = [];

    /// <summary>Estilos con los que se abrió, para saber cuáles se han cambiado.</summary>
    public StyleSheet? Sheet { get; set; }

    /// <summary>De qué nivel de texto sale cada estilo de párrafo.</summary>
    public Dictionary<string, (TextLevel Shown, int Number)> Styles { get; } = new(StringComparer.Ordinal);

    public SlideNode Add(SlideNode node)
    {
        node.Key = _nodes.Count;
        _nodes.Add(node);
        return node;
    }

    /// <summary>El nodo original de un nodo del modelo; <c>null</c> si es nuevo.</summary>
    public SlideNode? Find(Node node) => node.Origin is { Key: var key } && key >= 0 && key < _nodes.Count ? _nodes[key] : null;

    /// <summary>El nodo original de una forma; <c>null</c> si es nueva o viene de otro archivo.</summary>
    public SlideNode? Find(Shape shape) => shape.Source is SlideNode node && node.Key < _nodes.Count && ReferenceEquals(_nodes[node.Key], node) ? node : null;
}

/// <summary>Una diapositiva del archivo: su texto original y su árbol.</summary>
internal sealed class SlidePart
{
    public required string Name { get; init; }

    public required string Xml { get; init; }

    public required bool HadBom { get; init; }

    public required XElement Root { get; init; }

    /// <summary>Su página de notas; <c>null</c> si no tiene.</summary>
    public NotesPart? Notes { get; init; }

    /// <summary>Objetos que se muestran (hijos de <c>p:spTree</c>), en su orden de apilado.</summary>
    public List<SlideNode> Objects { get; } = [];
}

/// <summary>
/// Elemento original de un nodo del modelo: una diapositiva, un objeto, una forma de un grupo, un párrafo, un tramo, una
/// tabla, una fila o una celda.
/// </summary>
internal sealed class SlideNode(SlidePart part, XElement element)
{
    public int Key { get; set; }

    public SlidePart Part { get; } = part;

    /// <summary>El elemento completo, con su rango (<see cref="XmlSpans.Of"/>).</summary>
    public XElement Element { get; set; } = element;

    /// <summary>El objeto que se muestra: <see cref="Element"/> o la alternativa elegida de su <c>mc:AlternateContent</c>.</summary>
    public XElement Drawn { get; } = element;

    /// <summary>El nodo del modelo (o la forma) tal como se importó.</summary>
    public object? Snapshot { get; set; }

    /// <summary>Niveles que heredan sus párrafos, si es una forma con texto o una celda.</summary>
    public TextLevel[]? Levels { get; init; }
}

/// <summary>Marcador de posición de una maqueta: el origen de los objetos de una diapositiva nueva.</summary>
/// <param name="Type">Valor de <c>p:ph/@type</c>; <c>null</c> si es de contenido.</param>
/// <param name="Index">Valor de <c>p:ph/@idx</c>.</param>
/// <param name="Box">Caja que hereda de la maqueta: si no cambia, no se escribe.</param>
internal sealed record PlaceholderSource(string? Type, string? Index, string Name, (Length X, Length Y, Length Width, Length Height) Box, TextLevel[] Levels, Shape Read);
