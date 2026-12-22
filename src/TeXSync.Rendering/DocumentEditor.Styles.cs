using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Crear y modificar estilos de párrafo desde la galería, como en Word. Solo con el cursor en el cuerpo.</summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Un estilo de párrafo del documento tal como está definido, sin el formato directo de ningún párrafo.</summary>
    public ParagraphStyle? StyleById(string? id) =>
        id is not null && Document.Styles.Paragraphs.TryGetValue(id, out var style) ? style : null;

    /// <summary>Modifica un estilo (y lo que heredan de él los basados en él).</summary>
    public void ModifyStyle(ParagraphStyle style)
    {
        if (_story is not null || _note is not null)
        {
            return;
        }

        var changed = Document.ModifyStyle(style);
        if (!ReferenceEquals(changed, Document))
        {
            Commit(null, changed, Caret, Anchor, null);
        }
    }

    /// <summary>Crea un estilo con el formato del párrafo del cursor y se lo aplica a los párrafos seleccionados.</summary>
    public string? CreateStyleFromSelection(string name)
    {
        if (_story is not null || _note is not null || Caret is not { } caret)
        {
            return null;
        }

        var paragraph = Document.ParagraphAt(caret.Paragraph);
        var (document, id) = Document.CreateStyle(name, Document.StyleOf(paragraph), paragraph.StyleId);
        Commit(null, document.SetStyle(Anchor ?? caret, caret, id), Caret, Anchor, null);
        return id;
    }

    /// <summary>Actualizar el estilo para que coincida con la selección: el del párrafo del cursor toma su formato.</summary>
    public void UpdateStyleToMatchSelection()
    {
        if (_story is null && _note is null && Caret is { } caret)
        {
            var paragraph = Document.ParagraphAt(caret.Paragraph);
            if ((paragraph.StyleId ?? Document.Styles.DefaultParagraph.Id) is { } id && StyleById(id) is { } style)
            {
                ModifyStyle(Document.StyleOf(paragraph) with { Id = id, Name = style.Name, BasedOn = style.BasedOn, Quick = style.Quick, Priority = style.Priority });
            }
        }
    }
}
