using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using TeXSync.Distribution;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Exportar a PDF e Imprimir, en el panel Archivo. Los dos salen de las mismas páginas que se ven: imprimir es
/// mandar ese PDF a la impresora con lo que el sistema ofrece, sin un controlador de impresión propio.
/// </summary>
public sealed partial class MainWindow
{
    private async void ExportPdf()
    {
        if (Pages.Document is not { } document || await AskForOriginalAsync() is not { } original)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar a PDF",
            DefaultExtension = "pdf",
            SuggestedFileName = Path.GetFileNameWithoutExtension(_name),
            FileTypeChoices = [DocumentFile.PdfFiles],
        });
        if (file is null)
        {
            return;
        }

        try
        {
            var title = Path.GetFileNameWithoutExtension(_name);
            using var buffer = new MemoryStream();
            var pages = await PdfExport.WriteAsync(document, buffer, title);
            var bytes = original ? PdfOriginal.Into(buffer.ToArray(), document, title) : buffer.ToArray();
            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
            Status.Text = $"Exportado a {file.Name}: {pages} {(pages == 1 ? "página" : "páginas")}{(original ? ", con su original dentro" : string.Empty)}.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo exportar: {FileErrors.Explain(exception, file.TryGetLocalPath())}";
        }
    }

    /// <summary>
    /// Imprimir (Ctrl+P): el cuadro Imprimir elige impresora, copias, páginas, caras y páginas por hoja, con la vista
    /// previa al lado; esas hojas van a un PDF temporal que se manda a la impresora con lo que ofrece el sistema
    /// (<see cref="Printers"/>). A doble cara a mano, primero salen las caras de delante y, tras voltear las hojas, los dorsos.
    /// </summary>
    private async void Print()
    {
        if (!HasContent)
        {
            return;
        }

        var (printers, preferred) = Printers.List();
        var pages = _pdf is { } pdf ? PrintPages.Of(pdf) : PrintPages.Of(Pages.Document!);
        var dialog = new PrintDialog(printers, preferred, pages, Math.Max(_pdf?.ShownPage ?? Pages.CaretPage, 1), Printers.CanDuplex);
        if (await dialog.ShowDialog<PrintChoice?>(this) is not { } choice)
        {
            FocusText();
            return;
        }

        var title = Path.GetFileNameWithoutExtension(_name);
        var sheets = pages.Arrange(choice.Pages, choice.PerSheet);
        try
        {
            if (_pdf is { } own && choice.PerSheet == 1 && (choice.Sides != PrintSides.Manual || sheets.Count == 1))
            {
                // Las páginas del archivo, tal cual: el texto se imprime como texto.
                var whole = choice.Pages is null ? own.Save() : own.Extract([.. choice.Pages.Select(p => p + 1)]) ?? own.Save();
                var path = TemporaryPath(title, null);
                await File.WriteAllBytesAsync(path, whole);
                Status.Text = Printers.Send(path, choice.Printer, choice.Copies, choice.Sides == PrintSides.Both);
            }
            else if (choice.Sides == PrintSides.Manual && sheets.Count > 1)
            {
                var (fronts, backs) = PrintSheet.ManualDuplex(sheets, choice.Copies);
                Status.Text = Printers.Send(await TemporaryPdf(fronts, title, "delante"), choice.Printer, 1);
                if (await AskToTurnSheetsAsync())
                {
                    Status.Text = Printers.Send(await TemporaryPdf(backs, title, "dorso"), choice.Printer, 1);
                }
            }
            else
            {
                Status.Text = Printers.Send(await TemporaryPdf(sheets, title, null), choice.Printer, choice.Copies, choice.Sides == PrintSides.Both);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Status.Text = $"No se pudo imprimir: {SystemErrors.Reason(exception)}";
        }

        FocusText();
    }

    /// <summary>Escribe las hojas en un PDF de la carpeta temporal y devuelve su ruta.</summary>
    private static async Task<string> TemporaryPdf(IReadOnlyList<PrintSheet> sheets, string title, string? part)
    {
        var path = TemporaryPath(title, part);
        await using var stream = File.Create(path);
        await PdfExport.WriteAsync(sheets, stream, title);
        return path;
    }

    private static string TemporaryPath(string title, string? part)
    {
        var path = Path.Combine(Path.GetTempPath(), "TeXSync", title + (part is null ? string.Empty : $" ({part})") + ".pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>Pausa de la impresión manual a doble cara: verdadero para imprimir los dorsos.</summary>
    private async Task<bool> AskToTurnSheetsAsync() =>
        await Prompt.ChooseAsync(this, "Cuando termine de imprimir la primera cara, saca las hojas, voltéalas y vuelve a ponerlas en la bandeja.", "Luego pulsa Continuar para imprimir la otra cara.", [("Continuar", true)]) == true;

    /// <summary>¿Lleva el PDF su original? <c>null</c>: no exportar.</summary>
    private async Task<bool?> AskForOriginalAsync()
    {
        if (Settings.PdfOriginal != PdfOriginalChoice.Ask)
        {
            return Settings.PdfOriginal == PdfOriginalChoice.Always;
        }

        var always = new CheckBox { Content = "Hacer siempre lo mismo" };
        var answer = await Prompt.ChooseAsync(this, "¿Guardar el original dentro del PDF?", "Así se puede volver a editar completo desde el mismo PDF. Pesa un poco más, y quien lo reciba también puede abrir el original.", [("Con su original", true), ("Solo el PDF", false)], always);
        if (answer is { } chosen && always.IsChecked == true)
        {
            Settings.PdfOriginal = chosen ? PdfOriginalChoice.Always : PdfOriginalChoice.Never;
        }

        return answer;
    }
}
