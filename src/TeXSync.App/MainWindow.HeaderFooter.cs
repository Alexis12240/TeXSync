using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>
/// Encabezados y pies, como en Word: el grupo Encabezado y pie de página de Insertar y la pestaña contextual que
/// aparece mientras se edita uno, con número de página, imagen, navegación, opciones y Cerrar.
/// </summary>
public sealed partial class MainWindow
{
    private void BuildHeaderFooterControls()
    {
        HeaderButton.Flyout = Menu(
            Item("", "Editar encabezado", null, () => Pages.EditHeaderFooter(footer: false)));
        FooterButton.Flyout = Menu(
            Item("", "Editar pie de página", null, () => Pages.EditHeaderFooter(footer: true)));
        PageNumberButton.Flyout = PageNumberMenu();
        StoryPageNumberButton.Flyout = PageNumberMenu();

        StoryImageButton.Click += OnInsertImage;
        GoToHeaderButton.Click += (_, _) => Act(() => Pages.EditHeaderFooter(footer: false));
        GoToFooterButton.Click += (_, _) => Act(() => Pages.EditHeaderFooter(footer: true));
        CloseHeaderFooterButton.Click += (_, _) => Act(Pages.CloseHeaderFooter);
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

    /// <summary>Número de página: arriba o abajo, centrado, o en el cursor si ya se edita un encabezado o pie.</summary>
    private MenuFlyout PageNumberMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var top = new MenuItem { Header = "Principio de página" };
            top.Click += (_, _) => Act(() => Pages.AddPageNumber(footer: false));
            var bottom = new MenuItem { Header = "Final de página" };
            bottom.Click += (_, _) => Act(() => Pages.AddPageNumber(footer: true));
            var here = new MenuItem { Header = "Posición actual", IsEnabled = Pages.InHeaderFooter };
            here.Click += (_, _) => Act(Pages.InsertPageNumber);
            menu.Items.Add(top);
            menu.Items.Add(bottom);
            menu.Items.Add(here);
        };
        return menu;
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
            Ribbon.SelectedIndex = 1;
        }

        FirstPageBox.IsChecked = Pages.DifferentFirstPage;
        OddEvenBox.IsChecked = Pages.DifferentOddAndEven;
        GoToHeaderButton.IsEnabled = Pages.InFooter;
        GoToFooterButton.IsEnabled = editing && !Pages.InFooter;
    }
}
