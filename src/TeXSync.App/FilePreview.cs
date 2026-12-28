using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>Las primeras páginas de un documento, para enseñarlo sin abrirlo.</summary>
/// <param name="Sheets">Las primeras páginas; vacío si es un PDF.</param>
/// <param name="Picture">La primera página de un PDF, como PNG: tal cual es, sin deducir nada de él.</param>
/// <param name="Detail">Cuántas páginas o diapositivas tiene.</param>
internal sealed record FilePreview(IReadOnlyList<PrintSheet> Sheets, byte[]? Picture, string Detail)
{
    /// <summary>Con más, leerlo solo para enseñar su primera página tardaría demasiado.</summary>
    private const long LargestFile = 25_000_000;

    /// <summary>Lee las primeras páginas de un archivo; <c>null</c> si no se puede o es enorme. No necesita el hilo de la interfaz.</summary>
    /// <remarks>Nadie pidió abrirlo: falle lo que falle, solo se queda sin vista previa.</remarks>
    [SuppressMessage("Design", "CA1031", Justification = "Un archivo dañado puede fallar de cualquier manera.")]
    public static FilePreview? Read(string path)
    {
        try
        {
            if (new FileInfo(path).Length > LargestFile)
            {
                return null;
            }

            return DocumentFile.IsPdf(path)
                ? Pictures.ToPng(new Resource("application/pdf", File.ReadAllBytes(path))) is { } picture ? new FilePreview([], picture, "PDF") : null
                : Of(DocumentFile.Load(path));
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"Vista previa: {exception}");
            return null;
        }
    }

    /// <param name="most">Cuántas páginas se maquetan para enseñarlas, como mucho.</param>
    public static FilePreview Of(Document document, int most = 4)
    {
        var pages = PrintPages.Of(document);
        var slides = document.Kind == DocumentKind.Presentation;
        var detail = (slides, pages.Count) switch
        {
            (true, 1) => "1 diapositiva",
            (true, var count) => $"{count} diapositivas",
            (false, 1) => "1 página",
            (false, var count) => $"{count} páginas",
        };
        return new FilePreview(pages.Arrange([.. Enumerable.Range(0, most)], 1), null, detail);
    }
}
