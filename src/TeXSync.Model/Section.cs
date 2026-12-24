using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace TeXSync.Model;

/// <summary>Dónde empieza una sección respecto a la anterior.</summary>
public enum SectionStart
{
    NextPage,
    Continuous,
    EvenPage,
    OddPage,
}

/// <summary>Contenido de un encabezado o pie de página.</summary>
public sealed record HeaderFooter(ImmutableArray<Block> Blocks)
{
    /// <summary>
    /// Instantánea opaca de la parte de la que vino, como <see cref="Document.Source"/>: el formato reescribe
    /// sin cambios lo que no se editó. <c>null</c> si se creó en TeXSync.
    /// </summary>
    public object? Source { get; init; }
}

/// <summary>Encabezado o pie de una sección: el normal, el de primera página o el de páginas pares.</summary>
public enum HeaderSlot
{
    Header,
    FirstHeader,
    EvenHeader,
    Footer,
    FirstFooter,
    EvenFooter,
}

/// <summary>
/// Encabezados y pies de una sección. Uno <c>null</c> no está definido en la sección y se hereda de la
/// anterior, como en Word. Los de primera página solo se usan con <see cref="TitlePage"/>.
/// </summary>
public sealed record HeaderSet(
    HeaderFooter? Header = null,
    HeaderFooter? FirstHeader = null,
    HeaderFooter? EvenHeader = null,
    HeaderFooter? Footer = null,
    HeaderFooter? FirstFooter = null,
    HeaderFooter? EvenFooter = null,
    bool TitlePage = false)
{
    public static HeaderSet Empty { get; } = new();

    /// <summary>Completa lo no definido con lo de la sección anterior (la primera página distinta no se hereda).</summary>
    public HeaderSet Inherit(HeaderSet previous) => this with
    {
        Header = Header ?? previous.Header,
        FirstHeader = FirstHeader ?? previous.FirstHeader,
        EvenHeader = EvenHeader ?? previous.EvenHeader,
        Footer = Footer ?? previous.Footer,
        FirstFooter = FirstFooter ?? previous.FirstFooter,
        EvenFooter = EvenFooter ?? previous.EvenFooter,
    };

    /// <summary>Encabezado y pie de una página: primera de la sección, par o normal.</summary>
    public (HeaderFooter? Header, HeaderFooter? Footer) For(bool firstOfSection, bool even, bool evenAndOdd)
    {
        var (header, footer) = SlotsFor(firstOfSection, even, evenAndOdd);
        return (this[header], this[footer]);
    }

    /// <summary>Posiciones del encabezado y el pie de una página: primera de la sección, par o normal.</summary>
    public (HeaderSlot Header, HeaderSlot Footer) SlotsFor(bool firstOfSection, bool even, bool evenAndOdd) =>
        firstOfSection && TitlePage ? (HeaderSlot.FirstHeader, HeaderSlot.FirstFooter)
        : even && evenAndOdd ? (HeaderSlot.EvenHeader, HeaderSlot.EvenFooter)
        : (HeaderSlot.Header, HeaderSlot.Footer);

    public HeaderFooter? this[HeaderSlot slot] => slot switch
    {
        HeaderSlot.Header => Header,
        HeaderSlot.FirstHeader => FirstHeader,
        HeaderSlot.EvenHeader => EvenHeader,
        HeaderSlot.Footer => Footer,
        HeaderSlot.FirstFooter => FirstFooter,
        _ => EvenFooter,
    };

    /// <summary>Mismo conjunto con otro encabezado o pie en una posición.</summary>
    public HeaderSet With(HeaderSlot slot, HeaderFooter? story) => slot switch
    {
        HeaderSlot.Header => this with { Header = story },
        HeaderSlot.FirstHeader => this with { FirstHeader = story },
        HeaderSlot.EvenHeader => this with { EvenHeader = story },
        HeaderSlot.Footer => this with { Footer = story },
        HeaderSlot.FirstFooter => this with { FirstFooter = story },
        _ => this with { EvenFooter = story },
    };

    /// <summary>
    /// Huella de qué posiciones tienen encabezado o pie y de qué parte viene cada uno (o que es nuevo, sin
    /// <see cref="HeaderFooter.Source"/>): si cambia, el formato reescribe las referencias de la sección. El contenido
    /// de cada uno va aparte. Solo vale mientras el documento está abierto.
    /// </summary>
    public ulong Fingerprint
    {
        get
        {
            var hash = new Fnv64().Add("hdr").Add(TitlePage ? 1UL : 0UL);
            foreach (var slot in Enum.GetValues<HeaderSlot>())
            {
                hash = hash.Add(this[slot] is not { } story ? 0UL : story.Source is null ? 2UL : 3UL + (uint)RuntimeHelpers.GetHashCode(story.Source));
            }

            return hash.Value;
        }
    }
}

/// <summary>
/// Sección que termina en un párrafo (el salto de sección va en su marca de párrafo, como en Word).
/// La última sección del documento está en <see cref="Document.Page"/>, <see cref="Document.Headers"/> y
/// <see cref="Document.LastSectionStart"/>.
/// </summary>
public sealed record Section(PageSetup? Page, HeaderSet Headers, SectionStart Start = SectionStart.NextPage) : Node
{
    /// <summary>La página, el comienzo y qué encabezados y pies tiene (su contenido se guarda en sus propias partes).</summary>
    protected override ulong ContentFingerprint => new Fnv64().Add("sect").Add((ulong)Start).Add(Page?.Fingerprint ?? 0).Add(Headers.Fingerprint).Value;
}
