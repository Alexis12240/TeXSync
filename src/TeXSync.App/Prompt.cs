using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace TeXSync.App;

/// <summary>Una pregunta corta en su ventana: qué se pregunta, por qué, y sus botones.</summary>
internal static class Prompt
{
    /// <summary>Elige una opción; <c>null</c> si se cerró o se canceló.</summary>
    /// <param name="extra">Algo más entre el texto y los botones.</param>
    /// <param name="cancel">Lo que dice el botón de no elegir nada.</param>
    public static async Task<T?> ChooseAsync<T>(Window owner, string question, string detail, IReadOnlyList<(string Name, T Value)> options, Control? extra = null, string cancel = "Cancelar")
        where T : struct
    {
        T? answer = null;
        var dialog = Window(owner);
        var buttons = Buttons();
        foreach (var (name, value) in options)
        {
            buttons.Children.Add(Choice(name, buttons.Children.Count == 0, false, () =>
            {
                answer = value;
                dialog.Close();
            }));
        }

        buttons.Children.Add(Choice(cancel, false, true, dialog.Close));
        dialog.Content = Content(question, detail, extra, buttons);
        await dialog.ShowDialog(owner);
        return answer;
    }

    /// <summary>Pide un texto; <c>null</c> si se canceló. No se acepta mientras <paramref name="isValid"/> diga que no.</summary>
    public static async Task<string?> TextAsync(Window owner, string question, string detail, string initial, string accept, Func<string, bool> isValid, string error)
    {
        string? answer = null;
        var dialog = Window(owner);
        var box = new TextBox { Text = initial, MinWidth = 320 };
        AutomationProperties.SetName(box, question);
        var wrong = new TextBlock { Text = error, IsVisible = false, TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };
        wrong[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ErrorBrush");
        var buttons = Buttons();
        buttons.Children.Add(Choice(accept, true, false, () =>
        {
            wrong.IsVisible = !isValid(box.Text ?? string.Empty);
            if (!wrong.IsVisible)
            {
                answer = box.Text!.Trim();
                dialog.Close();
            }
        }));
        buttons.Children.Add(Choice("Cancelar", false, true, dialog.Close));
        dialog.Content = Content(question, detail, new StackPanel { Spacing = 6, Children = { box, wrong } }, buttons);
        dialog.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        });
        await dialog.ShowDialog(owner);
        return answer;
    }

    private static Window Window(Window owner) => new()
    {
        Title = "TeXSync",
        Icon = owner.Icon,
        SizeToContent = SizeToContent.WidthAndHeight,
        CanResize = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };

    private static StackPanel Buttons() => new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };

    private static Button Choice(string text, bool isDefault, bool isCancel, Action action)
    {
        var button = new Button { Content = text, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = isDefault, IsCancel = isCancel };
        button.Classes.Set("accent", isDefault);
        button.Click += (_, _) => action();
        return button;
    }

    private static StackPanel Content(string question, string detail, Control? extra, StackPanel buttons)
    {
        var content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = question, FontSize = 15, MaxWidth = 400, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = detail, Opacity = 0.7, MaxWidth = 400, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left },
            },
        };
        if (extra is not null)
        {
            content.Children.Add(extra);
        }

        content.Children.Add(buttons);
        return content;
    }
}
