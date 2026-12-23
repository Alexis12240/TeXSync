namespace TeXSync.Formats.OpenXml;

/// <summary>Nombres comunes a los formatos de Office: los espacios de nombres y los tipos de relación que usan todos.</summary>
internal static class OfficeNames
{
    /// <summary>Espacio de nombres de los identificadores de relación (<c>r:id</c>).</summary>
    public const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>DrawingML: formas, colores y texto de dibujo.</summary>
    public const string Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";

    public const string OfficeDocumentRelationship =
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";

    public const string StrictOfficeDocumentRelationship =
        "http://purl.oclc.org/ooxml/officeDocument/relationships/officeDocument";
}
