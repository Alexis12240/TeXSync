namespace TeXSync.Interop;

public enum TsResultCode : uint
{
    Ok = 0,
    InvalidArg = 1,
    InternalError = 2,
    NotImplemented = 3,
    IoError = 4,
    InvalidDocument = 5,
    UnsupportedGlyph = 6,
    StaleRevision = 7,
    InvalidAcademicContent = 8,
    AcademicExportRequiresLatex = 9,
}

public sealed class TeXSyncNativeException : InvalidOperationException
{
    internal TeXSyncNativeException(TsResultCode resultCode) : base(resultCode switch
    {
        TsResultCode.IoError => "No se pudo acceder al archivo. Comprueba los permisos y si está abierto en otra aplicación.",
        TsResultCode.InvalidDocument => "El formato, contenido o tamaño del documento supera los límites del editor.",
        TsResultCode.UnsupportedGlyph => "Hay caracteres que la fuente de PDF no puede dibujar.",
        TsResultCode.StaleRevision => "El documento cambió. Vuelve a abrir la edición desde la versión actual.",
        TsResultCode.InvalidAcademicContent => "Revisa los datos y el formato del elemento. Las imágenes admiten PNG y JPEG de hasta 8 MB.",
        TsResultCode.AcademicExportRequiresLatex => "El formato de destino no admite todo el contenido. Exporta como Proyecto LaTeX para conservarlo.",
        _ => $"El núcleo devolvió el código {(uint)resultCode}.",
    }) => ResultCode = resultCode;

    public TsResultCode ResultCode { get; }
}
