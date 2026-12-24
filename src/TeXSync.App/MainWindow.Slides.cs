using Avalonia.Controls;
using Avalonia.Input;
using TeXSync.Formats.Pptx;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Presentaciones: crear una y añadir, duplicar, mover y quitar sus diapositivas.</summary>
public sealed partial class MainWindow
{
    private static int _newPresentations;

    /// <summary>Presentación nueva con una diapositiva de título.</summary>
    public void NewPresentation()
    {
        ShowNew(PptxFile.New(DocumentFile.Language), $"Presentación{++_newPresentations}");
    }

    /// <summary>Abre en otra ventana una copia sin guardar del documento convertida al otro tipo; este no cambia.</summary>
    public void ConvertKind()
    {
        if (Pages.Document is not { } document)
        {
            return;
        }

        var window = OpenWindow();
        window.Show(DocumentFile.Converted(document), null, Path.GetFileNameWithoutExtension(_name));
        window._saved = null; // Aún no está en ningún archivo.
        window.ShowStatus();
    }

    private void BuildSlideControls()
    {
        NewSlideButton.Click += (_, _) => Act(() => Pages.AddSlide());
        var menu = new LiveMenu
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Fill = items =>
            {
                MenuItem Command(string icon, string title, Action action, bool enabled = true)
                {
                    var item = Item(icon, title, null, action);
                    item.IsEnabled = enabled;
                    item.Click += (_, _) => Act(action);
                    return item;
                }

                items.Add(Heading("Nueva diapositiva"));
                foreach (var layout in Pages.Document?.SlideLayouts ?? [])
                {
                    items.Add(Command("\ue41b", layout.Name, () => Pages.AddSlide(layout)));
                }

                items.Add(new Separator());
                items.Add(Command("\ue5d8", "Mover hacia el principio", () => Pages.MoveSlide(-1), Pages.CaretPage > 1));
                items.Add(Command("\ue5db", "Mover hacia el final", () => Pages.MoveSlide(1), Pages.CaretPage < Pages.PageCount));
                var hidden = Pages.Document?.IsHidden(Pages.CaretPage - 1) == true;
                items.Add(Command(hidden ? "\ue8f4" : "\ue8f5", hidden ? "Mostrar al presentar" : "Ocultar al presentar", () => Pages.HideSlide(!hidden)));
            },
        };
        SlideMenuButton.Flyout = menu;
        DuplicateSlideButton.Click += (_, _) => Act(Pages.DuplicateSlide);
        RemoveSlideButton.Click += (_, _) => Act(Pages.RemoveSlide);
        PresentButton.Click += (_, _) => Present(fromStart: true);
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F5), Command = new Command(() => Present(fromStart: true)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F5, KeyModifiers.Shift), Command = new Command(() => Present(fromStart: false)) });
    }

    /// <summary>
    /// Presenta a pantalla completa desde la primera diapositiva (F5) o desde la que se ve (Mayús+F5). Al salir, el cursor
    /// queda en la última que se mostró. Un artículo no se presenta.
    /// </summary>
    internal SlideShowWindow? Present(bool fromStart)
    {
        if (Pages.Document is not { Kind: DocumentKind.Presentation } document)
        {
            return null;
        }

        var show = new SlideShowWindow(document, fromStart ? 0 : Math.Max(Pages.ShownPage - 1, 0)) { Position = Position, WindowStartupLocation = WindowStartupLocation.Manual };
        show.Closed += (_, _) =>
        {
            Pages.GoToSlide(show.Slides.Page);
            Activate();
            FocusText();
        };
        show.Show(this);
        return show;
    }

    private void SyncSlideControls()
    {
        SlideGroup.IsVisible = SlideSeparator.IsVisible = Pages.HasSlides;
        RemoveSlideButton.IsEnabled = Pages.PageCount > 1;
        if (Pages.HasSlides)
        {
            foreach (var control in new Control[] { PageBreakButton, BlankPageButton, MarginsButton, BreaksButton, LineNumbersButton, TrackChangesButton, BibliographyButton })
            {
                control.IsEnabled = false;
            }
        }
    }

    /// <summary>Lo que solo tiene sentido en un documento de texto seguido se desactiva en una presentación.</summary>
    private void AllowOnlyInFlow()
    {
        var flow = !Pages.HasSlides;
        foreach (var control in new Control[]
        {
            HeaderButton, FooterButton, PageNumberButton, FootnoteButton, EndnoteButton, ContentsButton, UpdateContentsButton, BookmarkButton, CrossReferenceButton,
            CitationButton, NewCommentButton, PreviousCommentButton, NextCommentButton, DropCapButton, ColumnsButton, HyphenationButton,
        })
        {
            control.IsEnabled = flow;
        }
    }
}
