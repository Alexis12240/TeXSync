using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Trozo de documento copiado al portapapeles, con formato: bloques (párrafos con su estilo y sus fragmentos,
/// tablas, imágenes, ecuaciones) y lo que necesitan para pegarse en otro documento: los estilos y listas a los
/// que se refieren y los bytes de sus imágenes. Un trozo de un solo párrafo parcial se pega dentro del párrafo
/// del cursor; uno de varios, partiéndolo.
/// </summary>
/// <param name="Blocks">Bloques copiados; el primero y el último pueden ser párrafos parciales.</param>
public sealed record Clipping(ImmutableArray<Block> Blocks)
{
    /// <summary>Estilos y listas del documento de origen.</summary>
    public StyleSheet Styles { get; init; } = StyleSheet.Empty;

    /// <summary>Imágenes del documento de origen.</summary>
    public ResourceSet Resources { get; init; } = ResourceSet.Empty;

    /// <summary>
    /// Instantánea del archivo de origen (<see cref="Document.Source"/>), o <c>null</c> si no viene de uno (HTML,
    /// texto). Solo al pegar en el mismo archivo se conservan los orígenes y lo que el modelo aún no edita.
    /// </summary>
    public object? Source { get; init; }

    /// <summary>
    /// Sus comentarios se pegan con el texto, como comentarios nuevos: los trae lo copiado en Word. Lo copiado en TeXSync los deja
    /// donde se escribieron.
    /// </summary>
    public bool WithComments { get; init; }

    /// <summary>Texto plano, con un salto de línea entre bloques.</summary>
    public string PlainText => string.Join('\n', Blocks.Select(b => b.PlainText));
}
