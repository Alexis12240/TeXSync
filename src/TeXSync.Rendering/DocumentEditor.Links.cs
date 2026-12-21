using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Vínculos: insertarlos o cambiarlos (Ctrl+K), quitarlos y seguirlos.</summary>
internal sealed partial class DocumentEditor
{
    /// <summary>
    /// Lo que mostraría el cuadro Insertar vínculo: el texto seleccionado (o el del vínculo del cursor), a dónde lleva
    /// y si ese texto se puede cambiar (no, si la selección ocupa varios párrafos).
    /// </summary>
    public (string Text, string Target, bool TextEditable)? LinkDraft()
    {
        if (Caret is not { } caret)
        {
            return null;
        }

        var range = LinkRange();
        if (range is not var (start, to))
        {
            return (string.Empty, string.Empty, true);
        }

        var target = Document.LinkAt(start) is { } link && link.From <= start && link.To >= to ? link.Target : string.Empty;
        return (Document.TextBetween(start, to), target, start.Paragraph == to.Paragraph);
    }

    /// <summary>
    /// Pone el vínculo a la selección o al vínculo del cursor; sin ninguno, escribe <paramref name="text"/> (o la
    /// dirección) y lo convierte en vínculo. Si el texto cambió, lo sustituye.
    /// </summary>
    public void SetLink(string? text, string target)
    {
        if (Caret is not { } caret || string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        var document = Document;
        TextPosition start, to;
        if (LinkRange() is var (first, last))
        {
            (start, to) = (first, last);
            if (start.Paragraph == to.Paragraph && !string.IsNullOrEmpty(text) && text != document.TextBetween(start, to))
            {
                (document, var at) = document.Delete(start, to);
                (document, to) = document.InsertText(at, text);
                start = at;
            }
        }
        else
        {
            start = caret;
            (document, to) = document.InsertText(caret, string.IsNullOrEmpty(text) ? target.Trim() : text);
        }

        Commit(null, document.SetLink(start, to, target), to, null, null);
    }

    /// <summary>Quita los vínculos de la selección o el del cursor, dejando el texto.</summary>
    public void RemoveLink()
    {
        if (LinkRange() is var (start, to) && (HasSelection || Document.LinkAt(Caret!.Value) is not null))
        {
            Commit(null, Document.RemoveLink(start, to), Caret, Anchor, null);
        }
    }

    /// <summary>A dónde lleva el vínculo del cursor, si está en uno.</summary>
    public string? LinkAtCaret() => Caret is { } caret ? Document.LinkAt(caret)?.Target : null;

    /// <summary>A dónde lleva el vínculo bajo un punto de una página, para seguirlo con Ctrl+clic.</summary>
    public string? LinkAtPoint(int page, Point point)
    {
        if (CharAt(page, point) is not { } at || Document.LinkAt(at) is not var (start, to, target))
        {
            return null;
        }

        // CharAt da la posición más cercana: el clic tiene que caer en el texto del vínculo, no a su lado.
        return at > start && at < to || at == start ? target : null;
    }

    /// <summary>Lleva el cursor al marcador del documento con ese nombre. Falso si no existe.</summary>
    public bool GoToBookmark(string name)
    {
        foreach (var path in Document.Paragraphs())
        {
            var offset = 0;
            foreach (var inline in Document.ParagraphAt(path).Inlines)
            {
                if (inline is Bookmark { IsEnd: false } mark && mark.Name == name)
                {
                    CloseHeaderFooter();
                    SetCaret(new TextPosition(path, offset), extend: false);
                    return true;
                }

                offset += inline.PlainText.Length;
            }
        }

        return false;
    }

    /// <summary>Tramo al que se aplica un vínculo: la selección o, sin ella, el vínculo del cursor.</summary>
    private (TextPosition From, TextPosition To)? LinkRange()
    {
        if (Caret is not { } caret)
        {
            return null;
        }

        if (HasSelection)
        {
            var anchor = Anchor!.Value;
            return anchor < caret ? (anchor, caret) : (caret, anchor);
        }

        return Document.LinkAt(caret) is var (start, to, _) ? (start, to) : null;
    }
}
