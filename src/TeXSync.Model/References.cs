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
/// Entrada del índice alfabético (<c>XE</c> en Word, <c>\index</c> en LaTeX): el índice dice en qué página está. No se ve
/// ni ocupa sitio.
/// </summary>
/// <param name="Term">El término; una subentrada va tras dos puntos (<c>animales:gatos</c>).</param>
public sealed record IndexEntry(string Term) : Inline
{
    public override string PlainText => string.Empty;

    /// <summary>Lo que sale en lugar de la página («Véase felinos»); <c>null</c> si sale la página.</summary>
    public string? See { get; init; }

    /// <summary>El número de página va en negrita.</summary>
    public bool BoldPage { get; init; }

    /// <summary>El número de página va en cursiva.</summary>
    public bool ItalicPage { get; init; }

    /// <summary>Los niveles del término, sin vacíos.</summary>
    public ImmutableArray<string> Levels => [.. Term.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>La instrucción del campo <c>XE</c>.</summary>
    public string Instruction =>
        $"XE \"{Plain(Term)}\"" + (See is null ? string.Empty : $" \\t \"{Plain(See)}\"") + (BoldPage ? " \\b" : string.Empty) + (ItalicPage ? " \\i" : string.Empty);

    protected override ulong ContentFingerprint => new Fnv64().Add("xe").Add(Term).Add(See).Add(BoldPage).Add(ItalicPage).Value;

    private static string Plain(string text) => text.Replace('"', '\u201D').Replace("\\", string.Empty, StringComparison.Ordinal);

    /// <summary>La entrada de un campo <c>XE</c>; <c>null</c> si es otro campo o pide algo que no se modela (otro índice, un intervalo de páginas).</summary>
    public static IndexEntry? Parse(string instruction)
    {
        var code = FieldCode.Parse(instruction)!;
        return code.Name != "XE" || code.Argument.Length == 0 || code.Has('f') || code.Has('r') || code.Has('y')
            ? null
            : new IndexEntry(code.Argument) { See = code.Value('t'), BoldPage = code.Has('b'), ItalicPage = code.Has('i') };
    }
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

    /// <summary>Cuándo se escribió, tal como viene del archivo (<see cref="ReviewDate"/>), o <c>null</c>.</summary>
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
