using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private TextBox? wordEditField;
    private Action? wordInsertPageBreak;

    private void WireWordRibbon(DocumentPane pane)
    {
        var previousTab = 0;
        pane.WordRibbonFold.Click += (_, _) => SelectRibbon(pane.WordRibbon.Visibility == Visibility.Visible ||
            pane.WordInsertRibbon.Visibility == Visibility.Visible ? -1 : previousTab);
        pane.WordRibbonToggle.Click += (_, _) => SelectRibbon(pane.WordRibbonToggle.IsChecked == true ? 0 : -1);
        pane.WordInsertTab.Click += (_, _) => SelectRibbon(pane.WordInsertTab.IsChecked == true ? 1 : -1);
        pane.WordCopy.Click += (_, _) => CopyWordSelection(pane, cut: false);
        pane.WordCut.Click += (_, _) => CopyWordSelection(pane, cut: true);
        pane.WordPaste.Click += (_, _) => _ = RunWindowAction(() => PasteWordSelectionAsync(pane));
        pane.WordBreak.Click += (_, _) => wordInsertPageBreak?.Invoke();
        pane.WordShowRuler.Click += (_, _) => SetWordRuler(pane.WordShowRuler.IsChecked == true);
        pane.WordSource.Click += (_, _) =>
        {
            if (previewInsertPoint is { } anchor && anchor.Pane == pane && wordEditField is { } field)
            {
                var selected = (uint)System.Text.Encoding.UTF8.GetByteCount(WithLf(field.SelectedText));
                RevealLinkedSource(pane, anchor.Position, anchor.Position + selected);
            }
        };

        void SelectRibbon(int tab)
        {
            if (tab >= 0)
            {
                previousTab = tab;
            }
            pane.WordRibbonFoldGlyph.Glyph = tab < 0 ? "\uE70D" : "\uE70E";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pane.WordRibbonFold,
                tab < 0 ? "Expandir cinta" : "Contraer cinta");
            pane.WordRibbonToggle.IsChecked = tab == 0;
            pane.WordInsertTab.IsChecked = tab == 1;
            pane.WordRibbon.Visibility = VisibilityFor(tab == 0);
            pane.WordInsertRibbon.Visibility = VisibilityFor(tab == 1);
        }
    }

    private void UpdateWordEditingActions(DocumentPane pane)
    {
        var field = previewInsertPoint?.Pane == pane ? wordEditField : null;
        pane.WordCopy.IsEnabled = pane.WordCut.IsEnabled = field?.SelectionLength > 0;
        pane.WordPaste.IsEnabled = field is { IsReadOnly: false };
        pane.WordSource.IsEnabled = field is not null;
        pane.WordImage.IsEnabled = !externalLatex;
        pane.WordBreak.Visibility = VisibilityFor(pane.View == DocumentView.Word && !externalLatex);
        pane.WordBreak.IsEnabled = field is not null && wordInsertPageBreak is not null && !field.IsReadOnly;
        pane.WordShowRuler.Visibility = VisibilityFor(pane.View == DocumentView.Word && !externalLatex);
        pane.WordShowRuler.IsChecked = showWordRuler;
    }

    private void CopyWordSelection(DocumentPane pane, bool cut)
    {
        if (previewInsertPoint?.Pane != pane || wordEditField is not { SelectionLength: > 0 } field)
        {
            return;
        }
        try
        {
            var clipboard = new DataPackage();
            clipboard.SetText(field.SelectedText);
            Clipboard.SetContent(clipboard);
            if (cut)
            {
                field.SelectedText = "";
            }
        }
        catch (COMException)
        {
            FileStatus.Text = "El portapapeles no está disponible.";
        }
    }

    private async Task PasteWordSelectionAsync(DocumentPane pane)
    {
        if (previewInsertPoint?.Pane != pane || wordEditField is not { } field)
        {
            return;
        }
        try
        {
            var clipboard = Clipboard.GetContent();
            if (clipboard.Contains(StandardDataFormats.Bitmap) && previewInsertPoint is { } anchor && anchor.Pane == pane)
            {
                await PasteImageAsync(clipboard, anchor.Position);
            }
            else if (clipboard.Contains(StandardDataFormats.Text))
            {
                var text = await clipboard.GetTextAsync();
                if (!closed && previewInsertPoint?.Pane == pane && wordEditField == field)
                {
                    field.SelectedText = text;
                }
            }
        }
        catch (COMException)
        {
            if (!closed)
            {
                FileStatus.Text = "No se pudo pegar el contenido.";
            }
        }
    }
}
