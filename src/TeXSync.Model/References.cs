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

/// <summary>
/// Principio o fin del tramo que comenta un <see cref="Comment"/> del mismo identificador (<c>w:commentRangeStart</c> y
/// <c>w:commentRangeEnd</c> en Word). No se ve ni ocupa sitio.
/// </summary>
public sealed record CommentMark(string Id, bool IsEnd = false) : Inline
{
    public override string PlainText => string.Empty;

    protected override ulong ContentFingerprint => new Fnv64().Add("cm").Add(Id).Add(IsEnd).Value;
}

/// <summary>
/// Comentario de revisión: va justo después del fin de su tramo y lleva el texto, el autor y la fecha. En la página se
/// ve el tramo resaltado y una marca en el margen; no ocupa sitio en el texto.
/// </summary>
/// <param name="Id">Identificador que lo une a sus <see cref="CommentMark"/>.</param>
/// <param name="Blocks">Texto del comentario.</param>
public sealed record Comment(string Id, ImmutableArray<Block> Blocks) : Inline
{
    public override string PlainText => string.Empty;

    public string? Author { get; init; }

    /// <summary>Iniciales del autor, para la marca del margen.</summary>
    public string? Initials { get; init; }

    /// <summary>Cuándo se escribió, tal como viene del archivo (ISO 8601), o <c>null</c>.</summary>
    public string? Date { get; init; }

    /// <summary>Instantánea opaca de la parte de comentarios de la que vino, como <see cref="Note.Source"/>. No forma parte de la huella.</summary>
    public object? Source { get; init; }

    /// <summary>Identificador del comentario al que responde; <c>null</c> si abre una conversación.</summary>
    public string? ParentId { get; init; }

    /// <summary>Resuelto: la conversación se da por cerrada y se ve atenuada.</summary>
    public bool Done { get; init; }

    /// <summary>El texto del comentario, un párrafo por línea.</summary>
    public string Text => string.Join('\n', Blocks.OfType<Paragraph>().Select(p => p.PlainText));

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("comment").Add(Id).Add(Author).Add(Initials).Add(Date);
            if (ParentId is not null)
            {
                hash = hash.Add("parent").Add(ParentId);
            }

            if (Done)
            {
                hash = hash.Add("done");
            }

            foreach (var block in Blocks)
            {
                hash = hash.Add(block.Fingerprint);
            }

            return hash.Value;
        }
    }
}
