namespace TeXSync.Conversion;

/// <summary>Formatos entre los que convierte el motor. Un PDF se lee como documento; escribirlo es exportar sus páginas.</summary>
public enum FileFormat
{
    Word,
    PowerPoint,
    Latex,
    Pdf,
    Markdown,
    Html,
    Rtf,

    /// <summary>Texto sin formato.</summary>
    Text,
}
