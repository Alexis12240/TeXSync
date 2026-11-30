using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private Action<bool>? finishPreviewEdit;
    private DocumentPane? previewEditingPane;
    private (DocumentPane Pane, uint Position)? previewInsertPoint;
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
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = value, FontSize = fontSize,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(writingFont),
            Foreground = paperInk, Background = paperBackground, BorderBrush = paperAccent,
            Padding = new Thickness(4, 0, 4, 0), MinHeight = 0, MinWidth = 0,
            RequestedTheme = darkTheme && !keepWhitePaper ? ElementTheme.Dark : ElementTheme.Light,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, name);
        field.Resources["TextControlBackgroundFocused"] = paperBackground;
        field.Resources["TextControlBackgroundPointerOver"] = paperBackground;
        field.Resources["TextControlBorderBrushFocused"] = transparent;
        field.Resources["TextControlBorderBrushPointerOver"] = transparent;
        field.BorderThickness = new Thickness(0);
        ToolTipService.SetToolTip(field, "Cambios en vivo · Esc para restaurar el texto inicial");
        return field;
    }

    private void EditTableCell(DocumentPane pane, TextBox field, ulong revision, uint asset, uint row,
        uint column, string original, Action remove)
    {
        field.MaxLength = 4096;
        StartPreviewEdit(pane, field, original, remove, value =>
        {
            var changed = document.EditCell(revision, asset, row, column, value);
            revision = changed.Revision;
            academicElements = document.ReadAcademicElements();
            return changed.Text;
        }, original.Length, linkSelection: () => LinkSourceSelection(asset: asset, row: row, column: column));
    }

    private void StartPreviewEdit(DocumentPane pane, TextBox field, string original, Action remove, Func<string, string> apply,
        int caret, Func<uint>? getPastePosition = null, Action? linkSelection = null, Action? finishCompiledEdit = null)
    {
        var published = WithLf(original);
        bool Publish(string value)
        {
            if (value == published)
            {
                return true;
            }
            try
            {
                var updated = apply(value);
                if (finishCompiledEdit is null)
                {
                    UpdateEditors(updated);
                    MarkProjectChanged();
                    RefreshPanelsAfterEdit();
                }
                published = value;
                return true;
            }
            catch (InvalidOperationException error)
            {
                FileStatus.Text = error.Message;
                return false;
            }
        }

        void Finish(bool commit)
        {
            if (finishPreviewEdit != Finish)
            {
                return;
            }
            Publish(commit ? WithLf(field.Text) : WithLf(original));
            finishPreviewEdit = null;
            previewEditingPane = null;
            wordEditField = null;
            wordInsertPageBreak = null;
            UpdateWordEditingActions(pane);
            remove();
            if (finishCompiledEdit is null)
            {
                RefreshPane(pane);
            }
            else
            {
                finishCompiledEdit();
            }
        }

        finishPreviewEdit = Finish;
        previewEditingPane = textFocus = pane;
        wordEditField = pane.View is DocumentView.Word or DocumentView.PowerPoint ? field : null;
        wordInsertPageBreak = null;
        previewInsertPoint = getPastePosition is null ? null : (pane, getPastePosition());
        UpdateWordEditingActions(pane);
        field.SelectionChanged += (_, _) =>
        {
            if (finishPreviewEdit == Finish && getPastePosition is not null)
            {
                previewInsertPoint = (pane, getPastePosition());
            }
            if (finishPreviewEdit == Finish)
            {
                linkSelection?.Invoke();
                UpdateWordEditingActions(pane);
            }
        };
        var projectingCitation = false;
        field.TextChanged += (_, _) =>
        {
            if (projectingCitation || finishPreviewEdit != Finish) return;
            var current = WithLf(field.Text);
            var caret = field.SelectionStart;
            if (pane.View is DocumentView.Word or DocumentView.PowerPoint && !field.IsReadOnly &&
                caret > 0 && caret <= field.Text.Length && field.Text[caret - 1] == '@' &&
                current.Length == published.Length + 1 && WithLf(field.Text.Remove(caret - 1, 1)) == published)
            {
                projectingCitation = true;
                field.Text = field.Text.Remove(caret - 1, 1);
                field.Select(caret - 1, 0);
                projectingCitation = false;
                OpenQuickCitation(field);
                return;
            }
            if (Publish(current))
            {
                FileStatus.Text = "";
                linkSelection?.Invoke();
            }
        };
        if (getPastePosition is not null)
        {
            field.Paste += (_, args) => PasteWorkspaceImage(pane, args, getPastePosition());
        }
        var contextOpen = false;
        if (field.ContextFlyout is { } context)
        {
            context.Opening += (_, _) => contextOpen = true;
            context.Closed += (_, _) =>
            {
                contextOpen = false;
                if (finishPreviewEdit == Finish)
                {
                    field.Focus(FocusState.Programmatic);
                }
            };
        }
        field.LostFocus += (_, _) =>
        {
            if (!contextOpen)
            {
                Finish(true);
            }
        };
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape || e.Key == VirtualKey.Enter &&
                (finishCompiledEdit is not null ||
                    Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                        .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)))
            {
                e.Handled = true;
                if (e.Key == VirtualKey.Enter && pane.View == DocumentView.Word && getPastePosition is not null)
                {
                    var value = field.Text.Remove(field.SelectionStart, field.SelectionLength).Insert(field.SelectionStart, "\f");
                    if (Publish(WithLf(value)))
                    {
                        finishPreviewEdit = null;
                        previewEditingPane = null;
                        wordEditField = null;
            wordInsertPageBreak = null;
                        UpdateWordEditingActions(pane);
                        remove();
                        NavigatePdf(pane, pane.RequestedPage + 1);
                        RefreshPane(pane);
                    }
                }
                else
                {
                    Finish(e.Key != VirtualKey.Escape);
                }
            }
        };
        field.Loaded += (_, _) =>
        {
            if (finishPreviewEdit == Finish)
            {
                field.Focus(FocusState.Programmatic);
                field.Select(Math.Clamp(caret, 0, field.Text.Length), 0);
            }
        };
    }
}
