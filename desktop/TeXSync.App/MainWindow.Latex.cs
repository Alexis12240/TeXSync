using Microsoft.UI.Xaml;
using TeXSync.Core.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private readonly LatexEditorViewModel latexEditor = new();
    private string? latexDraft;
    private ulong sourceRevision;
    private string codeBase = "";
    private readonly List<string> codeUndo = [];
    private readonly List<string> codeRedo = [];
    private DocumentPane? lastCodeWriter;
    private long lastCodeEdit;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? latexSyncTimer;
    private string? latexSyncError;

    private async Task PasteCodeTextAsync(DocumentPane pane)
    {
        if (pane.Code.IsReadOnly)
        {
            return;
        }
        var original = CodeText(pane);
        var selection = pane.Code.Document.Selection;
        var start = selection.StartPosition;
        var end = selection.EndPosition;
        try
        {
            var clipboard = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!clipboard.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                FileStatus.Text = "LaTeX admite texto. Usa Insertar → Figura para agregar una imagen.";
                return;
            }
            var text = await clipboard.GetTextAsync();
            if (!closed && !pane.Code.IsReadOnly && pane.View == DocumentView.Latex &&
                original == CodeText(pane) && selection.StartPosition == start && selection.EndPosition == end)
            {
                var pasted = WithLf(text);
                // An untouched blank document already contains the generated LaTeX scaffold.
                var replaceScaffold = !externalLatex && projectPath is null && !ProjectHasUnsavedChanges &&
                    latexDraft is null && pane.Editor.Text.Length == 0 && IsCompleteSource(pasted);
                if (replaceScaffold)
                {
                    selection.SetRange(0, original.Length);
                }
                selection.SetText(Microsoft.UI.Text.TextSetOptions.None, pasted);
                SelectCode(pane, replaceScaffold ? 0 : selection.EndPosition, 0, focus: false);
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            if (!closed)
            {
                FileStatus.Text = "No se pudo leer el texto del portapapeles.";
            }
        }
    }

    private void ScheduleLatexSync()
    {
        latexSyncError = null;
        foreach (var pane in panes)
        {
            UpdateCodeActions(pane);
        }
        latexSyncTimer?.Stop();
        if (latexDraft is null || showExample || externalLatex && !settings.Editor.AutoCompile)
        {
            return;
        }
        if (latexSyncTimer is null)
        {
            latexSyncTimer = DispatcherQueue.CreateTimer();
            latexSyncTimer.IsRepeating = false;
            latexSyncTimer.Tick += (_, _) => _ = RunWindowAction(async () =>
            {
                if (closed || latexDraft is null || showExample)
                {
                    return;
                }
                if (fileOperation || closePrompt || preparingEngine)
                {
                    latexSyncTimer.Start();
                    return;
                }
                if (externalLatex)
                {
                    await CompileDraft();
                    return;
                }
                await RunFileOperation(async () =>
                {
                    try
                    {
                        await ApplyPendingLatexAsync();
                    }
                    catch (InvalidOperationException error)
                    {
                        latexSyncError = error.Message;
                    }
                });
                if (!closed && settings.Editor.AutoCompile && latexSyncError is not null &&
                    latexDraft is { } draft && IsCompleteSource(draft))
                {
                    await CompileDraft();
                }
            });
        }
        latexEditor.Schedule(syncCoordinator.Publish(lastCodeWriter?.PaneId ?? Guid.Empty));
        latexSyncTimer.Interval = externalLatex
            ? TimeSpan.FromMilliseconds(settings.Editor.AutoCompileDelayMs) : LatexEditorViewModel.Debounce;
        latexSyncTimer.Start();
    }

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

    private void SetCodeText(DocumentPane pane, string source, DocumentChange? update = null)
    {
        var stamp = update ?? syncCoordinator.Publish(Guid.Empty);
        if (!syncCoordinator.ShouldApply(stamp, pane.PaneId, pane.AppliedRevision))
        {
            return;
        }
        pane.AppliedRevision = stamp.Revision;
        var projected = WithLf(source);
        var previous = CodeText(pane);
        if (previous == projected)
        {
            RefreshLineNumbers(pane, projected);
            ColorCode(pane, projected);
            return;
        }
        ClearSourceHighlight(pane);
        ClearCodeFold(pane);
        // WinUI can raise TextChanged after the assignment has returned.
        pane.PendingCodeProjection = projected;
        pane.PendingCodeChange = stamp with { OriginPaneId = pane.PaneId };
        pane.LastColoredSource = null;
        var readOnly = pane.Code.IsReadOnly;
        var maintainSelection = pane.Code.FocusState != FocusState.Unfocused || lastCodeWriter == pane;
        var selection = pane.Code.Document.Selection;
        var start = selection.StartPosition;
        var end = selection.EndPosition;
        pane.Code.IsReadOnly = false;
        try
        {
            latexEditor.ApplyPatch(() =>
            {
                var sharedPrefix = 0;
                while (sharedPrefix < previous.Length && sharedPrefix < projected.Length && previous[sharedPrefix] == projected[sharedPrefix])
                {
                    sharedPrefix++;
                }
                var previousEnd = previous.Length;
                var projectedEnd = projected.Length;
                while (previousEnd > sharedPrefix && projectedEnd > sharedPrefix && previous[previousEnd - 1] == projected[projectedEnd - 1])
                {
                    previousEnd--;
                    projectedEnd--;
                }
                if (sharedPrefix > 0 &&
                    (sharedPrefix < previous.Length && char.IsLowSurrogate(previous[sharedPrefix]) ||
                     sharedPrefix < projected.Length && char.IsLowSurrogate(projected[sharedPrefix])))
                {
                    sharedPrefix--;
                }
                if (previousEnd < previous.Length && char.IsLowSurrogate(previous[previousEnd]) ||
                    projectedEnd < projected.Length && char.IsLowSurrogate(projected[projectedEnd]))
                {
                    previousEnd++;
                    projectedEnd++;
                }
                pane.Code.Document.GetRange(sharedPrefix, previousEnd).SetText(Microsoft.UI.Text.TextSetOptions.None,
                    projected[sharedPrefix..projectedEnd]);
                RefreshLineNumbers(pane, projected);
                if (maintainSelection && previous.Length > 0)
                {
                    int Remap(int offset) => offset <= sharedPrefix ? offset
                        : offset < previousEnd ? projectedEnd : Math.Min(projected.Length, projectedEnd + offset - previousEnd);
                    SelectCode(pane, Remap(start), Remap(end) - Remap(start), focus: false);
                }
            });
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
        pane.ApplyCode.Label = externalLatex ? "Compilar" : "Aplicar";
        pane.Code.IsReadOnly = showExample || fileOperation;
        pane.CodeView.FormatCode.IsEnabled = !pane.Code.IsReadOnly;
        pane.DiscardCode.IsEnabled = !showExample && !fileOperation && latexDraft is not null;
        pane.ApplyCode.IsEnabled = pane.DiscardCode.IsEnabled && !compilingLatex;
        pane.CodeStatus.Text = showExample ? "Código LaTeX de la tesis · Ejemplo"
            : latexDraft is null ? "documento.tex"
            : externalLatex ? (compilingLatex ? "Compilando LaTeX…" : compiledSource == latexDraft ? "PDF actualizado"
                : attemptedSource == latexDraft ? "Revisa la compilación" : "Actualización pendiente…")
            : latexSyncError is null ? "Sincronizando LaTeX…"
            : "La vista conserva la última versión válida";
        ToolTipService.SetToolTip(pane.CodeStatus, latexDraft is null ? null : externalLatex ? compiledNotice : latexSyncError);
    }

    private void OnCodeChanged(DocumentPane pane)
    {
        if (latexEditor.IsApplyingPatch)
        {
            return;
        }
        var text = CodeText(pane);
        if (pane.LastColoredSource == text && pane.PendingCodeProjection is null)
        {
            return;
        }
        var resumeCompletions = pane.CodeView.CompletionPopup.IsOpen || pane.CompletionRequest is not null;
        ClearCodeFold(pane);
        ClearSourceHighlight(pane);
        pane.CodeView.CompletionPopup.IsOpen = false;
        pane.CompletionRequest = null;
        RefreshLineNumbers(pane, text);
        var projected = pane.PendingCodeProjection;
        pane.PendingCodeProjection = null;
        var echo = IsProjectionEcho(pane, pane.PendingCodeChange, projected, text);
        pane.PendingCodeChange = null;
        if (echo || showExample)
        {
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
        var change = syncCoordinator.Publish(pane.PaneId);
        pane.AppliedRevision = change.Revision;
        ColorCode(pane, text);
        foreach (var other in panes)
        {
            if (other != pane && other.View == DocumentView.Latex)
            {
                SetCodeText(other, text, change);
            }
            UpdateCodeActions(other);
        }
        UpdateProjectStatus();
        foreach (var paneWithFind in panes)
        {
            RefreshFind(paneWithFind, reveal: false);
        }
        ScheduleLatexReview();
        ScheduleLatexSync();
        var caret = pane.Code.Document.Selection.EndPosition;
        if (pane.Code.FocusState != FocusState.Unfocused && caret > 0 && caret <= text.Length &&
            (resumeCompletions || text[caret - 1] is '\\' or '{' or ','))
        {
            _ = RunWindowAction(() => ShowCodeCompletionsAsync(pane, automatic: true));
        }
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
        ScheduleLatexSync();
    }

    private void ResetCodeHistory()
    {
        codeUndo.Clear();
        codeRedo.Clear();
        lastCodeWriter = null;
    }

    private void OnApplyCode(object sender, RoutedEventArgs args) =>
        _ = externalLatex ? RunWindowAction(() => CompileDraft(fastPreview: false))
            : RunFileOperation(ApplyPendingLatexAsync);

    private async Task ApplyPendingLatexAsync()
    {
        if (latexDraft is not { } draft)
        {
            return;
        }
        var revision = sourceRevision;
        var change = latexEditor.TakePending() ?? syncCoordinator.Publish(lastCodeWriter?.PaneId ?? Guid.Empty);
        var engine = settings.Latex.DefaultEngine;
        var result = await Task.Run(() => document.SyncLatexSource(change, draft, engine: engine, nativeRevision: revision));
        if (result.ProjectionError is { } error)
        {
            throw new InvalidOperationException(error);
        }
        var text = result.AppliedText ?? throw new InvalidOperationException("TeXSync no recibió la proyección LaTeX.");
        if (!closed)
        {
            latexDraft = null;
            latexSyncError = null;
            (sourceRevision, codeBase) = document.ReadLatexSource();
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

    private void OnDiscardCode(object sender, RoutedEventArgs args)
    {
        _ = RunFileOperation(async () =>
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
                ClearExternalCompilation();
                ScheduleLatexSync();
                ResetCodeHistory();
                ScheduleAutoSave();
                RefreshWorkspace();
                FileStatus.Text = "Borrador descartado.";
            }
        });
    }
}
