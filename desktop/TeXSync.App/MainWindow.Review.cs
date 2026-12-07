using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Interop;
using TeXSync.Core.Models;
using TeXSync.Core.Services;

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
        ScheduleLatexAdvice(pane, pane is null ? null : showExample ? ExampleLatex() : latexDraft ?? codeBase);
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
                var report = ChktexDiagnosticsService.Read(request.Source, jarPath is null ? request.ChktexExecutable : null, jarPath, request.Language);
                notices.AddRange(report.Select(notice => new ReviewNotice(tool, notice)));
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

}
