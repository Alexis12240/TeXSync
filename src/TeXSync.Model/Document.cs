using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Documento de TeXSync: la única fuente de verdad que comparten todas las vistas.
/// Es inmutable; cada edición produce un documento nuevo que comparte los nodos sin cambios.
/// </summary>
/// <param name="Blocks">Bloques del cuerpo en orden de lectura.</param>
/// <param name="Source">
/// Instantánea opaca del archivo importado. Solo la entiende el formato que la creó y le permite
/// reescribir sin cambios todo lo que no se editó. Es <c>null</c> en documentos creados desde cero.
/// </param>
public sealed record Document(ImmutableArray<Block> Blocks, object? Source = null)
{
    public static Document Empty { get; } = new([]);

    /// <summary>Texto plano del documento, un párrafo por línea.</summary>
    public string PlainText => string.Join('\n', Blocks.Select(b => b.PlainText));

    /// <summary>Sustituye un bloque y conserva el resto, incluida la instantánea de origen.</summary>
    public Document ReplaceBlock(int index, Block block) => this with { Blocks = Blocks.SetItem(index, block) };
}

/// <summary>
/// Marca un nodo importado de un archivo. <see cref="Key"/> identifica el fragmento original dentro de
/// <see cref="Document.Source"/> y <see cref="Fingerprint"/> es la huella del contenido modelado al importar.
/// Si la huella actual del nodo coincide, el formato escribe el fragmento original byte a byte.
/// </summary>
public sealed record Origin(int Key, ulong Fingerprint);

public abstract record Block
{
    public Origin? Origin { get; init; }

    public abstract string PlainText { get; }

    /// <summary>Huella del contenido modelado; cambia en cuanto cambia algo editable.</summary>
    public abstract ulong Fingerprint { get; }

    /// <summary>Verdadero si el nodo sigue igual que cuando se importó.</summary>
    public bool IsUnchanged => Origin is { } origin && origin.Fingerprint == Fingerprint;
}

/// <summary>Párrafo editable: estilo de párrafo y una secuencia de elementos en línea.</summary>
public sealed record Paragraph(string? StyleId, ImmutableArray<Inline> Inlines) : Block
{
    public override string PlainText => string.Concat(Inlines.Select(i => i.PlainText));

    public override ulong Fingerprint
    {
        get
        {
            var hash = new Fnv64().Add("p").Add(StyleId);
            foreach (var inline in Inlines)
            {
                hash = hash.Add(inline.Fingerprint);
            }

            return hash.Value;
        }
    }

    public Paragraph ReplaceInline(int index, Inline inline) => this with { Inlines = Inlines.SetItem(index, inline) };
}

/// <summary>
/// Bloque que TeXSync todavía no sabe editar (tabla, índice, control de contenido...).
/// Se muestra y se conserva intacto al guardar.
/// </summary>
public sealed record PreservedBlock(string Kind, string Text) : Block
{
    public override string PlainText => Text;

    public override ulong Fingerprint => new Fnv64().Add("pb").Add(Kind).Add(Text).Value;
}

public abstract record Inline
{
    public Origin? Origin { get; init; }

    public abstract string PlainText { get; }

    public abstract ulong Fingerprint { get; }

    public bool IsUnchanged => Origin is { } origin && origin.Fingerprint == Fingerprint;
}

/// <summary>Formato directo de un fragmento de texto.</summary>
public readonly record struct RunFormat(bool Bold = false, bool Italic = false, bool Underline = false);

/// <summary>Fragmento de texto editable con formato directo.</summary>
public sealed record TextRun(string Text, RunFormat Format = default) : Inline
{
    public override string PlainText => Text;

    public override ulong Fingerprint =>
        new Fnv64().Add("r").Add(Text).Add(Format.Bold).Add(Format.Italic).Add(Format.Underline).Value;
}

/// <summary>
/// Elemento en línea que todavía no se edita (hipervínculo, campo, imagen, ecuación, cambio controlado...).
/// Se conserva intacto; <see cref="Text"/> es su texto visible.
/// </summary>
public sealed record PreservedInline(string Kind, string Text) : Inline
{
    public override string PlainText => Text;

    public override ulong Fingerprint => new Fnv64().Add("pi").Add(Kind).Add(Text).Value;
}
