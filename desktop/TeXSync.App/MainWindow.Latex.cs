using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private string? latexDraft;
    private ulong sourceRevision;
    private string codeBase = "";
    private readonly List<string> codeUndo = [];
    private readonly List<string> codeRedo = [];
    private DocumentPane? lastCodeWriter;
    private long lastCodeEdit;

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
            var (revision, current) = document.ReadLatexSource();
            if (sourceRevision != revision || codeBase != current)
            {
                ResetCodeHistory();
            }
            sourceRevision = revision;
            codeBase = source = current;
        }
        SetCodeText(pane, source);
        UpdateCodeActions(pane);
        RevealCodeLocation(pane);
        RefreshFind(pane, reveal: false);
    }

    private void SetCodeText(DocumentPane pane, string source)
    {
        var projected = WithLf(source);
        if (CodeText(pane) == projected)
        {
            RefreshLineNumbers(pane, projected);
            ColorCode(pane, projected);
            return;
        }
        ClearCodeFold(pane);
        // WinUI can raise TextChanged after the assignment has returned.
        pane.PendingCodeProjection = projected;
        var readOnly = pane.Code.IsReadOnly;
        pane.Code.IsReadOnly = false;
        try
        {
            pane.Code.Document.SetText(Microsoft.UI.Text.TextSetOptions.None, projected);
            RefreshLineNumbers(pane, projected);
            ColorCode(pane, projected);
        }
        finally
        {
            pane.Code.IsReadOnly = readOnly;
        }
        pane.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!closed && pane.View == DocumentView.Latex && CodeText(pane) == projected)
            {
                pane.LastColoredSource = null;
                ColorCode(pane, projected);
            }
        });
    }

    private void UpdateCodeActions(DocumentPane pane)
    {
        pane.CodeActions.Visibility = VisibilityFor(!showExample);
        pane.Code.IsReadOnly = showExample || fileOperation;
        pane.ApplyCode.IsEnabled = pane.DiscardCode.IsEnabled = !showExample && !fileOperation && latexDraft is not null;
        pane.CodeStatus.Text = showExample ? "Código LaTeX de la tesis · Ejemplo"
            : latexDraft is null ? "documento.tex"
            : "Borrador sin aplicar";
    }

    private void OnCodeChanged(DocumentPane pane)
    {
        var text = CodeText(pane);
        if (pane.LastColoredSource == text && pane.PendingCodeProjection is null)
        {
            return;
        }
        ClearCodeFold(pane);
        RefreshLineNumbers(pane, text);
        var projected = pane.PendingCodeProjection;
        pane.PendingCodeProjection = null;
        if (projected == text || showExample)
        {
            ColorCode(pane, text);
            return;
        }
        var previous = latexDraft ?? codeBase;
        if (previous == text)
        {
            ColorCode(pane, text);
            return;
        }
        var now = Environment.TickCount64;
        if (lastCodeWriter != pane || now - lastCodeEdit > 600 || Math.Abs(text.Length - previous.Length) > 1)
        {
            RememberCode(codeUndo, previous);
        }
        lastCodeWriter = pane;
        lastCodeEdit = now;
        codeRedo.Clear();
        latexDraft = text == codeBase ? null : text;
        ColorCode(pane, text);
        foreach (var other in panes)
        {
            if (other != pane && other.View == DocumentView.Latex)
            {
                SetCodeText(other, text);
            }
            UpdateCodeActions(other);
        }
        UpdateProjectStatus();
        foreach (var paneWithFind in panes)
        {
            RefreshFind(paneWithFind, reveal: false);
        }
        ScheduleLatexReview();
    }

    private static void RememberCode(List<string> history, string text)
    {
        if (history.Count == 32)
        {
            history.RemoveAt(0);
        }
        history.Add(text);
        while (history.Count > 1 && history.Sum(value => (long)value.Length) > 2_000_000)
        {
            history.RemoveAt(0);
        }
    }

    private void RestoreCodeHistory(DocumentPane pane, bool redo, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (showExample || fileOperation)
        {
            return;
        }
        var history = redo ? codeRedo : codeUndo;
        if (history.Count == 0)
        {
            return;
        }
        RememberCode(redo ? codeUndo : codeRedo, latexDraft ?? codeBase);
        var restored = history[^1];
        history.RemoveAt(history.Count - 1);
        lastCodeWriter = null;
        latexDraft = restored == codeBase ? null : restored;
        var caret = Math.Clamp(pane.Code.Document.Selection.StartPosition, 0, restored.Length);
        foreach (var target in panes)
        {
            if (target.View == DocumentView.Latex)
            {
                SetCodeText(target, restored);
            }
            UpdateCodeActions(target);
        }
        pane.Code.Document.Selection.SetRange(caret, caret);
        UpdateProjectStatus();
        foreach (var paneWithFind in panes)
        {
            RefreshFind(paneWithFind, reveal: false);
        }
        ScheduleLatexReview();
    }

    private void ResetCodeHistory()
    {
        codeUndo.Clear();
        codeRedo.Clear();
        lastCodeWriter = null;
    }

    private async void OnApplyCode(object sender, RoutedEventArgs args) =>
        await RunFileOperation(ApplyPendingLatexAsync);

    private async Task ApplyPendingLatexAsync()
    {
        if (latexDraft is not { } draft)
        {
            return;
        }
        var revision = sourceRevision;
        var text = await Task.Run(() => document.ApplyLatex(revision, draft));
        if (!closed)
        {
            latexDraft = null;
            ResetCodeHistory();
            UpdateEditors(text);
            await AcademicChanged("Cambios LaTeX aplicados.", reuseThumbnails: true);
        }
    }

    private static void RevealCodeLocation(DocumentPane pane)
    {
        if (pane.CodeTargetPath is not { } path)
        {
            return;
        }
        pane.CodeTargetPath = null;
        var location = CodeText(pane).IndexOf("{" + path + "}", StringComparison.Ordinal);
        if (location >= 0)
        {
            SelectCode(pane, location + 1, path.Length);
        }
    }

    private async void OnDiscardCode(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                Title = "¿Descartar el borrador LaTeX?",
                Content = "Se volverá a mostrar el código de la versión actual del documento.",
                PrimaryButtonText = "Descartar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                latexDraft = null;
                ResetCodeHistory();
                RefreshWorkspace();
                FileStatus.Text = "Borrador descartado.";
            }
        });
    }
}
