using Avalonia.Controls;
using TeXSync.Formats.Pptx;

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
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            MenuItem Command(string icon, string title, Action action, bool enabled = true)
            {
                var item = Item(icon, title, null, action);
                item.IsEnabled = enabled;
                item.Click += (_, _) => Act(action);
                return item;
            }

            menu.Items.Add(Heading("Nueva diapositiva"));
            foreach (var layout in Pages.Document?.SlideLayouts ?? [])
            {
                menu.Items.Add(Command("\ue41b", layout.Name, () => Pages.AddSlide(layout)));
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(Command("\ue14d", "Duplicar esta", Pages.DuplicateSlide));
            menu.Items.Add(Command("\ue5d8", "Mover hacia el principio", () => Pages.MoveSlide(-1), Pages.CaretPage > 1));
            menu.Items.Add(Command("\ue5db", "Mover hacia el final", () => Pages.MoveSlide(1), Pages.CaretPage < Pages.PageCount));
            menu.Items.Add(Command("\ue872", "Eliminar esta", Pages.RemoveSlide, Pages.PageCount > 1));
        };
        SlideMenuButton.Flyout = menu;
    }

    private void SyncSlideControls()
    {
        SlideGroup.IsVisible = SlideSeparator.IsVisible = Pages.HasSlides;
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
