using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private Action<bool>? finishPreviewEdit;
    private bool directPreviewEditing = true;

    private bool CanStartPreviewEdit()
    {
        if (!directPreviewEditing || showExample || fileOperation)
        {
            return false;
        }
        if (latexDraft is not null)
        {
            FileStatus.Text = "Aplica o descarta el borrador LaTeX antes de editar la vista.";
            return false;
        }
        return true;
    }

    private TextBox PreviewTextField(string value, double fontSize, string name)
    {
        var field = new TextBox
        {
            Text = value, FontSize = fontSize, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(writingFont),
            Foreground = paperInk, Background = paperBackground, BorderBrush = paperAccent,
            Padding = new Thickness(4, 0, 4, 0), AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 0, MinWidth = 0,
            RequestedTheme = darkTheme && !keepWhitePaper ? ElementTheme.Dark : ElementTheme.Light,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, name);
        ToolTipService.SetToolTip(field, "Ctrl+Intro para aplicar · Esc para cancelar");
        return field;
    }

    private void StartPreviewEdit(TextBox field, string original, Action remove, Func<string, string> apply, int caret)
    {
        void Finish(bool commit)
        {
            if (finishPreviewEdit != Finish)
            {
                return;
            }
            finishPreviewEdit = null;
            var value = WithLf(field.Text);
            remove();
            if (!commit || value == WithLf(original))
            {
                return;
            }
            try
            {
                UpdateEditors(apply(value));
                MarkProjectChanged();
                RefreshPanelsAfterEdit();
                FileStatus.Text = "Texto actualizado.";
            }
            catch (InvalidOperationException error)
            {
                FileStatus.Text = error.Message;
            }
        }
        finishPreviewEdit = Finish;
        field.LostFocus += (_, _) => Finish(true);
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape || e.Key == VirtualKey.Enter &&
                Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
            {
                e.Handled = true;
                Finish(e.Key != VirtualKey.Escape);
            }
        };
        field.Focus(FocusState.Programmatic);
        field.Select(Math.Clamp(caret, 0, field.Text.Length), 0);
    }
}
