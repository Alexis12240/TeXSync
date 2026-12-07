using System.Collections.Immutable;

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
public sealed record HeaderFooter(ImmutableArray<Block> Blocks);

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
    public (HeaderFooter? Header, HeaderFooter? Footer) For(bool firstOfSection, bool even, bool evenAndOdd) =>
        firstOfSection && TitlePage ? (FirstHeader, FirstFooter)
        : even && evenAndOdd ? (EvenHeader, EvenFooter)
        : (Header, Footer);
}

/// <summary>
/// Sección que termina en un párrafo (el salto de sección va en su marca de párrafo, como en Word).
/// La última sección del documento está en <see cref="Document.Page"/>, <see cref="Document.Headers"/> y
/// <see cref="Document.LastSectionStart"/>.
/// </summary>
public sealed record Section(PageSetup? Page, HeaderSet Headers, SectionStart Start = SectionStart.NextPage) : Node
{
    /// <summary>Por ahora de la sección solo se edita la página; los encabezados y pies son de solo lectura.</summary>
    protected override ulong ContentFingerprint => new Fnv64().Add("sect").Add((ulong)Start).Add(Page?.Fingerprint ?? 0).Value;
}
