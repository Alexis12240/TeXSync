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
        pane.WordRibbonToggle.Checked += (_, _) => pane.WordRibbon.Visibility = Visibility.Visible;
        pane.WordRibbonToggle.Unchecked += (_, _) => pane.WordRibbon.Visibility = Visibility.Collapsed;
        pane.WordCopy.Click += (_, _) => CopyWordSelection(pane, cut: false);
        pane.WordCut.Click += (_, _) => CopyWordSelection(pane, cut: true);
        pane.WordPaste.Click += async (_, _) => await PasteWordSelection(pane);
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
