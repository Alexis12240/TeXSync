using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>Piezas para armar en código una pestaña de la cinta, iguales a las que la ventana trae escritas.</summary>
internal static class RibbonPieces
{
    public static TabItem Tab(string name, params DockPanel[] groups)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var group in groups)
        {
            if (row.Children.Count > 0)
            {
                row.Children.Add(new Rectangle { Classes = { "separator" } });
            }

            row.Children.Add(group);
        }

        return new TabItem { Header = name, IsVisible = false, Content = new Border { Classes = { "panel" }, Child = row } };
    }

    public static DockPanel Group(string name, params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.AddRange(controls);
        return new DockPanel { Classes = { "group" }, Children = { new TextBlock { Classes = { "groupName" }, Text = name }, row } };
    }

    public static StackPanel Column(params Control[] controls)
    {
        var column = new StackPanel { Classes = { "column" } };
        column.Children.AddRange(controls);
        return column;
    }

    /// <param name="label">Con un salto de línea donde deba partirse.</param>
    public static Button Large(string icon, string label, string tip, Action action) => Large(new Button(), icon, label, tip, action);

    public static T Large<T>(T button, string icon, string label, string tip, Action action)
        where T : Button
    {
        button.Classes.AddRange(["ribbon", "large"]);
        button.Content = Face(icon, label, arrow: false);
        return Wire(button, label.Replace('\n', ' '), tip, action);
    }

    /// <summary>El icono y el nombre de un botón grande. La flecha va bajo un nombre de una línea y junto a la segunda de uno de dos.</summary>
    public static StackPanel Face(string? icon, string label, bool arrow)
    {
        var face = new StackPanel { Children = { new RibbonIcon { Classes = { "bigIcon" }, Text = icon } } };
        TextBlock Label(string text) => new() { Classes = { "label" }, Text = text };
        var chevron = new TextBlock { Classes = { "chevron" } };
        if (!arrow)
        {
            face.Children.Add(Label(label));
        }
        else if (label.Length <= 12 || !label.Contains(' ', StringComparison.Ordinal))
        {
            face.Children.AddRange([Label(label), chevron]);
        }
        else
        {
            var cut = Enumerable.Range(0, label.Length).Where(i => label[i] == ' ').MinBy(i => Math.Max(i, label.Length - i));
            face.Children.AddRange([Label(label[..cut]), new StackPanel { Classes = { "lastLine" }, Orientation = Orientation.Horizontal, Children = { Label(label[(cut + 1)..]), chevron } }]);
        }

        return face;
    }

    /// <summary>Un botón grande con una flecha al lado que abre sus variantes.</summary>
    public static StackPanel Split(Button button, string tip, FlyoutBase menu)
    {
        var more = new Button { Classes = { "ribbon" }, Padding = default, VerticalAlignment = VerticalAlignment.Stretch, Content = new TextBlock { Classes = { "chevron" } }, Flyout = menu };
        AutomationProperties.SetName(more, tip);
        ToolTip.SetTip(more, tip);
        return new StackPanel { Classes = { "split" }, Orientation = Orientation.Horizontal, Children = { button, more } };
    }

    public static Button Small(string icon, string label, string tip, Action action)
    {
        var button = new Button
        {
            Classes = { "ribbon", "small" },
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { new TextBlock { Classes = { "icon" }, Text = icon }, new TextBlock { Classes = { "text" }, Text = label } } },
        };
        return Wire(button, label, tip, action);
    }

    private static T Wire<T>(T button, string name, string tip, Action action)
        where T : Button
    {
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>El icono de un botón de <see cref="Gallery.Bar"/>.</summary>
    /// <param name="color">El que aplica, en una raya debajo.</param>
    public static Control Glyph(string icon, IBrush? color = null)
    {
        var glyph = new TextBlock { Classes = { "icon" }, Text = icon, FontSize = 20 };
        return color is null ? glyph : new StackPanel { Children = { glyph, new Border { Height = 3, Width = 16, CornerRadius = new CornerRadius(1), Background = color } } };
    }
}
