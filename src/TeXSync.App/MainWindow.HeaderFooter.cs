using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Encabezados y pies, como en Word: el grupo Encabezado y pie de página de Insertar y la pestaña contextual que
/// aparece mientras se edita uno, con número de página, imagen, navegación, opciones y Cerrar.
/// </summary>
public sealed partial class MainWindow
{
    private void BuildHeaderFooterControls()
    {
        HeaderButton.Flyout = StoryMenu("Editar encabezado", "Quitar encabezado", footer: false);
        FooterButton.Flyout = StoryMenu("Editar pie de página", "Quitar pie de página", footer: true);
        PageNumberButton.Flyout = PageNumberMenu();
        StoryPageNumberButton.Flyout = PageNumberMenu();

        StoryImageButton.Click += OnInsertImage;
        GoToHeaderButton.Click += (_, _) => Act(() => Pages.EditHeaderFooter(footer: false));
        GoToFooterButton.Click += (_, _) => Act(() => Pages.EditHeaderFooter(footer: true));
        CloseHeaderFooterButton.Click += (_, _) => Act(Pages.CloseHeaderFooter);
        LinkToPreviousButton.Click += (_, _) => Act(() => Pages.SetLinkedToPrevious(!Pages.LinkedToPrevious));
        FirstPageBox.IsCheckedChanged += (_, _) =>
        {
            if (!_syncing)
            {
                Act(() => Pages.SetDifferentFirstPage(FirstPageBox.IsChecked == true));
            }
        };
        OddEvenBox.IsCheckedChanged += (_, _) =>
        {
            if (!_syncing)
            {
                Act(() => Pages.SetDifferentOddAndEven(OddEvenBox.IsChecked == true));
            }
        };
    }

    /// <summary>Menú de Encabezado o de Pie de página: editarlo o quitarlo.</summary>
    private GalleryFlyout StoryMenu(string edit, string remove, bool footer) => Gallery(menu => menu.Tiles(2,
    [
        new(edit, Sketches.Story(footer), () => Pages.EditHeaderFooter(footer)),
        new(remove, Sketches.Story(footer, removed: true), () => Pages.RemoveHeaderFooter(footer)) { Enabled = Pages.HasHeaderFooter(footer) },
    ]));

    /// <summary>
    /// Número de página: arriba o abajo, a la izquierda, centrado o a la derecha, o en el cursor si ya se edita un
    /// encabezado o pie; y el formato de los de la sección.
    /// </summary>
    private GalleryFlyout PageNumberMenu() => Gallery(menu =>
    {
        foreach (var (title, footer) in new[] { ("Abajo", true), ("Arriba", false) })
        {
            menu.Title(title);
            menu.Tiles(3, new[] { ("Izquierda", ParagraphAlignment.Left), ("Centro", ParagraphAlignment.Center), ("Derecha", ParagraphAlignment.Right) }
                .Select(p => new Choice(p.Item1, Sketches.Story(footer, p.Item2), () => Pages.AddPageNumber(footer, p.Item2))));
        }

        menu.Rule();
        menu.Command("\ue262", "Donde está el cursor", Pages.InsertPageNumber, Pages.InHeaderFooter);
        menu.Command("\ue9ef", "Formato de los números...", OpenPageNumbering);
    });

    private async void OpenPageNumbering()
    {
        if (Pages.CurrentPage is { } page && await new PageNumberDialog(page.Numbering).ShowDialog<PageNumbering?>(this) is { } numbering)
        {
            Act(() => Pages.SetPageNumbering(numbering));
        }
    }

    /// <summary>
    /// Muestra la pestaña Encabezado y pie de página mientras se edita uno (y la selecciona al entrar, como Word);
    /// al volver al cuerpo, vuelve a Inicio.
    /// </summary>
    private void SyncHeaderFooterControls()
    {
        var editing = Pages.InHeaderFooter;
        var entered = editing && !HeaderFooterTab.IsVisible;
        HeaderFooterTab.IsVisible = editing;
        if (entered)
        {
            Ribbon.SelectedItem = HeaderFooterTab;
        }
        else if (!editing && Ribbon.SelectedItem == HeaderFooterTab)
        {
            Ribbon.SelectedIndex = 0;
        }

        LinkToPreviousButton.IsEnabled = Pages.CanLinkToPrevious;
        LinkToPreviousButton.IsChecked = Pages.LinkedToPrevious;
        FirstPageBox.IsChecked = Pages.DifferentFirstPage;
        OddEvenBox.IsChecked = Pages.DifferentOddAndEven;
        GoToHeaderButton.IsEnabled = Pages.InFooter;
        GoToFooterButton.IsEnabled = editing && !Pages.InFooter;
    }
}
