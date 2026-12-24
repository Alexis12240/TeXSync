using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Marcadores y referencias cruzadas en el cuerpo.</summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Pone un marcador sobre lo seleccionado (o en el cursor).</summary>
    public void AddBookmark(string name)
    {
        if (_story is not null || _note is not null || Caret is not { } caret)
        {
            return;
        }

        var anchor = Anchor ?? caret;
        Commit(null, Document.AddBookmark(anchor, caret, name), caret, Anchor, null);
    }

    public void RemoveBookmark(string name)
    {
        if (_story is null && _note is null)
        {
            Commit(null, Document.RemoveBookmark(name), Caret, Anchor, null);
        }
    }

    /// <summary>Inserta una referencia cruzada en el cursor, ya con su texto o su página.</summary>
    public void InsertCrossReference(ReferenceChoice choice, ReferenceShows shows)
    {
        if (_story is not null || _note is not null || Caret is not { } caret)
        {
            return;
        }

        var (document, after) = Document.InsertCrossReference(HasSelection && Anchor!.Value < caret ? Anchor.Value : caret, choice, shows, PageOf(Pages));
        Commit(null, document, after, null, null);
    }
}
