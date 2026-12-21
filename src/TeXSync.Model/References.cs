using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Marcador: da nombre a un punto o, con su pareja de cierre, a un tramo del documento para citarlo (<c>\label</c> en
/// LaTeX, <c>w:bookmarkStart</c> en Word). No se ve ni ocupa sitio.
/// </summary>
/// <param name="IsEnd">Cierra el tramo que abrió el marcador del mismo nombre.</param>
public sealed record Bookmark(string Name, bool IsEnd = false) : Inline
{
    public override string PlainText => string.Empty;

    protected override ulong ContentFingerprint => new Fnv64().Add("bm").Add(Name).Add(IsEnd).Value;
}

/// <summary>
/// Nota al pie o al final. En el texto solo está su llamada, que se numera en el orden del documento; para el cursor es
/// un objeto sin texto, como una ecuación.
/// </summary>
/// <param name="Blocks">Contenido de la nota.</param>
/// <param name="AtEnd">Va al final del documento, no al pie de la página.</param>
public sealed record Note(ImmutableArray<Block> Blocks, bool AtEnd = false) : Inline
{
    public override string PlainText => string.Empty;

    /// <summary>Marca puesta a mano en lugar del número (<c>*</c>); <c>null</c> si se numera.</summary>
    public string? Mark { get; init; }

    /// <summary>
    /// Instantánea opaca de la parte de notas de la que vino, como <see cref="Document.Source"/>: el formato reescribe
    /// sin cambios lo que no se editó de su texto. <c>null</c> si se creó en TeXSync. No forma parte de la huella.
    /// </summary>
    public object? Source { get; init; }

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("note").Add(AtEnd).Add(Mark);
            foreach (var block in Blocks)
            {
                hash = hash.Add(block.Fingerprint);
            }

            return hash.Value;
        }
    }
}
