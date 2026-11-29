using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private TextBox? wordEditField;

    private void WireWordRibbon(DocumentPane pane)
    {
        pane.WordRibbonToggle.Click += (_, _) => SelectRibbon(pane.WordRibbonToggle.IsChecked == true ? 0 : -1);
        pane.WordInsertTab.Click += (_, _) => SelectRibbon(pane.WordInsertTab.IsChecked == true ? 1 : -1);
        pane.WordCopy.Click += (_, _) => CopyWordSelection(pane, cut: false);
        pane.WordCut.Click += (_, _) => CopyWordSelection(pane, cut: true);
        pane.WordPaste.Click += async (_, _) => await PasteWordSelection(pane);

        void SelectRibbon(int tab)
        {
            pane.WordRibbonToggle.IsChecked = tab == 0;
            pane.WordInsertTab.IsChecked = tab == 1;
            pane.WordRibbon.Visibility = VisibilityFor(tab == 0);
            pane.WordInsertRibbon.Visibility = VisibilityFor(tab == 1);
        }
    }

    private void UpdateWordEditingActions(DocumentPane pane)
    {
        var field = previewEditingPane == pane ? wordEditField : null;
        pane.WordCopy.IsEnabled = pane.WordCut.IsEnabled = field?.SelectionLength > 0;
        pane.WordPaste.IsEnabled = field is not null;
        pane.WordImage.IsEnabled = !externalLatex;
    }

    private void CopyWordSelection(DocumentPane pane, bool cut)
    {
        if (previewEditingPane != pane || wordEditField is not { SelectionLength: > 0 } field)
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

    private async Task PasteWordSelection(DocumentPane pane)
    {
        if (previewEditingPane != pane || wordEditField is not { } field)
        {
            return;
        }
        try
        {
            var clipboard = Clipboard.GetContent();
            if (clipboard.Contains(StandardDataFormats.Bitmap) && previewInsertPoint is { } anchor && anchor.Pane == pane)
            {
                PasteImage(clipboard, anchor.Position);
            }
            else if (clipboard.Contains(StandardDataFormats.Text))
            {
                var text = await clipboard.GetTextAsync();
                if (!closed && previewEditingPane == pane && wordEditField == field)
                {
                    field.SelectedText = text;
                }
            }
        }
        catch (COMException)
        {
            FileStatus.Text = "No se pudo pegar el contenido.";
        }
    }
}
