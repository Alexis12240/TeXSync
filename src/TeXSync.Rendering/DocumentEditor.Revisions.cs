using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Control de cambios: con él activado, escribir deja inserciones y borrar deja eliminaciones a nombre de
/// <see cref="Author"/>; los cambios se recorren y se aceptan o rechazan uno a uno o todos a la vez, como en Word.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Quién firma los cambios nuevos.</summary>
    public string? Author { get; set; }

    /// <summary>Control de cambios del documento (se guarda con él, como en Word).</summary>
    public bool TrackChanges
    {
        get => Whole.TrackRevisions;
        set
        {
            CloseHeaderFooter();
            if (value != Document.TrackRevisions)
            {
                Commit(null, Document with { TrackRevisions = value }, Caret, Anchor, SelectedImage);
            }
        }
    }

    /// <summary>Revisión nueva; con la fecha al minuto, para que lo escrito seguido quede en un solo cambio.</summary>
    private Wrapper NewRevision(string kind)
    {
        var now = DateTimeOffset.Now;
        return Editing.Revision(kind, Author, new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Offset));
    }

    private bool Tracking => Whole.TrackRevisions;

    /// <summary>Con control de cambios, marca lo que cambió de formato entre el documento actual y <paramref name="changed"/>.</summary>
    private Document TrackFormat(Document changed, TextPosition from, TextPosition to) =>
        Tracking ? changed.MarkFormatChanges(Document, from, to, NewRevision(Wrapper.Formatting)) : changed;

    /// <summary>Borra con control de cambios la selección; el cursor queda tras lo eliminado.</summary>
    private (Document Document, TextPosition Caret) TrackedDelete(Document document, TextPosition from, TextPosition to) =>
        document.TrackDelete(from, to, NewRevision(Wrapper.Deletion));

    /// <summary>
    /// Retroceso con control de cambios: marca el carácter anterior. Al principio del párrafo marca como eliminado el
    /// final del anterior (o lo quita, si lo insertó el mismo autor) y retrocede.
    /// </summary>
    private (Document Document, TextPosition Caret) TrackedBackspace(Document document, TextPosition at)
    {
        if (at.Offset > 0)
        {
            var from = at with { Offset = TextElements.Erased(document.BlockAt(at.Paragraph).PlainText, at.Offset) };
            return (document.TrackDelete(from, at, NewRevision(Wrapper.Deletion)).Document, from);
        }

        var previous = Document.StoryParagraphs(at.Paragraph).TakeWhile(p => p != at.Paragraph).LastOrDefault();
        if (previous is null)
        {
            return (document, at);
        }

        var end = new TextPosition(previous, document.BlockAt(previous).PlainText.Length);
        return previous.SameContainer(at.Paragraph) && previous.Index == at.Paragraph.Index - 1
            ? (document.TrackDeleteMark(previous, NewRevision(Wrapper.Deletion)), end)
            : (document, end);
    }

    /// <summary>
    /// Supr con control de cambios: marca el carácter siguiente. Al final del párrafo marca como eliminado su final (o lo
    /// quita, si lo insertó el mismo autor) y avanza.
    /// </summary>
    private (Document Document, TextPosition Caret) TrackedDeleteForward(Document document, TextPosition at)
    {
        var text = document.BlockAt(at.Paragraph).PlainText;
        if (at.Offset < text.Length)
        {
            return TrackedDelete(document, at, at with { Offset = TextElements.After(text, at.Offset) });
        }

        var next = Document.StoryParagraphs(at.Paragraph).SkipWhile(p => p != at.Paragraph).Skip(1).FirstOrDefault();
        if (next is null)
        {
            return (document, at);
        }

        if (!next.SameContainer(at.Paragraph) || next.Index != at.Paragraph.Index + 1)
        {
            return (document, new TextPosition(next, 0));
        }

        var marked = document.TrackDeleteMark(at.Paragraph, NewRevision(Wrapper.Deletion));
        var joined = marked.ContainerOf(at.Paragraph).Length < document.ContainerOf(at.Paragraph).Length;
        return (marked, joined ? at : new TextPosition(next, 0));
    }

    /// <summary>Cambios del documento (o del encabezado, pie o nota que se edita), en orden de lectura.</summary>
    public IReadOnlyList<(Wrapper Revision, TextPosition From, TextPosition To)> AllRevisions()
    {
        if (!ReferenceEquals(_revisionsOf, Document))
        {
            (_revisionsOf, _revisions) = (Document, [.. Document.Revisions()]);
        }

        return _revisions;
    }

    private Document? _revisionsOf;
    private IReadOnlyList<(Wrapper Revision, TextPosition From, TextPosition To)> _revisions = [];

    /// <summary>El cambio bajo un punto de una página, para mostrar quién lo hizo, o <c>null</c>.</summary>
    public Wrapper? RevisionAt(int page, Avalonia.Point point)
    {
        if (page >= Pages.Length || AllRevisions().Count == 0)
        {
            return null;
        }

        foreach (var line in PageLines(page))
        {
            var path = new BlockPath(line.Path);
            foreach (var (revision, from, to) in AllRevisions())
            {
                if (from.Paragraph == path && line.BoundsOf(from.Offset, to.Offset).Any(box => box.Contains(point)))
                {
                    return revision;
                }
            }
        }

        return null;
    }

    /// <summary>Barras de cambio: una raya en el margen izquierdo a la altura de cada línea con un cambio, como en Word.</summary>
    public IEnumerable<Avalonia.Rect> RevisionBars(int page)
    {
        if (page >= Pages.Length || AllRevisions().Count == 0)
        {
            yield break;
        }

        var x = Math.Max(Pages[page].Content.Left - 12, 2);
        foreach (var line in PageLines(page))
        {
            var path = new BlockPath(line.Path);
            // Un final de párrafo cambiado marca la última línea de su párrafo.
            var boxes = AllRevisions().Where(r => r.From.Paragraph == path)
                .SelectMany(r => r.To.Paragraph == path ? line.BoundsOf(r.From.Offset, r.To.Offset)
                    : line.First <= r.From.Offset && r.From.Offset <= Math.Max(line.First, line.Last) ? [line.Bounds] : [])
                .ToList();
            if (boxes.Count > 0)
            {
                var (top, bottom) = (boxes.Min(b => b.Top), boxes.Max(b => b.Bottom));
                yield return new Avalonia.Rect(x, top, 1.5, bottom - top);
            }
        }
    }

    /// <summary>El cambio que contiene el cursor o lo toca, o <c>null</c>.</summary>
    public (Wrapper Revision, TextPosition From, TextPosition To)? RevisionAtCaret() =>
        Caret is { } caret && AllRevisions().FirstOrDefault(r => r.From <= caret && caret <= r.To) is { Revision: not null } found ? found : null;

    /// <summary>Selecciona el cambio siguiente (o el anterior) al cursor; devuelve <c>false</c> si no hay más.</summary>
    public bool GoToRevision(bool backward)
    {
        if (Caret is not { } caret)
        {
            return false;
        }

        var revisions = AllRevisions();
        var (from, to) = Anchor is { } anchor ? Ordered(anchor, caret) : (caret, caret);
        var found = backward ? revisions.LastOrDefault(r => r.To < from || (r.To == from && r.From < from)) : revisions.FirstOrDefault(r => r.From > to || (r.From == to && r.To > to && r.From != from));
        if (found.Revision is null)
        {
            return false;
        }

        SetCaret(found.From, extend: false);
        SetCaret(found.To, extend: true);
        return true;
    }

    /// <summary>
    /// Acepta o rechaza los cambios de la selección o, sin selección, el del cursor, y pasa al siguiente, como los
    /// botones Aceptar y Rechazar de Word.
    /// </summary>
    public void ResolveRevision(bool accept)
    {
        (TextPosition From, TextPosition To)? range = Selection() is ({ } a, { } b) && a != b ? Ordered(a, b)
            : RevisionAtCaret() is { } at ? (at.From, at.To)
            : null;
        if (range is not (var from, var to) || from == to)
        {
            GoToRevision(backward: false);
            return;
        }

        Commit(null, Document.ResolveRevisions(from, to, accept), from, null, null);
        GoToRevision(backward: false);
    }

    /// <summary>Acepta o rechaza todos los cambios.</summary>
    public void ResolveAllRevisions(bool accept)
    {
        var resolved = Document.ResolveAllRevisions(accept);
        Commit(null, resolved, Caret is { } caret && resolved.Paragraphs().Contains(caret.Paragraph) ? Clamp(resolved, caret) : resolved.Start(), null, null);
    }

    private static TextPosition Clamp(Document document, TextPosition at) =>
        at with { Offset = Math.Min(at.Offset, document.BlockAt(at.Paragraph).PlainText.Length) };
}
