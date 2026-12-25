using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;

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
        button.Content = new StackPanel { Children = { new RibbonIcon { Classes = { "bigIcon" }, Text = icon }, new TextBlock { Classes = { "label" }, Text = label } } };
        return Wire(button, label.Replace('\n', ' '), tip, action);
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
}
