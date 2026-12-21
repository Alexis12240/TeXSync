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
        var now = DateTimeOffset.UtcNow;
        return Editing.Revision(kind, Author, new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero));
    }

    private bool Tracking => Whole.TrackRevisions;

    /// <summary>Borra con control de cambios la selección; el cursor queda tras lo eliminado.</summary>
    private (Document Document, TextPosition Caret) TrackedDelete(Document document, TextPosition from, TextPosition to) =>
        document.TrackDelete(from, to, NewRevision(Wrapper.Deletion));

    /// <summary>Retroceso con control de cambios: marca el carácter anterior; al principio del párrafo solo retrocede.</summary>
    private (Document Document, TextPosition Caret) TrackedBackspace(Document document, TextPosition at)
    {
        if (at.Offset > 0)
        {
            var from = at with { Offset = at.Offset - 1 };
            return (document.TrackDelete(from, at, NewRevision(Wrapper.Deletion)).Document, from);
        }

        var previous = Document.StoryParagraphs(at.Paragraph).TakeWhile(p => p != at.Paragraph).LastOrDefault();
        return (document, previous is null ? at : new TextPosition(previous, document.BlockAt(previous).PlainText.Length));
    }

    /// <summary>Supr con control de cambios: marca el carácter siguiente; al final del párrafo solo avanza.</summary>
    private (Document Document, TextPosition Caret) TrackedDeleteForward(Document document, TextPosition at)
    {
        if (at.Offset < document.BlockAt(at.Paragraph).PlainText.Length)
        {
            return TrackedDelete(document, at, at with { Offset = at.Offset + 1 });
        }

        var next = Document.StoryParagraphs(at.Paragraph).SkipWhile(p => p != at.Paragraph).Skip(1).FirstOrDefault();
        return (document, next is null ? at : new TextPosition(next, 0));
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
