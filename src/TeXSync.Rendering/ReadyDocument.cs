using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Un documento ya paginado para <see cref="DocumentView.Show"/>. Se crea en cualquier hilo y vale para una sola vista.
/// </summary>
public sealed class ReadyDocument
{
    private DocumentEditor? _editor;

    public ReadyDocument(Document document)
        : this(document, null)
    {
    }

    internal ReadyDocument(Document document, DocumentEditor? twin)
    {
        Document = document;
        _editor = new DocumentEditor(document, twin);
    }

    /// <summary>
    /// Lee ya las imágenes de las primeras páginas. Si no, se leen al dibujarlas, en el hilo de la ventana: con fotos o figuras
    /// grandes tarda, y el documento no aparece hasta entonces.
    /// </summary>
    public void ReadFirstPictures()
    {
        foreach (var page in _editor?.Pages.Take(2) ?? [])
        {
            foreach (var picture in page.Items.Concat(page.Header.Items).Concat(page.Footer.Items).OfType<ImagePrimitive>())
            {
                _ = picture.Bitmap;
            }
        }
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
