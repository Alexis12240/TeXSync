using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Las tablas de contenido de un documento que no está abierto en una vista.</summary>
public static class ContentsTables
{
    /// <summary>El documento con sus tablas al día: los títulos y la página de cada uno, para lo que hay que maquetarlo.</summary>
    public static Document Update(Document document)
    {
        var editor = new DocumentEditor(document);
        editor.UpdateContents();
        return editor.Whole;
    }
}
