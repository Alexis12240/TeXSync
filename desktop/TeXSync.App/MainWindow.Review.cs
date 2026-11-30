using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Interop;
using TeXSync.Core.Models;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private sealed record ReviewRequest(string Source, string Language, string? GrammarJar, bool CheckTex, string? ChktexExecutable, ChktexSeverity Severity);
    private sealed record ReviewNotice(string Tool, LatexDiagnostic Diagnostic);
    private DispatcherQueueTimer? reviewTimer;
    private ReviewRequest? reviewRequested;
    private ReviewRequest? reviewCompleted;
    private IReadOnlyList<ReviewNotice> reviewNotices = [];
    private bool reviewRunning;
    private bool reviewAvailable;
    private bool reviewEnabled = true;
    private int reviewLanguage;

    private void ScheduleLatexReview()
    {
        var pane = panes.FirstOrDefault(item => item.Visibility == Visibility.Visible && item.View == DocumentView.Latex);
        var source = pane is null || !reviewEnabled ? null : showExample ? ExampleLatex() : latexDraft ?? codeBase;
        var jar = Environment.GetEnvironmentVariable("TEXSYNC_TEXTIDOTE_JAR");
        var request = source is null ? null
            : new ReviewRequest(source, reviewLanguage == 1 ? "en" : "es", string.IsNullOrWhiteSpace(jar) ? null : jar,
                settings.Latex.ChktexEnabled, detectedDistribution?.ChktexVersion is not null
                    ? detectedDistribution.Bin + "\\chktex.exe" : null, settings.Latex.ChktexSeverity);
        if (request != reviewRequested)
        {
            reviewRequested = request;
            reviewTimer?.Stop();
            if (!reviewRunning && request is not null && request != reviewCompleted)
            {
                StartReviewTimer();
            }
        }
        foreach (var item in panes)
        {
            UpdateReviewStatus(item);
        }
    }

    private void StartReviewTimer()
    {
        if (reviewTimer is null)
        {
            reviewTimer = DispatcherQueue.CreateTimer();
            reviewTimer.Interval = TimeSpan.FromMilliseconds(750);
            reviewTimer.IsRepeating = false;
            reviewTimer.Tick += (_, _) => _ = RunWindowAction(RunLatexReviewAsync);
        }
        reviewTimer.Start();
    }

    private async Task RunLatexReviewAsync()
    {
        if (closed || reviewRunning || reviewRequested is not { } request || request == reviewCompleted)
        {
            return;
        }
        reviewRunning = true;
        try
        {
            var result = await Task.Run(() => ReviewSource(request));
            if (!closed && request == reviewRequested)
            {
                reviewCompleted = request;
                reviewAvailable = result.Available;
                reviewNotices = result.Notices;
                foreach (var pane in panes)
                {
                    UpdateReviewStatus(pane);
                }
            }
        }
        catch
        {
            if (!closed && request == reviewRequested)
            {
                reviewCompleted = request;
                reviewAvailable = false;
                reviewNotices = [];
                foreach (var pane in panes)
                {
                    UpdateReviewStatus(pane);
                }
            }
            throw;
        }
        finally
        {
            reviewRunning = false;
            if (!closed && reviewRequested is not null && reviewRequested != reviewCompleted)
            {
                StartReviewTimer();
            }
        }
    }

    private static (bool Available, List<ReviewNotice> Notices) ReviewSource(ReviewRequest request)
    {
        var notices = new List<ReviewNotice>();
        var available = request.CheckTex && Read(request.Severity == ChktexSeverity.Error ? "ChkTeX · Error" : "ChkTeX", null);
        if (request.GrammarJar is { } jar)
        {
            available |= Read("TeXtidote", jar);
        }
        notices.Sort((left, right) => left.Diagnostic.Line.CompareTo(right.Diagnostic.Line));
        return (available, notices);

        bool Read(string tool, string? jarPath)
        {
            try
            {
                var report = DocumentSession.ReviewLatexSource(request.Source, jarPath is null ? request.ChktexExecutable : null, jarPath, request.Language);
                notices.AddRange(report.Select(notice => new ReviewNotice(tool, notice)));
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    private void UpdateReviewStatus(DocumentPane pane)
    {
        var current = pane.View == DocumentView.Latex && reviewRequested is not null && reviewRequested == reviewCompleted;
        pane.ReviewStatus.Visibility = VisibilityFor(current && reviewAvailable && reviewNotices.Count > 0);
        if (current)
        {
            pane.ReviewStatus.Content = reviewNotices.Count == 1 ? "1 aviso" : $"{reviewNotices.Count} avisos";
        }
        ToolTipService.SetToolTip(pane.CodePosition, !current ? null :
            !reviewAvailable ? "Revisión automática no disponible." :
            reviewNotices.Count == 0 ? "Revisión automática sin avisos." : "Revisión automática");
    }

    private void ShowLatexNotices(DocumentPane pane)
    {
        if (reviewCompleted is not { } request || request != reviewRequested)
        {
            return;
        }
        var list = new ListView { MaxHeight = 260, MaxWidth = 440, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None };
        foreach (var notice in reviewNotices.Take(100))
        {
            var item = notice.Diagnostic;
            var location = item.Line == 0 ? "" : $" · Línea {item.Line}, columna {item.Column}";
            list.Items.Add(new ListViewItem { Content = Label($"{notice.Tool}{location}\n{item.Message}", 12, ink), Tag = item });
        }

        var flyout = new Flyout { Content = list, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        list.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is not ListViewItem { Tag: LatexDiagnostic { Line: > 0 } diagnostic } ||
                reviewRequested != request || CodeText(pane) != request.Source)
            {
                return;
            }
            var start = 0;
            for (var line = 1u; line < diagnostic.Line; line++)
            {
                var next = request.Source.IndexOf('\n', start);
                if (next < 0)
                {
                    return;
                }
                start = next + 1;
            }
            var end = request.Source.IndexOf('\n', start);
            end = end < 0 ? request.Source.Length : end;
            var column = (int)Math.Clamp((long)diagnostic.Column - 1, 0, end - start);
            flyout.Hide();
            SelectCode(pane, start + column, 0);
        };
        flyout.ShowAt(pane.ReviewStatus);
    }
}
