using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Tabla de contenido: insertarla en el cursor y actualizarla, como Referencias › Tabla de contenido y Actualizar
/// tabla de Word. En un documento de LaTeX va siempre al día; en uno de Word se actualiza al pedirlo, y solo ella.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>El documento tiene alguna tabla de contenido (o de figuras) que actualizar.</summary>
    public bool HasContents => Whole.Blocks.Any(b => FieldCode.Parse(b.Field) is { IsList: true });

    /// <summary>Inserta una tabla de contenido en el cursor del cuerpo, ya calculada.</summary>
    public void InsertContents(int levels = 3) => InsertList((document, at) => document.InsertContents(at, levels: levels));

    /// <summary>Inserta la tabla de las figuras, tablas u otras leyendas en el cursor, ya calculada.</summary>
    public void InsertCaptionList(string label, string title) => InsertList((document, at) => document.InsertCaptionList(at, label, title));

    /// <summary>Se puede poner una leyenda: el cursor o lo elegido está en el cuerpo.</summary>
    public bool CanCaption => !ReadOnly && _story is null && _note is null && CaptionedBlock is not null;

    /// <summary>Lo elegido o, si no, donde está el cursor: a eso acompaña la leyenda.</summary>
    private BlockPath? CaptionedBlock => SelectedImage?.Paragraph ?? Caret?.Paragraph;

    /// <summary>Lo que acompañaría la leyenda es una tabla.</summary>
    public bool CaptionsTable => CaptionedBlock is { } path && path.Steps[0] < Document.Blocks.Length && Document.Blocks[path.Steps[0]] is Table;

    /// <summary>El número que llevaría la leyenda.</summary>
    public int NextCaption(string label, bool above) => CaptionedBlock is { } path ? Document.NextCaption(path.Steps[0] + (above ? 0 : 1), label) : 1;

    /// <summary>Pone una leyenda numerada encima o debajo de lo elegido o del cursor.</summary>
    public void InsertCaption(string label, string text, bool above)
    {
        if (CanCaption && CaptionedBlock is { } path)
        {
            var (document, after) = Document.InsertCaption(path, label, text, above);
            Commit(null, document, after, null, null);
        }
    }

    /// <summary>Inserta el índice alfabético en el cursor, ya calculado.</summary>
    public void InsertIndex() => InsertList((document, at) => document.InsertIndex(at));

    /// <summary>Las clases de leyenda que hay en el documento (Figura, Tabla...).</summary>
    public IReadOnlyList<string> CaptionLabels => [.. new ReferenceIndex(Whole, live: false).Captions.Keys];

    /// <summary>Marca una entrada del índice alfabético tras la selección o, con <paramref name="everywhere"/>, donde salga ese texto.</summary>
    public void MarkIndexEntry(IndexEntry entry, string? everywhere = null)
    {
        if (_story is not null || _note is not null || Caret is not { } caret)
        {
            return;
        }

        var at = HasSelection && Anchor!.Value > caret ? Anchor.Value : caret;
        var marked = Document.MarkIndexEntry(at, entry, everywhere);
        if (!ReferenceEquals(marked, Document))
        {
            Commit(null, marked, caret, Anchor, null);
        }
    }

    private void InsertList(Func<Document, TextPosition, (Document Document, TextPosition After)> insert)
    {
        if (_story is not null || _note is not null || Caret is not { } caret)
        {
            return;
        }

        var (document, after) = insert(Document, HasSelection && Anchor!.Value < caret ? Anchor.Value : caret);
        if (ReferenceEquals(document, Document))
        {
            return;
        }

        var (updated, map) = RefreshContents(document);
        Commit(null, updated, map(after), null, null);
    }

    /// <summary>Cambia los niveles de título de las tablas de contenido y las actualiza.</summary>
    public void SetContentsLevels(int levels)
    {
        if (_story is not null || _note is not null || !HasContents)
        {
            return;
        }

        var changed = Whole.SetContentsLevels(levels);
        if (!ReferenceEquals(changed, Whole))
        {
            var (updated, map) = RefreshContents(changed);
            Commit(null, updated, Caret is { } caret ? map(caret) : null, Anchor is { } anchor ? map(anchor) : null, null);
        }
    }

    /// <summary>Vuelve a calcular las entradas y los números de página de las tablas de contenido.</summary>
    public void UpdateContents()
    {
        if (_story is not null || _note is not null || !HasContents)
        {
            return;
        }

        var (updated, map) = RefreshContents(Whole);
        Commit(null, updated, Caret is { } caret ? map(caret) : null, Anchor is { } anchor ? map(anchor) : null, null);
    }

    /// <summary>
    /// Las tablas de contenido al día: las entradas, sus páginas ya maquetadas y los marcadores de los títulos a los que
    /// llevan. En un documento con los campos al día lo hace la maquetación.
    /// </summary>
    private (Document Document, Func<TextPosition, TextPosition> Map) RefreshContents(Document document)
    {
        if (document.LiveFields)
        {
            return (document, p => p);
        }

        var (counted, first) = Fields.Update(document, contentsOnly: true);
        var pages = PageLayout.Paginate(counted, _cache);
        var (numbered, second) = Fields.Update(counted, PageOf(pages), contentsOnly: true);
        return (Fields.WithContentsMarks(numbered), p => second(first(p)));
    }
}
