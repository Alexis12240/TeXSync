using System.Collections.Immutable;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>Las clases de SmartArt que se pueden insertar.</summary>
public enum SmartArtKind
{
    /// <summary>Lista de bloques básica.</summary>
    List,

    /// <summary>Proceso básico: bloques en fila con flechas.</summary>
    Process,

    /// <summary>Ciclo básico: círculos en un anillo con flechas.</summary>
    Cycle,

    /// <summary>Jerarquía: cada nivel en su fila, unido al de encima.</summary>
    Hierarchy,

    /// <summary>Organigrama: como la jerarquía, con un asistente.</summary>
    OrganizationChart,
}

/// <summary>
/// Los SmartArt nuevos: las partes que Word escribe para cada clase (datos, diseño, estilo, colores y dibujo), sacadas
/// de diagramas hechos con Word e incluidas en el ensamblado. Un SmartArt nuevo es el de su clase leído de ellas; al
/// guardarlo se escriben con sus elementos.
/// </summary>
internal static class SmartArtTemplates
{
    /// <summary>Marca de un SmartArt nuevo (su <see cref="Shape.Source"/>): de qué partes sale.</summary>
    internal sealed record Source(SmartArtKind Kind);

    public static IReadOnlyList<(string Name, SmartArtKind Kind)> Kinds { get; } =
    [
        ("Lista de bloques", SmartArtKind.List),
        ("Proceso", SmartArtKind.Process),
        ("Ciclo", SmartArtKind.Cycle),
        ("Jerarquía", SmartArtKind.Hierarchy),
        ("Organigrama", SmartArtKind.OrganizationChart),
    ];

    /// <summary>Un SmartArt nuevo de la clase dada, de 6 × 3,5 pulgadas, con «Elemento 1», «Elemento 2»... en sus elementos.</summary>
    public static Shape New(SmartArtKind kind)
    {
        var (shapes, outline) = Shapes.Diagram(Part(kind, "drawing"), Shapes.OfficeTheme, Part(kind, "data"));
        var shape = new Shape(Length.FromInches(6), Length.FromInches(3.5), [])
        {
            Line = null,
            Fill = null,
            Diagram = shapes,
            DiagramOutline = outline,
            Source = new Source(kind),
        };
        return shape.WithDiagramLines([.. shape.DiagramLines.Select((l, i) => l with { Text = "Elemento " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) })]);
    }

    /// <summary>Una parte de las de una clase (<c>data</c>, <c>layout</c>, <c>quickStyle</c>, <c>colors</c> o <c>drawing</c>).</summary>
    public static byte[] Part(SmartArtKind kind, string name)
    {
        var folder = kind switch
        {
            SmartArtKind.Process => "proceso",
            SmartArtKind.Cycle => "ciclo",
            SmartArtKind.Hierarchy => "jerarquia",
            SmartArtKind.OrganizationChart => "organigrama",
            _ => "lista",
        };
        var assembly = typeof(SmartArtTemplates).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.Replace('\\', '/') == $"SmartArt.{folder}/{name}.xml");
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
