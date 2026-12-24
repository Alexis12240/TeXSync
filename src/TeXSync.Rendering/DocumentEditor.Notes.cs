using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Notas al pie y al final, como en Word: Insertar nota (Ctrl+Alt+F o Ctrl+Alt+D) pone la llamada en el cursor y lleva
/// a su texto, al pie de la página o al final; un clic en el texto de una nota entra en ella y uno fuera vuelve al
/// cuerpo. Su texto se edita con las mismas operaciones que el cuerpo, sobre <see cref="Editing.NoteDocument"/>.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Nota cuyo texto se edita; <c>null</c> en el cuerpo o en un encabezado o pie.</summary>
    private Note? _note;

    /// <summary>Se está editando el texto de una nota.</summary>
    public bool InNote => _note is not null;

    /// <summary>
    /// Inserta una nota en el cursor del cuerpo y pasa a escribir su texto. En un encabezado, un pie o otra nota no
    /// hay notas, como en Word.
    /// </summary>
    /// <param name="atEnd">Nota al final del documento; si no, al pie de la página.</param>
    public void InsertNote(bool atEnd)
    {
        if (_story is not null || _note is not null || Caret is not { } caret)
        {
            return;
        }

        var at = HasSelection ? (Anchor!.Value > caret ? Anchor.Value : caret) : caret;
        var (document, note) = Document.InsertNote(at, atEnd);
        Commit(null, document, at with { Offset = at.Offset + note.PlainText.Length }, null, null);
        if (FindNote(Whole, note) is { } placed)
        {
            EnterNote(placed);
        }
    }

    /// <summary>Formato, comienzo y reinicio de los números de las notas, en todo el documento o en la sección del cursor.</summary>
    public void SetNoteNumbering(bool atEnd, NoteNumbering numbering, bool everywhere)
    {
        var changed = Whole.SetNoteNumbering(atEnd, numbering, everywhere, CurrentSection);
        if (ReferenceEquals(changed, Whole))
        {
            return;
        }

        PushUndo(Snapshot());
        _lastEdit = null;
        Apply(Snapshot() with { Document = changed });
    }

    /// <summary>Pasa a editar el texto de una nota del documento, con el cursor al final.</summary>
    public void EnterNote(Note note)
    {
        if (ReferenceEquals(note, _note))
        {
            return;
        }

        _bodyCaret = _note is null && _story is null ? Caret : _bodyCaret;
        _lastEdit = null;
        var text = Whole.NoteDocument(note);
        var last = text.Paragraphs().LastOrDefault() ?? BlockPath.Top(0);
        Apply(new State(Whole, null, new TextPosition(last, text.BlockAt(last).PlainText.Length), null, null, note));
    }

    /// <summary>Vuelve al cuerpo, con el cursor donde estaba.</summary>
    public void CloseNote()
    {
        if (_note is null)
        {
            return;
        }

        _lastEdit = null;
        Apply(new State(Whole, null, _bodyCaret, null, null));
    }

    /// <summary>Nota cuyo texto está bajo un punto de una página, o <c>null</c>.</summary>
    private Note? NoteAt(int page, Point point)
    {
        if (page < 0 || page >= Pages.Length)
        {
            return null;
        }

        foreach (var notes in Pages[page].Items.OfType<NotesPrimitive>())
        {
            foreach (var (note, start, count) in notes.Owners)
            {
                var items = notes.Items.Skip(start).Take(count).ToList();
                if (items.Count == 0)
                {
                    continue;
                }

                // Toda la anchura de la columna: un clic a la derecha de una línea corta también es de esa nota.
                var top = items.Min(i => i.Bounds.Top);
                var bottom = items.Max(i => i.Bounds.Bottom);
                if (point.Y >= top && point.Y <= bottom && point.X >= notes.Box.Left - 24 && point.X <= notes.Box.Right + 24)
                {
                    return note;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Antes de un clic: en el texto de una nota entra en ella; editando una, fuera de su texto vuelve al cuerpo. Los
    /// encabezados y pies tienen su propio modo, que manda.
    /// </summary>
    private void SwitchNoteAt(int page, Point point)
    {
        if (_story is not null)
        {
            return;
        }

        var under = NoteAt(page, point);
        if (under is not null)
        {
            EnterNote(under);
        }
        else if (_note is not null)
        {
            CloseNote();
        }
    }

    /// <summary>La nota por identidad en el documento, o <c>null</c>.</summary>
    private static Note? FindNote(Document document, Note note) =>
        document.Notes().Select(n => n.Note).FirstOrDefault(n => ReferenceEquals(n, note));

    /// <summary>
    /// La misma nota tras maquetar (los campos pueden rehacer el párrafo que la llama): por identidad o, si no, la que
    /// ocupa el mismo lugar entre las notas.
    /// </summary>
    private static Note? SameNote(Document before, Document after, Note note)
    {
        if (FindNote(after, note) is { } same)
        {
            return same;
        }

        var index = before.Notes().Select(n => n.Note).ToList().FindIndex(n => ReferenceEquals(n, note));
        var notes = after.Notes().Select(n => n.Note).ToList();
        return index >= 0 && index < notes.Count ? notes[index] : null;
    }
}
