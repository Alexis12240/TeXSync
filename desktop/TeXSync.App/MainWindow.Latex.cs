using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private string? latexDraft;
    private ulong sourceRevision;

    private void RefreshCode(DocumentPane pane)
    {
        string source;
        if (showExample)
        {
            source = ExampleLatex();
        }
        else if (latexDraft is not null)
        {
            source = latexDraft;
        }
        else
        {
            (sourceRevision, source) = document.ReadLatexSource();
        }
        SetCodeText(pane, source);
        UpdateCodeActions(pane);
    }

    private void SetCodeText(DocumentPane pane, string source)
    {
        var projected = WithLf(source);
        if (WithLf(pane.Code.Text) == projected)
        {
            RefreshLineNumbers(pane, projected);
            return;
        }
        // WinUI can raise TextChanged after the assignment has returned.
        pane.PendingCodeProjection = projected;
        pane.Code.Text = source;
        RefreshLineNumbers(pane, projected);
    }

    private void UpdateCodeActions(DocumentPane pane)
    {
        pane.CodeActions.Visibility = VisibilityFor(!showExample);
        pane.Code.IsReadOnly = showExample || fileOperation;
        pane.ApplyCode.IsEnabled = pane.DiscardCode.IsEnabled = !showExample && !fileOperation && latexDraft is not null;
        pane.CodeStatus.Text = showExample ? "Código LaTeX de la tesis · Ejemplo"
            : latexDraft is null ? "Edita texto y ecuaciones existentes"
            : "Borrador sin aplicar";
    }

    private void OnCodeChanged(DocumentPane pane)
    {
        var text = WithLf(pane.Code.Text);
        RefreshLineNumbers(pane, text);
        var projected = pane.PendingCodeProjection;
        pane.PendingCodeProjection = null;
        if (projected == text || showExample)
        {
            return;
        }
        latexDraft = text;
        foreach (var other in panes)
        {
            if (other != pane && other.View == DocumentView.Latex)
            {
                SetCodeText(other, latexDraft);
            }
            UpdateCodeActions(other);
        }
        UpdateProjectStatus();
    }

    private async void OnApplyCode(object sender, RoutedEventArgs args)
    {
        var draft = latexDraft;
        if (showExample || draft is null)
        {
            return;
        }
        var revision = sourceRevision;
        await RunFileOperation(async () =>
        {
            var text = await Task.Run(() => document.ApplyLatex(revision, draft));
            if (!closed)
            {
                latexDraft = null;
                UpdateEditors(text);
                await AcademicChanged("Cambios LaTeX aplicados.");
            }
        });
    }

    private async void OnDiscardCode(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = "¿Descartar el borrador LaTeX?",
                Content = "Se volverá a mostrar el código de la versión actual del documento.",
                PrimaryButtonText = "Descartar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                latexDraft = null;
                RefreshWorkspace();
                FileStatus.Text = "Borrador descartado.";
            }
        });
    }
}
