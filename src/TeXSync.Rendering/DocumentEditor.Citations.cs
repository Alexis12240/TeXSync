using System.Collections.Immutable;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Citas y bibliografía: insertarlas, y cambiar las fuentes o el estilo, que recompone todas.</summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Inserta una cita en el cursor (en el cuerpo o en una nota), en lugar de lo seleccionado.</summary>
    public void InsertCitation(CitationRequest request)
    {
        if (_story is not null || Caret is not { } caret)
        {
            return;
        }

        var at = HasSelection ? (Anchor!.Value < caret ? Anchor.Value : caret) : caret;
        var document = Document;
        if (HasSelection)
        {
            (document, at) = document.Delete(Anchor!.Value < caret ? Anchor.Value : caret, Anchor.Value < caret ? caret : Anchor.Value);
        }

        if (_note is not null)
        {
            // En una nota se compone con las obras de todo el documento.
            var (cited, after) = (document with { Works = Whole.Works, CitationStyle = Whole.CitationStyle }).InsertCitation(at, request);
            Commit(null, cited with { Works = Document.Works, CitationStyle = Document.CitationStyle }, after, null, null);
            Recompose();
            return;
        }

        var (inserted, caretAfter) = document.InsertCitation(at, request);
        Commit(null, inserted, caretAfter, null, null);
    }

    /// <summary>Inserta la bibliografía en el cursor del cuerpo.</summary>
    public void InsertBibliography(string title)
    {
        if (_story is not null || _note is not null || Caret is not { } caret)
        {
            return;
        }

        var (document, after) = Document.InsertBibliography(HasSelection && Anchor!.Value < caret ? Anchor.Value : caret, title);
        Commit(null, document, after, null, null);
    }

    /// <summary>Las fuentes del documento cambian: se recomponen citas y bibliografía.</summary>
    public void SetWorks(ImmutableArray<Work> works) => ChangeWhole(Whole.WithWorks(works));

    /// <summary>Otro estilo de citas: se recomponen todas.</summary>
    public void SetCitationStyle(CitationStyle style) => ChangeWhole(Whole.WithCitationStyle(style));

    /// <summary>Recompone las citas de todo el documento (las de las notas incluidas) tras un cambio en una parte.</summary>
    private void Recompose() => ChangeWhole(Fields.UpdateCitations(Whole), undoable: false);

    /// <summary>Un cambio de todo el documento que deja el cursor donde estaba.</summary>
    private void ChangeWhole(Document whole, bool undoable = true)
    {
        if (ReferenceEquals(whole, Whole))
        {
            return;
        }

        if (undoable)
        {
            PushUndo(Snapshot());
            _redo.Clear();
            _lastEdit = null;
        }

        Apply(new State(whole, _story, Caret, Anchor, null, _note));
    }
}
