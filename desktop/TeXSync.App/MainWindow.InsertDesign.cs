using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private UIElement InsertLayout(FrameworkElement fields, FrameworkElement preview)
    {
        if (Root.ActualWidth < 575)
        {
            var vertical = new StackPanel { Spacing = 18 };
            vertical.Children.Add(fields);
            vertical.Children.Add(preview);
            return vertical;
        }
        var grid = new Grid { ColumnSpacing = 22 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.Children.Add(fields);
        Grid.SetColumn(preview, 1);
        grid.Children.Add(preview);
        return grid;
    }

    private Border InsertPreview(string title, FrameworkElement content)
    {
        var column = new StackPanel { Spacing = 12 };
        column.Children.Add(Label(title, 12, muted, bold: true));
        column.Children.Add(Rule());
        column.Children.Add(content);
        var card = Frame(column, chrome, new Thickness(16));
        card.VerticalAlignment = VerticalAlignment.Top;
        return card;
    }

    private ContentDialog CreateInsertDialog(string title, UIElement form)
    {
        var (glyph, detail, action) = title switch
        {
            "Insertar cita bibliográfica" => ("\uE8A1", "Completa los datos de la obra y revisa la referencia.", "Insertar cita"),
            "Insertar ecuación" => ("∑", "Elige una estructura y escribe la expresión.", "Insertar ecuación"),
            "Insertar figura" => ("\uEB9F", "Añade un pie para identificar la imagen en el documento.", "Insertar figura"),
            "Recortar imagen" => ("\uE7A8", "Indica cuánto quieres quitar de cada borde.", "Recortar"),
            "Nuevo proyecto" => ("\uE8B7", "Elige un nombre y una plantilla para empezar.", "Crear proyecto"),
            _ => ("\uE710", "", "Insertar"),
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 11 };
        var icon = new FontIcon { Glyph = glyph, FontSize = 18, Foreground = accent };
        if (glyph == "∑")
        {
            icon.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI Symbol");
        }
        var mark = Frame(icon, selectedSurface, new Thickness(10), border: false);
        mark.VerticalAlignment = VerticalAlignment.Top;
        header.Children.Add(mark);
        var copy = new StackPanel { Spacing = 3 };
        copy.Children.Add(Label(title, 20, ink, bold: true));
        if (detail.Length > 0)
        {
            var caption = Label(detail, 12, muted);
            caption.MaxWidth = Math.Max(150, Math.Min(495, Root.ActualWidth - 135));
            copy.Children.Add(caption);
        }
        header.Children.Add(copy);

        var primary = new Style(typeof(Button));
        primary.Setters.Add(new Setter(Control.BackgroundProperty, accent));
        primary.Setters.Add(new Setter(Control.ForegroundProperty, darkTheme ? chrome : paperBackground));
        primary.Setters.Add(new Setter(Control.FontSizeProperty, 13d));
        var width = Math.Clamp(Root.ActualWidth - 38, 280, title == "Insertar cita bibliográfica" ? 640 : title == "Insertar ecuación" ? 600 : 460);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
            Background = surface,
            BorderBrush = hairline,
            Title = header,
            Content = new ScrollViewer
            {
                Content = form, MaxHeight = Math.Max(120, Math.Min(470, Root.ActualHeight - 210)),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            },
            PrimaryButtonText = action,
            PrimaryButtonStyle = primary,
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMinWidth"] = width;
        dialog.Resources["ContentDialogMaxWidth"] = width;
        AutomationProperties.SetName(dialog, title);
        return dialog;
    }
}
