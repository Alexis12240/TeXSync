using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Las notas del orador: se escriben bajo la diapositiva que se ve y se guardan con ella.</summary>
public sealed partial class MainWindow
{
    /// <summary>La diapositiva de las notas que se ven, desde 0.</summary>
    private int _notesSlide = -1;

    /// <summary>El cambio viene del cuadro de las notas, así que no hay que volver a ponerlo en él.</summary>
    private bool _writingNotes;

    private void BuildNotes()
    {
        NotesButton.Click += (_, _) => Settings.SpeakerNotes = NotesButton.IsChecked == true;
        NotesBox.TextChanged += (_, _) => WriteNotes();

        // Las notas se deshacen con el resto del documento; el historial del cuadro mezclaría las de varias diapositivas.
        NotesBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.Z or Key.Y)
            {
                if (e.Key == Key.Z && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    Pages.Undo();
                }
                else
                {
                    Pages.Redo();
                }

                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        Pages.DocumentChanged += (_, _) => SyncNotes();
        Pages.SelectionChanged += (_, _) => SyncNotes();
        Pages.ShownPageChanged += (_, _) => SyncNotes();
        Pages.ZoomChanged += (_, _) => FitNotes();

        // Con poca altura quedan en un renglón: la diapositiva es lo que se edita.
        ((Control)NotesPane.Parent!).SizeChanged += (_, e) => NotesPane.Height = e.NewSize.Height < 420 ? 40 : 88;
    }

    private string Written() => (NotesBox.Text ?? string.Empty).ReplaceLineEndings("\n");

    /// <summary>
    /// Guarda en la diapositiva lo que se ha escrito. Antes lleva a ella el cursor del documento, que puede estar en otra: así
    /// ni escribir ni deshacer cambian la que se ve.
    /// </summary>
    private void WriteNotes()
    {
        if (_writingNotes || _notesSlide < 0 || Pages.Document is not { } document || Written() == document.NotesOf(_notesSlide))
        {
            return;
        }

        _writingNotes = true;
        if (Pages.CaretPage != _notesSlide + 1)
        {
            Pages.GoToSlide(_notesSlide);
        }

        Pages.SetNotes(_notesSlide, Written());
        _writingNotes = false;
    }

    /// <summary>Muestra u oculta las notas; la diapositiva se ajusta al sitio que queda.</summary>
    private void ShowNotes()
    {
        SyncNotes();
        if (Pages.HasSlides && Views.Mode == ViewMode.Edit)
        {
            Dispatcher.UIThread.Post(FitSlide, DispatcherPriority.Loaded);
        }
    }

    /// <summary>Pone las notas de la diapositiva que se ve.</summary>
    private void SyncNotes()
    {
        if (_writingNotes)
        {
            return;
        }

        var shown = Settings.SpeakerNotes && Pages.HasSlides && ReferenceEquals(MainHost.Child, Pages);
        _notesSlide = shown ? Pages.ShownPage - 1 : -1; // Antes que el texto: lo que se pone no es de otra diapositiva.
        NotesPane.IsVisible = shown;
        if (!shown || Pages.Document is not { } document)
        {
            return;
        }

        FitNotes();
        if (document.NotesOf(_notesSlide) is var notes && Written() != notes)
        {
            NotesBox.Text = notes;
        }
    }

    /// <summary>Las notas, tan anchas como la diapositiva.</summary>
    private void FitNotes()
    {
        if (NotesPane.IsVisible && Pages.Document is { } document && _notesSlide >= 0)
        {
            NotesPane.MaxWidth = Math.Max(320, document.PageOf(_notesSlide).Width.Inches * 96 * Pages.Zoom);
        }
    }
}
