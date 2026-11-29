using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.Foundation;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private DocumentPane? textFocus;

    private void WireCodeShortcuts(DocumentPane pane)
    {
        AddCodeShortcut(pane, VirtualKey.Z, (_, args) => RestoreCodeHistory(pane, redo: false, args));
        AddCodeShortcut(pane, VirtualKey.Y, (_, args) => RestoreCodeHistory(pane, redo: true, args));
        AddCodeShortcut(pane, VirtualKey.B, (_, args) =>
        {
            args.Handled = true;
            if (!pane.Code.IsReadOnly)
            {
                var selection = pane.Code.Document.Selection;
                var start = selection.StartPosition;
                const string prefix = @"\textbf{";
                selection.GetText(TextGetOptions.UseLf, out var selected);
                selection.Text = prefix + selected + "}";
                SelectCode(pane, start + prefix.Length, selected.Length);
            }
        });
        AddCodeShortcut(pane, VirtualKey.Space, (_, args) =>
        {
            args.Handled = true;
            if (!pane.Code.IsReadOnly)
            {
                ShowCodeCommands(pane);
            }
        });
        AddCodeShortcut(pane, VirtualKey.M, (_, args) =>
        {
            args.Handled = true;
            ToggleCodeEnvironment(pane);
        });
    }

    private static void AddCodeShortcut(DocumentPane pane, VirtualKey key,
        TypedEventHandler<KeyboardAccelerator, KeyboardAcceleratorInvokedEventArgs> invoked)
    {
        var shortcut = new KeyboardAccelerator
        {
            Key = key, Modifiers = VirtualKeyModifiers.Control, ScopeOwner = pane.Code,
        };
        shortcut.Invoked += invoked;
        pane.Code.KeyboardAccelerators.Add(shortcut);
    }

    private void OnNewShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OnNewDocument(sender, new RoutedEventArgs());
    }

    private void OnOpenShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OnOpenProject(sender, new RoutedEventArgs());
    }

    private void OnAppearanceShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OnAppearance(sender, new RoutedEventArgs());
    }

    private async void OnFindShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await ShowFindAsync(replace: false);
    }

    private async void OnReplaceShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await ShowFindAsync(replace: true);
    }

    private async Task ShowFindAsync(bool replace)
    {
        var pane = textFocus is { Visibility: Visibility.Visible, View: DocumentView.Latex or DocumentView.Visual }
            ? textFocus
            : panes.FirstOrDefault(item => item.Visibility == Visibility.Visible &&
                item.View is DocumentView.Latex or DocumentView.Visual);
        if (findingText || fileOperation || editingPreview || pane is null || pane.Visibility != Visibility.Visible ||
            pane.View is not (DocumentView.Latex or DocumentView.Visual))
        {
            return;
        }
        var code = pane.View == DocumentView.Latex;
        if (!code && showExample)
        {
            return;
        }
        var find = new TextBox { Header = "Buscar", MinWidth = 285, MaxLength = 300 };
        var replacement = new TextBox { Header = "Reemplazar por", Visibility = VisibilityFor(replace && !showExample) };
        var matchCase = new CheckBox { Content = "Distinguir mayúsculas" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(status,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var fields = new StackPanel { Spacing = 8 };
        fields.Children.Add(find);
        fields.Children.Add(replacement);
        fields.Children.Add(matchCase);
        fields.Children.Add(status);

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            Title = replace && !showExample ? "Buscar y reemplazar" : "Buscar en el documento",
            Content = fields, CloseButtonText = "Cerrar", PrimaryButtonText = "Buscar siguiente",
            SecondaryButtonText = replace && !showExample ? "Reemplazar" : "",
            DefaultButton = ContentDialogButton.Primary,
        };
        var selection = code ? pane.Code.Document.Selection : null;
        var index = selection?.StartPosition ?? pane.Editor.SelectionStart;
        if (code)
        {
            selection!.GetText(TextGetOptions.UseLf, out var initial);
            find.Text = initial.Contains('\n') || initial.Length > 300 ? "" : initial;
        }
        else
        {
            var initial = pane.Editor.SelectedText;
            find.Text = initial.Contains('\n') || initial.Length > 300 ? "" : initial;
        }
        var matchStart = -1;
        var matchLength = 0;
        dialog.Opened += (_, _) =>
        {
            find.Focus(FocusState.Programmatic);
            find.SelectAll();
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            var query = find.Text;
            if (query.Length == 0)
            {
                return;
            }
            var text = code ? CodeText(pane) : pane.Editor.Text;
            var comparison = matchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            matchStart = text.IndexOf(query, Math.Min(index, text.Length), comparison);
            if (matchStart < 0)
            {
                matchStart = text.IndexOf(query, comparison);
            }
            matchLength = query.Length;
            if (matchStart < 0)
            {
                status.Text = "Sin coincidencias.";
                return;
            }
            index = matchStart + matchLength;
            var line = 1 + text.AsSpan(0, matchStart).Count('\n');
            status.Text = $"Coincidencia en línea {line}. Cierra para ver la selección.";
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            var text = code ? CodeText(pane) : pane.Editor.Text;
            var comparison = matchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (matchStart < 0 || matchStart + matchLength > text.Length ||
                !text.AsSpan(matchStart, matchLength).Equals(find.Text, comparison))
            {
                status.Text = "Busca primero el texto que quieres reemplazar.";
                return;
            }
            var value = replacement.Text;
            if (code)
            {
                pane.Code.Document.GetRange(matchStart, matchStart + matchLength).Text = value;
            }
            else
            {
                pane.Editor.Text = text.Remove(matchStart, matchLength).Insert(matchStart, value);
            }
            matchLength = value.Length;
            index = matchStart + matchLength;
            status.Text = "Coincidencia reemplazada.";
        };
        try
        {
            findingText = true;
            await dialog.ShowAsync();
        }
        finally
        {
            findingText = false;
        }
        if (!closed && matchStart >= 0)
        {
            if (code)
            {
                SelectCode(pane, matchStart, matchLength);
            }
            else
            {
                pane.Editor.Focus(FocusState.Programmatic);
                pane.Editor.Select(matchStart, matchLength);
            }
        }
    }

    private bool findingText;

    private static void SelectCode(DocumentPane pane, int start, int length)
    {
        ClearCodeFold(pane);
        pane.Code.Focus(FocusState.Programmatic);
        var selection = pane.Code.Document.Selection;
        selection.SetRange(start, start + length);
        selection.ScrollIntoView(PointOptions.None);
    }

    private static void ShowCodeCommands(DocumentPane pane)
    {
        var source = CodeText(pane);
        var caret = Math.Clamp(pane.Code.Document.Selection.StartPosition, 0, source.Length);
        var start = caret;
        while (start > 0 && char.IsAsciiLetter(source[start - 1]))
        {
            start--;
        }
        if (start > 0 && source[start - 1] == '\\')
        {
            start--;
        }
        else
        {
            start = caret;
        }
        var prefix = source[start..caret];
        var commands = new[] { @"\frac{}{}", @"\sqrt{}", @"\textbf{}", @"\textit{}", @"\alpha",
            @"\beta", @"\theta", @"\pi", @"\sum", @"\int", @"\cdot", @"\times", @"\leq", @"\geq", @"\neq" };
        var menu = new MenuFlyout();
        foreach (var command in commands.Where(command => command.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var item = new MenuFlyoutItem { Text = command };
            item.Click += (_, _) =>
            {
                pane.Code.Document.GetRange(start, caret).Text = command;
                var brace = command.IndexOf('{');
                SelectCode(pane, start + (brace < 0 ? command.Length : brace + 1), 0);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0)
        {
            menu.ShowAt(pane.Code);
        }
    }
}
