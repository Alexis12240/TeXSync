using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Un documento ya paginado para <see cref="DocumentView.Show"/>. Se crea en cualquier hilo y vale para una sola vista.
/// </summary>
public sealed class ReadyDocument
{
    private DocumentEditor? _editor;

    public ReadyDocument(Document document)
    {
        Document = document;
        _editor = new DocumentEditor(document);
    }

    /// <summary>El documento tal como se dio.</summary>
    public Document Document { get; }

    /// <summary>Se entrega una vez: dos vistas no pueden compartir el cursor ni el historial.</summary>
    internal DocumentEditor Take(bool readOnly)
    {
        var editor = _editor ?? throw new InvalidOperationException("Este documento ya se mostró en una vista.");
        _editor = null;
        editor.ReadOnly = readOnly;
        return editor;
    }
}
