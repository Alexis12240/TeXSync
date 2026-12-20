namespace TeXSync.Formats.Docx;

internal static class WordNames
{
    public const string Main = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>Espacio de nombres de los identificadores de relación (<c>r:id</c>).</summary>
    public const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public const string HeaderRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/header";

    public const string FooterRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer";

    public const string HeaderContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml";

    public const string FooterContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml";

    public const string OfficeDocumentRelationship =
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";

    public const string StrictOfficeDocumentRelationship =
        "http://purl.oclc.org/ooxml/officeDocument/relationships/officeDocument";
}
