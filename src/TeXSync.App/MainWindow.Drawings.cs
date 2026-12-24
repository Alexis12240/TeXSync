using Avalonia.Threading;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.App;

// Los dibujos de LaTeX que faltan se hacen aparte, sin parar a quien escribe, y se ponen en las páginas cuando están.
public partial class MainWindow
{
    private readonly DispatcherTimer _drawingTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _drawing;

    private void BuildDrawings()
    {
        _drawingTimer.Tick += async (_, _) =>
        {
            _drawingTimer.Stop();
            await DrawAsync();
        };
        Pages.DocumentChanged += (_, _) => ScheduleDrawings();
    }

    /// <summary>Hay LaTeX nuevo o más paquetes: los dibujos que no salieron se intentan otra vez.</summary>
    private void RetryDrawings()
    {
        LatexDrawings.ForgetFailures();
        ScheduleDrawings();
    }

    /// <summary>Antes de guardar en otro formato: hacerlos puede tardar, y la ventana no se para mientras tanto.</summary>
    private async Task FinishDrawingsAsync(Document document)
    {
        while (_drawing)
        {
            await Task.Delay(100);
        }

        if (TexDrawings.IsAvailable && !LatexDrawings.Pending(document).IsEmpty)
        {
            Status.Text = "Haciendo los dibujos con LaTeX…";
            await Task.Run(() => TexDrawings.Draw(document, Path.GetDirectoryName(LatexFile.PathOf(document))));
        }
    }

    private void ScheduleDrawings()
    {
        _drawingTimer.Stop();
        if (_pdf is null && Pages.Document is { } document && (LatexDrawings.IsStale(document) || !LatexDrawings.Pending(document).IsEmpty))
        {
            _drawingTimer.Start();
        }
    }

    /// <summary>Hace los dibujos que falten y los enseña.</summary>
    internal async Task DrawAsync()
    {
        if (_drawing || _pdf is not null || Pages.Document is not { } document)
        {
            return; // Al acabar los de ahora se mira si faltan más.
        }

        var pending = LatexDrawings.Pending(document).Length;
        if (pending > 0)
        {
            if (!TexDrawings.IsAvailable)
            {
                Status.Text = "Este documento tiene dibujos que necesitan LaTeX, y no está instalado. Se descarga en Configuración, LaTeX.";
            }
            else
            {
                _drawing = true;
                Status.Text = pending == 1 ? "Haciendo un dibujo con LaTeX…" : $"Haciendo {pending} dibujos con LaTeX…";
                try
                {
                    await Task.Run(() => TexDrawings.Draw(document, Path.GetDirectoryName(LatexFile.PathOf(document))));
                }
                finally
                {
                    _drawing = false;
                }

                ShowStatus();
            }
        }

        ShowDrawings();
    }

    /// <summary>Vuelve a leer el código, ya con sus dibujos. No es un cambio: el documento sigue guardado si lo estaba.</summary>
    private void ShowDrawings()
    {
        if (_codePending || _pdf is not null || Pages.Document is not { } document)
        {
            return; // Al leer lo que se está escribiendo salen también.
        }

        var path = _file?.DocumentPath;
        if (LatexDrawings.IsStale(document) && LatexCode.Apply(document, LatexCode.Of(document, path, DocumentFile.Painter), path, DocumentFile.Painter) is { } read)
        {
            var edited = Edited;
            _starts = LatexCode.BlockStarts(read);
            _fromCode = true;
            try
            {
                Pages.Refresh(read);
            }
            finally
            {
                _fromCode = false;
            }

            if (!edited)
            {
                _saved = Pages.Document;
                _autoSave.Stop();
                ShowStatus();
            }
        }

        ScheduleDrawings();
    }
}
