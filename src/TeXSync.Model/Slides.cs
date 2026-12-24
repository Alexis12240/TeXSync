using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Lo que una diapositiva muestra detrás de sus objetos: el fondo y los dibujos de su maqueta y de su patrón.</summary>
/// <param name="Layout">Maqueta que usa (<see cref="SlideLayout.Id"/>); <c>null</c> si no se sabe.</param>
/// <param name="Background">Relleno de toda la página, como una forma; <c>null</c> = blanco.</param>
/// <param name="Objects">Dibujos fijos, con su posición en la página (<see cref="Shape.X"/>, <see cref="Shape.Y"/>).</param>
public sealed record SlideSheet(string? Layout, Shape? Background, ImmutableArray<Shape> Objects)
{
    /// <summary>La diapositiva está oculta: se edita y se imprime, pero se salta al presentar.</summary>
    public bool Hidden { get; init; }
}

/// <summary>Maqueta para crear diapositivas: su fondo y sus marcadores de posición vacíos.</summary>
/// <param name="Id">Identificador opaco del formato.</param>
/// <param name="Name">Nombre visible.</param>
/// <param name="Placeholders">Título, contenido... con su caja y su estilo de texto.</param>
public sealed record SlideLayout(string Id, string Name, SlideSheet Sheet, ImmutableArray<Shape> Placeholders);

/// <summary>
/// Diapositivas de una presentación con objetos en posición fija (PowerPoint). Cada diapositiva es un párrafo ancla sin
/// texto en su propia sección: la sección da la página (<see cref="PageSetup.Slide"/>) y los objetos flotan respecto a
/// ella. Así las diapositivas se ven, se editan y se exportan por la misma ruta que las páginas de un documento.
/// </summary>
public static partial class Slides
{
    /// <summary>Ancho de una diapositiva panorámica (16:9), la de una presentación nueva.</summary>
    public static Length WideWidth { get; } = Length.FromInches(13.333333);

    public static Length WideHeight { get; } = Length.FromInches(7.5);

    /// <summary>La presentación tiene sus objetos en posición fija; una de Beamer es texto seguido.</summary>
    public static bool ArePlaced(this Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Kind == DocumentKind.Presentation && document.Page?.Slide is not null;
    }

    /// <summary>El bloque es el párrafo ancla de una diapositiva: no tiene texto propio, solo sus objetos.</summary>
    public static bool IsAnchor(this Document document, int block) =>
        document.ArePlaced() && block >= 0 && block < document.Blocks.Length && document.Blocks[block] is Paragraph;

    /// <summary>Página de la diapositiva <paramref name="index"/>.</summary>
    public static PageSetup PageOf(this Document document, int index)
    {
        ArgumentNullException.ThrowIfNull(document);
        return (document.Blocks[index] as Paragraph)?.Section?.Page ?? document.Page ?? PageSetup.Default;
    }

    /// <summary>Objetos de una diapositiva en su orden de apilado, con su número de elemento en el ancla.</summary>
    public static IEnumerable<(int Inline, Shape Shape)> ObjectsOf(this Document document, int index) =>
        ((document.Blocks[index] as Paragraph)?.Inlines ?? []).Select((inline, i) => (i, Shape: AsShape(inline))).Where(o => o.Shape is not null)
            .Select(o => (o.i, o.Shape!)).OrderBy(o => o.Item2.Floating?.Order ?? long.MaxValue);

    /// <summary>Un objeto de la diapositiva como forma: una imagen suelta es una forma con esa imagen.</summary>
    public static Shape? AsShape(Inline inline) => inline switch
    {
        PreservedInline { Shape: { } shape } => shape,
        Image image => new Shape(image.Width, image.Height, []) { Picture = image.ResourceId, Crop = image.Crop, Floating = image.Floating, Line = null },
        _ => null,
    };

    /// <summary>Colocación de un objeto en su diapositiva, desde la esquina superior izquierda.</summary>
    public static FloatingPlacement At(Length x, Length y, long order) =>
        new(AnchorFrame.Page, x, PositionAlignment.None, AnchorFrame.Page, y, PositionAlignment.None, TextWrap.InFrontOfText) { Order = order };

    /// <summary>Página de una diapositiva: sin márgenes, porque sus objetos se colocan desde su esquina.</summary>
    public static PageSetup Page(Length width, Length height, SlideSheet sheet) =>
        new(width, height, width >= height ? PageOrientation.Landscape : PageOrientation.Portrait, default) { Slide = sheet };

    /// <summary>Párrafo ancla con estos objetos; <paramref name="page"/> va en su sección salvo en la última diapositiva.</summary>
    public static Paragraph Anchor(IEnumerable<Inline> objects, PageSetup? page) => new(null, [.. objects])
    {
        // Una línea de un punto: el ancla no ocupa nada en la diapositiva.
        Format = ParagraphFormat.None with { ExactLineHeight = 1, SpaceBefore = 0, SpaceAfter = 0 },
        Section = page is null ? null : new Section(page, HeaderSet.Empty),
    };

    /// <summary>Un objeto como elemento del ancla.</summary>
    public static Inline Place(Shape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        return new PreservedInline("shape", string.Empty) { Shape = shape };
    }

    /// <summary>
    /// La presentación con estas diapositivas (cada una, sus objetos y su página): la página de la última es la del
    /// documento y las demás van en su sección. Las anclas que ya existían conservan su origen.
    /// </summary>
    public static Document WithSlides(this Document document, IReadOnlyList<(Paragraph Anchor, PageSetup Page)> slides)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(slides);
        return (document with
        {
            Kind = DocumentKind.Presentation,
            Page = slides.Count > 0 ? slides[^1].Page : document.Page,
            Blocks = [.. slides.Select((s, i) => (Block)(s.Anchor with
            {
                Section = i == slides.Count - 1 ? null : s.Anchor.Section is { } own && ReferenceEquals(own.Page, s.Page) ? own : new Section(s.Page, HeaderSet.Empty),
            }))],
        }).Renumbered(document);
    }

    /// <summary>Las diapositivas con su página.</summary>
    public static List<(Paragraph Anchor, PageSetup Page)> SlidesOf(this Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return [.. document.Blocks.Select((b, i) => (Anchor: b as Paragraph, Index: i)).Where(s => s.Anchor is not null).Select(s => (s.Anchor!, document.PageOf(s.Index)))];
    }

    /// <summary>Una diapositiva vacía con la maqueta dada, del tamaño de las del documento.</summary>
    public static (Paragraph Anchor, PageSetup Page) Create(this Document document, SlideLayout layout)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(layout);
        var size = document.Page ?? PageSetup.Default;
        return (Anchor(layout.Placeholders.Select((p, i) => Place(p with { Floating = At(p.X, p.Y, i + 1), X = default, Y = default })), null), Page(size.Width, size.Height, layout.Sheet));
    }

    /// <summary>Añade una diapositiva con la maqueta dada tras la número <paramref name="after"/> (-1 = al principio).</summary>
    public static Document AddSlide(this Document document, int after, SlideLayout layout)
    {
        var slides = document.SlidesOf();
        slides.Insert(Math.Clamp(after + 1, 0, slides.Count), document.Create(layout));
        return document.WithSlides(slides);
    }

    /// <summary>La maqueta para la diapositiva que sigue a la <paramref name="index"/>: la suya o, tras la de título, la de título y contenido.</summary>
    public static SlideLayout? LayoutAfter(this Document document, int index)
    {
        ArgumentNullException.ThrowIfNull(document);
        var own = index >= 0 && index < document.Blocks.Length ? document.SlideLayouts.FirstOrDefault(l => l.Id == document.PageOf(index).Slide?.Layout) : null;
        return own is not null && !own.Placeholders.Any(p => p.Role == SlideRole.Subtitle) && own.Placeholders.Any(p => p.Role is SlideRole.Body or SlideRole.Title)
            ? own
            : document.SlideLayouts.FirstOrDefault(l => l.Placeholders.Any(p => p.Role == SlideRole.Title) && l.Placeholders.Count(p => p.Role == SlideRole.Body) == 1 && l.Placeholders.All(p => p.Role != SlideRole.Subtitle))
                ?? own ?? document.SlideLayouts.FirstOrDefault();
    }

    /// <summary>¿Se salta esta diapositiva al presentar?</summary>
    public static bool IsHidden(this Document document, int index) =>
        document.ArePlaced() && index >= 0 && index < document.Blocks.Length && document.PageOf(index).Slide?.Hidden == true;

    /// <summary>Oculta la diapositiva <paramref name="index"/> al presentar, o la vuelve a mostrar.</summary>
    public static Document HideSlide(this Document document, int index, bool hidden)
    {
        var slides = document.SlidesOf();
        if (document.IsHidden(index) == hidden || slides[index].Page is not { Slide: { } sheet } page)
        {
            return document;
        }

        slides[index] = (slides[index].Anchor, page with { Slide = sheet with { Hidden = hidden } });
        return document.WithSlides(slides);
    }

    /// <summary>Notas del orador de la diapositiva <paramref name="index"/>; vacío si no tiene.</summary>
    public static string NotesOf(this Document document, int index) =>
        document.IsAnchor(index) ? ((Paragraph)document.Blocks[index]).Notes ?? string.Empty : string.Empty;

    /// <summary>Cambia las notas del orador de la diapositiva <paramref name="index"/>.</summary>
    public static Document WithNotes(this Document document, int index, string notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        notes = notes.ReplaceLineEndings("\n");
        return !document.IsAnchor(index) || document.NotesOf(index) == notes ? document
            : document with { Blocks = document.Blocks.SetItem(index, (Paragraph)document.Blocks[index] with { Notes = notes.Length > 0 ? notes : null }) };
    }

    /// <summary>Copia la diapositiva <paramref name="index"/>, con sus notas, justo detrás.</summary>
    public static Document DuplicateSlide(this Document document, int index)
    {
        var slides = document.SlidesOf();
        slides.Insert(index + 1, slides[index]);
        return document.WithSlides(slides);
    }

    /// <summary>Quita la diapositiva <paramref name="index"/>; la única que queda no se quita.</summary>
    public static Document RemoveSlide(this Document document, int index)
    {
        var slides = document.SlidesOf();
        if (slides.Count < 2)
        {
            return document;
        }

        slides.RemoveAt(index);
        return document.WithSlides(slides);
    }

    /// <summary>Mueve la diapositiva <paramref name="from"/> a la posición <paramref name="to"/>.</summary>
    public static Document MoveSlide(this Document document, int from, int to)
    {
        var slides = document.SlidesOf();
        if (to < 0 || to >= slides.Count || from == to)
        {
            return document;
        }

        var slide = slides[from];
        slides.RemoveAt(from);
        slides.Insert(to, slide);
        return document.WithSlides(slides);
    }
}
