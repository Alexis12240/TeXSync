using Avalonia.Controls;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Pestaña contextual Formato de imagen, como en Word: aparece al seleccionar una imagen y su grupo Organizar
/// cambia el ajuste del texto y el orden de apilado.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Opciones de Ajustar texto, en el orden de Word; <c>null</c> = en línea con el texto.</summary>
    private static readonly (string Title, TextWrap? Wrap)[] WrapOptions =
    [
        ("En línea con el texto", null),
        ("Cuadrado", TextWrap.Square),
        ("Estrecho", TextWrap.Tight),
        ("Transparente", TextWrap.Through),
        ("Arriba y abajo", TextWrap.TopAndBottom),
        ("Detrás del texto", TextWrap.BehindText),
        ("Delante del texto", TextWrap.InFrontOfText),
    ];

    private void BuildPictureControls()
    {
        var wrap = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        wrap.Opening += (_, _) =>
        {
            wrap.Items.Clear();
            var current = Pages.CurrentImage?.Floating?.Wrap;
            foreach (var (title, mode) in WrapOptions)
            {
                var item = new MenuItem { Header = title, ToggleType = MenuItemToggleType.Radio, IsChecked = Pages.CurrentImage is not null && current == mode };
                item.Click += (_, _) => Act(() => Pages.WrapImage(mode));
                wrap.Items.Add(item);
            }
        };
        WrapTextButton.Flyout = wrap;

        BringForwardButton.Flyout = Menu(
            Item(null, "Traer adelante", null, () => Pages.Arrange(Arrangement.BringForward)),
            Item(null, "Traer al frente", null, () => Pages.Arrange(Arrangement.BringToFront)),
            Item(null, "Traer delante del texto", null, () => Pages.WrapImage(TextWrap.InFrontOfText)));
        SendBackwardButton.Flyout = Menu(
            Item(null, "Enviar atrás", null, () => Pages.Arrange(Arrangement.SendBackward)),
            Item(null, "Enviar al fondo", null, () => Pages.Arrange(Arrangement.SendToBack)),
            Item(null, "Enviar detrás del texto", null, () => Pages.WrapImage(TextWrap.BehindText)));
    }

    /// <summary>Muestra la pestaña con una imagen seleccionada; el orden solo se puede cambiar si flota.</summary>
    private void SyncPictureControls()
    {
        var image = Pages.CurrentImage;
        PictureTab.IsVisible = image is not null;
        if (image is null && Ribbon.SelectedItem == PictureTab)
        {
            Ribbon.SelectedIndex = 1;
        }

        BringForwardButton.IsEnabled = SendBackwardButton.IsEnabled = image?.Floating is not null;
    }
}
