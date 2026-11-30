// SPDX-License-Identifier: Apache-2.0
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using TeXSync.Core.Models;
using TeXSync.Core.Services;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private sealed record AdviceRequest(string Source, string? Root, string? File, LatexEngine Engine,
        uint ErrorLine, string? Error, string? Package);
    private sealed record DisplayNotice(string Code, string Message, SourceTextRange? Range,
        LatexEditorSeverity Severity, LatexEditorFix? Fix);

    private DispatcherQueueTimer? adviceTimer;
    private AdviceRequest? adviceRequested;
    private AdviceRequest? adviceCompleted;
    private IReadOnlyList<DisplayNotice> adviceNotices = [];
    private bool adviceRunning;

    private void ScheduleLatexAdvice(DocumentPane? pane, string? source)
    {
        var issue = compilationIssue is { } value && value.Source == source ? value : default;
        var request = pane is null || source is null ? null : new AdviceRequest(source, LatexProjectRoot(),
            LatexSourceFile(), settings.Latex.DefaultEngine, issue.Line, issue.Error, issue.Package);
        if (request == adviceRequested)
        {
            return;
        }
        adviceRequested = request;
        adviceTimer?.Stop();
        StartAdviceTimer();
    }

    private void StartAdviceTimer()
    {
        if (closed || adviceRunning || adviceRequested is null || adviceRequested == adviceCompleted)
        {
            return;
        }
        if (adviceTimer is null)
        {
            adviceTimer = DispatcherQueue.CreateTimer();
            adviceTimer.Interval = LatexEditorViewModel.Debounce;
            adviceTimer.IsRepeating = false;
            adviceTimer.Tick += (_, _) => _ = RunWindowAction(ReadLatexAdviceAsync);
        }
        adviceTimer.Start();
    }

    private async Task ReadLatexAdviceAsync()
    {
        if (adviceRunning || adviceRequested is not { } request || closed)
        {
            return;
        }
        adviceRunning = true;
        try
        {
            var stamp = syncCoordinator.Publish(lastCodeWriter?.PaneId ?? Guid.Empty);
            var notices = await Task.Run(() =>
            {
                using var session = new DocumentSession();
                var snapshot = session.SyncLatexSource(stamp, request.Source, request.Root, request.File, request.Engine,
                    request.Package, request.ErrorLine, request.Error);
                var boundaries = LatexSourceOffsets.Utf16Boundaries(request.Source,
                    snapshot.Diagnostics.SelectMany(item => new[] { item.Start, item.End }));
                return snapshot.Diagnostics.Select(item =>
                {
                    var range = boundaries.TryGetValue(item.Start, out var start) &&
                        boundaries.TryGetValue(item.End, out var end) ? new SourceTextRange(start, end - start) : (SourceTextRange?)null;
                    return new DisplayNotice(item.Code, item.Message, range, item.Severity, item.Fix);
                }).ToArray();
            });
            if (!closed && request == adviceRequested)
            {
                adviceCompleted = request;
                adviceNotices = notices;
                foreach (var pane in panes)
                {
                    UpdateReviewStatus(pane);
                }
            }
        }
        catch (InvalidOperationException error)
        {
            if (!closed && request == adviceRequested)
            {
                adviceCompleted = request;
                adviceNotices = [];
                ReportWindowError(error);
            }
        }
        finally
        {
            adviceRunning = false;
            StartAdviceTimer();
        }
    }

    private IEnumerable<DisplayNotice> CurrentLatexNotices()
    {
        if (adviceRequested is not null && adviceRequested == adviceCompleted)
        {
            foreach (var notice in adviceNotices)
            {
                yield return notice;
            }
        }
        if (reviewCompleted is { } review && review == reviewRequested && reviewAvailable)
        {
            foreach (var notice in reviewNotices.Take(100))
            {
                var chktex = notice.Tool.StartsWith("ChkTeX", StringComparison.Ordinal);
                var range = ChktexDiagnosticsService.Locate(review.Source, notice.Diagnostic);
                var severity = chktex && notice.Tool == "ChkTeX · Error" ? LatexEditorSeverity.Error : LatexEditorSeverity.Warning;
                yield return new DisplayNotice($"{notice.Tool} {notice.Diagnostic.Rule}",
                    notice.Diagnostic.Message, range, severity, null);
            }
        }
    }

    private void UpdateReviewStatus(DocumentPane pane)
    {
        var active = pane.View == DocumentView.Latex;
        var notices = active ? CurrentLatexNotices().ToArray() : [];
        pane.ReviewStatus.IsEnabled = notices.Length > 0;
        pane.ReviewStatus.Label = notices.Length > 0 ? $"Avisos ({notices.Length})" : "Diagnósticos";
        pane.LatexMarks = notices.Where(notice => notice.Range is { Length: > 0 })
            .Select(notice => new LatexOverlayMark(notice.Range!.Value, notice.Severity)).ToArray();
        if (active)
        {
            pane.CodeView.Overlay.Invalidate();
        }
    }

    private void ShowLatexNotices(DocumentPane pane)
    {
        var source = CodeText(pane);
        var notices = CurrentLatexNotices().Take(120).ToArray();
        if (notices.Length == 0)
        {
            return;
        }
        var list = new StackPanel { Spacing = 4 };
        var flyout = new Flyout
        {
            Content = new ScrollViewer { MaxHeight = 300, MaxWidth = 440, Content = list },
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
        };
        foreach (var notice in notices)
        {
            var label = Label($"{notice.Code}\n{notice.Message}" + (notice.Fix is null ? "" : "\nCorrección disponible"), 12, ink);
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) =>
            {
                if (CodeText(pane) != source)
                {
                    return;
                }
                flyout.Hide();
                if (notice.Range is { } range)
                {
                    SelectCode(pane, range.Start, range.Length);
                }
                if (notice.Fix is { } fix && !pane.Code.IsReadOnly)
                {
                    pane.DispatcherQueue.TryEnqueue(() => ShowQuickFix(pane, source, notice, fix));
                }
            };
            list.Children.Add(button);
        }
        flyout.ShowAt(pane.ReviewStatus);
    }

    private void ShowQuickFix(DocumentPane pane, string source, DisplayNotice notice, LatexEditorFix fix)
    {
        var tip = pane.CodeView.QuickFixTip;
        tip.Target = pane.CodeStatus;
        tip.Subtitle = notice.Message;
        var button = new Button { Content = fix.Title };
        button.Click += (_, _) => _ = RunWindowAction(async () =>
        {
            tip.IsOpen = false;
            if (closed || pane.Code.IsReadOnly || source != CodeText(pane))
            {
                return;
            }
            if (fix.Edit is { } edit)
            {
                ApplyEditorEdits(pane, source, [edit]);
                return;
            }
            if (fix.PackageFile is { } file)
            {
                if (detectedDistribution is null) await CheckLatexEngineAsync();
                if (detectedDistribution is not { HasPackageManager: true })
                {
                    FileStatus.Text = "Instala una distribución con tlmgr en Configuración.";
                    return;
                }
                await PrepareLatexEngineAsync(file);
                latexCompletions?.Invalidate();
            }
        });
        tip.Content = button;
        tip.IsOpen = true;
    }
}
