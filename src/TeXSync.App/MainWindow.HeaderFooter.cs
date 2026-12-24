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
    private LiveMenu StoryMenu(string edit, string remove, bool footer)
    {
        var menu = new LiveMenu
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Fill = items =>
            {
                items.Add(Option(edit, () => Pages.EditHeaderFooter(footer)));
                items.Add(Option(remove, () => Pages.RemoveHeaderFooter(footer), Pages.HasHeaderFooter(footer)));
            },
        };
        return menu;
    }

    private MenuItem Option(string title, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled };
        item.Click += (_, _) => Act(action);
        return item;
    }

    /// <summary>
    /// Número de página: arriba o abajo, a la izquierda, centrado o a la derecha, o en el cursor si ya se edita un
    /// encabezado o pie; y el formato de los de la sección.
    /// </summary>
    private LiveMenu PageNumberMenu()
    {
        var menu = new LiveMenu
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Fill = items =>
            {
                foreach (var (title, footer) in new[] { ("Principio de página", false), ("Final de página", true) })
                {
                    var place = new MenuItem { Header = title };
                    place.Items.Add(Option("Izquierda", () => Pages.AddPageNumber(footer, ParagraphAlignment.Left)));
                    place.Items.Add(Option("Centro", () => Pages.AddPageNumber(footer, ParagraphAlignment.Center)));
                    place.Items.Add(Option("Derecha", () => Pages.AddPageNumber(footer, ParagraphAlignment.Right)));
                    items.Add(place);
                }

                items.Add(Option("Posición actual", Pages.InsertPageNumber, Pages.InHeaderFooter));
                items.Add(new Separator());
                var format = new MenuItem { Header = "Formato de los números de página..." };
                format.Click += (_, _) => OpenPageNumbering();
                items.Add(format);
            },
        };
        return menu;
    }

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
