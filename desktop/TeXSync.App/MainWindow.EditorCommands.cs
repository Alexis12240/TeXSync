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

    private void OnFindShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OpenFind(replace: false);
    }

    private void OnReplaceShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OpenFind(replace: true);
    }

    private bool CanFind(DocumentPane pane) => pane.Visibility == Visibility.Visible &&
        (pane.View == DocumentView.Latex || pane.View == DocumentView.Visual && !showExample);

    private void OpenFind(bool replace)
    {
        finishPreviewEdit?.Invoke(true);
        if (fileOperation)
        {
            return;
        }
        var pane = textFocus is { } active && CanFind(active) ? active : panes.FirstOrDefault(CanFind);
        if (pane is null)
        {
            return;
        }
        if (pane.FindBar.Visibility != Visibility.Visible)
        {
            var selected = pane.Editor.SelectedText;
            if (pane.View == DocumentView.Latex)
            {
                pane.Code.Document.Selection.GetText(TextGetOptions.UseLf, out selected);
            }
            pane.FindBar.Visibility = Visibility.Visible;
            var highlight = new Microsoft.UI.Xaml.Media.SolidColorBrush(accent.Color) { Opacity = 0.3 };
            pane.Code.SelectionHighlightColorWhenNotFocused = highlight;
            pane.Editor.SelectionHighlightColorWhenNotFocused = highlight;
            pane.FindInput.Text = selected.Length is > 0 and <= 300 && !selected.Contains('\n') ? selected : pane.FindInput.Text;
            RefreshFind(pane);
        }
        pane.ReplaceBar.Visibility = VisibilityFor(replace && !showExample);
        pane.FindInput.Focus(FocusState.Programmatic);
        pane.FindInput.SelectAll();
    }

    private void WireFind(DocumentPane pane)
    {
        pane.FindInput.TextChanged += (_, _) => RefreshFind(pane);
        pane.FindCase.Click += (_, _) => RefreshFind(pane);
        pane.FindPrevious.Click += (_, _) => NavigateFind(pane, -1);
        pane.FindNext.Click += (_, _) => NavigateFind(pane, 1);
        pane.FindClose.Click += (_, _) => CloseFind(pane, restoreFocus: true);
        pane.ReplaceMatch.Click += (_, _) => ReplaceFindMatch(pane);
        foreach (var field in new[] { pane.FindInput, pane.ReplaceInput })
        {
            field.GotFocus += (_, _) => textFocus = pane;
            field.KeyDown += (_, args) =>
            {
                if (args.Key == VirtualKey.Escape)
                {
                    args.Handled = true;
                    CloseFind(pane, restoreFocus: true);
                }
                else if (args.Key == VirtualKey.Enter)
                {
                    args.Handled = true;
                    if (field == pane.ReplaceInput)
                    {
                        ReplaceFindMatch(pane);
                    }
                    else
                    {
                        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
                        NavigateFind(pane, (shift & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0 ? -1 : 1);
                    }
                }
            };
        }
    }

    private void CloseFind(DocumentPane pane, bool restoreFocus = false)
    {
        if (pane.FindBar.Visibility == Visibility.Collapsed)
        {
            return;
        }
        pane.FindBar.Visibility = Visibility.Collapsed;
        pane.Code.SelectionHighlightColorWhenNotFocused = transparent;
        pane.Editor.SelectionHighlightColorWhenNotFocused = transparent;
        pane.FindMatches.Clear();
        pane.FindIndex = -1;
        if (restoreFocus)
        {
            (pane.View == DocumentView.Latex ? (Control)pane.Code : pane.Editor).Focus(FocusState.Programmatic);
        }
    }

    private void RefreshFind(DocumentPane pane, bool reveal = true)
    {
        if (pane.FindBar.Visibility != Visibility.Visible)
        {
            return;
        }
        if (!CanFind(pane))
        {
            CloseFind(pane);
            return;
        }
        var query = pane.FindInput.Text;
        var text = pane.View == DocumentView.Latex ? CodeText(pane) : pane.Editor.Text;
        var current = pane.View == DocumentView.Latex ? pane.Code.Document.Selection.StartPosition : pane.Editor.SelectionStart;
        var comparison = pane.FindCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        pane.FindMatches.Clear();
        pane.FindIndex = -1;
        if (query.Length > 0)
        {
            for (var offset = 0; offset < text.Length;)
            {
                var found = text.IndexOf(query, offset, comparison);
                if (found < 0)
                {
                    break;
                }
                if (found >= current && pane.FindIndex < 0)
                {
                    pane.FindIndex = pane.FindMatches.Count;
                }
                pane.FindMatches.Add(found);
                offset = found + query.Length;
            }
            if (pane.FindMatches.Count > 0 && pane.FindIndex < 0)
            {
                pane.FindIndex = 0;
            }
        }
        DisplayFindMatch(pane, reveal);
    }

    private void NavigateFind(DocumentPane pane, int direction)
    {
        var count = pane.FindMatches.Count;
        if (count > 0)
        {
            pane.FindIndex = (pane.FindIndex + count + direction) % count;
        }
        DisplayFindMatch(pane);
    }

    private void DisplayFindMatch(DocumentPane pane, bool reveal = true)
    {
        var hasMatch = pane.FindIndex >= 0;
        pane.FindCount.Text = pane.FindInput.Text.Length == 0 ? "" : hasMatch
            ? $"{pane.FindIndex + 1}/{pane.FindMatches.Count}" : "0/0";
        pane.FindNext.IsEnabled = pane.FindPrevious.IsEnabled = hasMatch;
        pane.ReplaceMatch.IsEnabled = hasMatch && !showExample && !fileOperation;
        if (hasMatch && reveal)
        {
            var start = pane.FindMatches[pane.FindIndex];
            var length = pane.FindInput.Text.Length;
            if (pane.View == DocumentView.Latex)
            {
                SelectCode(pane, start, length, focus: false);
            }
            else
            {
                pane.Editor.Select(start, length);
            }
        }
    }

    private void ReplaceFindMatch(DocumentPane pane)
    {
        if (pane.FindIndex < 0 || showExample || fileOperation)
        {
            return;
        }
        var start = pane.FindMatches[pane.FindIndex];
        var length = pane.FindInput.Text.Length;
        var replacement = pane.ReplaceInput.Text;
        if (pane.View == DocumentView.Latex)
        {
            pane.Code.Document.GetRange(start, start + length).Text = replacement;
        }
        else
        {
            pane.Editor.Text = pane.Editor.Text.Remove(start, length).Insert(start, replacement);
        }
        RefreshFind(pane);
    }

    private static void SelectCode(DocumentPane pane, int start, int length, bool focus = true)
    {
        ClearCodeFold(pane);
        if (focus)
        {
            pane.Code.Focus(FocusState.Programmatic);
        }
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
