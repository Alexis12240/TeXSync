// SPDX-License-Identifier: Apache-2.0
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using TeXSync.Core.Models;
using TeXSync.Core.Services;
using TeXSync.Interop;
using Windows.System;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private LatexCompletionService? latexCompletions;
    private (string Source, uint Line, string? Error, string? Package)? compilationIssue;
    private string? externalSourcePath;

    private void WireLatexViewer(DocumentPane pane)
    {
        var view = pane.CodeView;
        view.Overlay.Draw += (canvas, args) => LatexOverlayCanvas.Draw(pane, canvas, args.DrawingSession, muted.Color, accent.Color);
        view.FormatCode.Click += (_, _) => _ = RunWindowAction(() => FormatCodeAsync(pane));
        var format = new KeyboardAccelerator
        {
            Key = VirtualKey.F,
            Modifiers = VirtualKeyModifiers.Shift | VirtualKeyModifiers.Menu,
            ScopeOwner = pane.Code,
        };
        format.Invoked += (sender, args) =>
        {
            args.Handled = true;
            _ = RunWindowAction(() => FormatCodeAsync(pane));
        };
        pane.Code.KeyboardAccelerators.Add(format);
        view.FindCode.Click += (_, _) =>
        {
            textFocus = pane;
            OpenFind(replace: false);
        };
        view.WrapCode.Click += (_, _) =>
        {
            pane.Code.TextWrapping = view.WrapCode.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
            view.Overlay.Invalidate();
        };
        view.FigureCode.Click += (_, args) => OnInsertFigure(view.FigureCode, args);
        view.TableCode.Click += (_, _) => InsertCodeSnippet(pane,
            "\n\\begin{tabular}{ll}\n  \\toprule\n  Columna & Valor \\\\\n  \\midrule\n  Elemento & 1 \\\\\n  \\bottomrule\n\\end{tabular}\n", "booktabs");
        view.EquationCode.Click += (_, _) => InsertCodeSnippet(pane, "\n\\begin{align}\n  &= \n\\end{align}\n", "amsmath");
        view.ListingCode.Click += (_, _) => InsertCodeSnippet(pane, "\n\\begin{lstlisting}\n\n\\end{lstlisting}\n", "listings");
        view.CitationCode.Click += (_, _) =>
        {
            InsertCodeSnippet(pane, @"\cite{", suffix: "}");
            _ = RunWindowAction(() => ShowCodeCompletionsAsync(pane));
        };
        view.CompletionList.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is LatexEditorCompletion candidate)
            {
                ApplyCodeCompletion(pane, candidate);
            }
        };
        view.CompletionList.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter && view.CompletionList.SelectedItem is LatexEditorCompletion candidate)
            {
                args.Handled = true;
                ApplyCodeCompletion(pane, candidate);
            }
            else if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                view.CompletionPopup.IsOpen = false;
                pane.Code.Focus(FocusState.Programmatic);
            }
        };
        pane.Code.PreviewKeyDown += (_, args) =>
        {
            if (!view.CompletionPopup.IsOpen)
            {
                return;
            }
            if (args.Key is VirtualKey.Down or VirtualKey.Up)
            {
                var direction = args.Key == VirtualKey.Down ? 1 : -1;
                var next = Math.Clamp(view.CompletionList.SelectedIndex + direction, 0, view.CompletionList.Items.Count - 1);
                view.CompletionList.SelectedIndex = next;
                view.CompletionList.ScrollIntoView(view.CompletionList.SelectedItem);
                args.Handled = true;
            }
            else if (args.Key is VirtualKey.Tab or VirtualKey.Enter &&
                view.CompletionList.SelectedItem is LatexEditorCompletion candidate)
            {
                args.Handled = true;
                ApplyCodeCompletion(pane, candidate);
            }
            else if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                view.CompletionPopup.IsOpen = false;
            }
        };
    }

    private async Task FormatCodeAsync(DocumentPane pane)
    {
        if (pane.Code.IsReadOnly)
        {
            return;
        }
        var source = CodeText(pane);
        var selection = pane.Code.Document.Selection;
        var startIndex = Math.Clamp(selection.StartPosition, 0, source.Length);
        var endIndex = Math.Clamp(selection.EndPosition, startIndex, source.Length);
        if (startIndex < endIndex)
        {
            startIndex = startIndex == 0 ? 0 : source.LastIndexOf('\n', startIndex - 1) + 1;
            endIndex = source[endIndex - 1] == '\n' ? endIndex : source.IndexOf('\n', endIndex) is var after && after >= 0
                ? after : source.Length;
        }
        var start = LatexSourceOffsets.ByteOffset(source, startIndex);
        var end = LatexSourceOffsets.ByteOffset(source, endIndex);
        var result = await Task.Run(() =>
        {
            using var session = new DocumentSession();
            return session.FormatLatexSource(source, start, end);
        });
        if (ApplyEditorEdits(pane, source, result.Edits))
        {
            FileStatus.Text = result.Edits.Count == 0 ? "El código ya está formateado." : "Formato LaTeX aplicado.";
        }
    }

    private async Task ShowCodeCompletionsAsync(DocumentPane pane, bool automatic = false)
    {
        if (pane.Code.IsReadOnly || pane.View != DocumentView.Latex)
        {
            return;
        }
        var source = CodeText(pane);
        var caret = Math.Clamp(pane.Code.Document.Selection.EndPosition, 0, source.Length);
        var request = (source, caret);
        pane.CompletionRequest = request;
        if (automatic)
        {
            await Task.Delay(LatexEditorViewModel.Debounce);
            if (closed || pane.CompletionRequest != request)
            {
                return;
            }
        }
        latexCompletions ??= new LatexCompletionService(distributions);
        var candidates = await latexCompletions.GetAsync(source, caret, LatexProjectRoot(), LatexSourceFile(), detectedDistribution);
        if (closed || pane.View != DocumentView.Latex || pane.CompletionRequest != request ||
            automatic && pane.Code.FocusState == FocusState.Unfocused ||
            CodeText(pane) != source || pane.Code.Document.Selection.EndPosition != caret || pane.Code.IsReadOnly)
        {
            return;
        }
        var view = pane.CodeView;
        if (candidates.Count == 0)
        {
            view.CompletionPopup.IsOpen = false;
            pane.CompletionRequest = null;
            return;
        }
        view.CompletionList.ItemsSource = candidates;
        view.CompletionList.SelectedIndex = 0;
        pane.Code.Document.GetRange(caret, caret).GetRect(PointOptions.ClientCoordinates | PointOptions.Start,
            out var box, out _);
        var viewport = view.Overlay.ActualHeight;
        view.CompletionPopup.HorizontalOffset = Math.Clamp(box.X + 52 + pane.Code.Padding.Left - (pane.CodeScroll?.HorizontalOffset ?? 0),
            0, Math.Max(0, view.ActualWidth - 300));
        var verticalOffset = pane.CodeScroll?.VerticalOffset ?? 0;
        var top = box.Top + pane.Code.Padding.Top - verticalOffset;
        var bottom = box.Bottom + pane.Code.Padding.Top - verticalOffset;
        view.CompletionPopup.VerticalOffset = bottom + 225 <= viewport ? bottom : Math.Max(0, top - 225);
        view.CompletionPopup.IsOpen = true;
    }

    private void ApplyCodeCompletion(DocumentPane pane, LatexEditorCompletion candidate)
    {
        pane.CodeView.CompletionPopup.IsOpen = false;
        if (pane.CompletionRequest is not { } request || CodeText(pane) != request.Source)
        {
            return;
        }
        pane.CompletionRequest = null;
        var edit = candidate.Edit;
        var boundaries = LatexSourceOffsets.Utf16Boundaries(request.Source, [edit.Start]);
        if (boundaries.TryGetValue(edit.Start, out var at) && ApplyEditorEdits(pane, request.Source, [edit]))
        {
            SelectCode(pane, at + edit.Replacement.Length, 0);
        }
    }

    private bool ApplyEditorEdits(DocumentPane pane, string source, IReadOnlyList<LatexSourceChange> edits)
    {
        if (closed || pane.View != DocumentView.Latex || pane.Code.IsReadOnly || source != CodeText(pane))
        {
            return false;
        }
        if (edits.Count == 0)
        {
            return true;
        }
        var offsets = LatexSourceOffsets.Utf16Boundaries(source, edits.SelectMany(edit => new[] { edit.Start, edit.End }));
        var ordered = edits.OrderByDescending(edit => edit.Start).ToArray();
        var last = uint.MaxValue;
        foreach (var edit in ordered)
        {
            if (edit.Start >= last || edit.End > last || edit.Start > edit.End ||
                !offsets.ContainsKey(edit.Start) || !offsets.ContainsKey(edit.End))
            {
                return false;
            }
            last = edit.Start;
        }
        ClearCodeFold(pane);
        ClearSourceHighlight(pane);
        lastCodeWriter = null;
        latexEditor.ApplyPatch(() =>
        {
            foreach (var edit in ordered)
            {
                pane.Code.Document.GetRange(offsets[edit.Start], offsets[edit.End]).SetText(TextSetOptions.None, edit.Replacement);
            }
        });
        OnCodeChanged(pane);
        return true;
    }

    private void InsertCodeSnippet(DocumentPane pane, string snippet, string? package = null, string suffix = "")
    {
        if (pane.Code.IsReadOnly)
        {
            return;
        }
        var source = CodeText(pane);
        var selection = pane.Code.Document.Selection;
        var start = Math.Min(source.Length, selection.StartPosition);
        var end = Math.Min(source.Length, selection.EndPosition);
        var edits = new List<LatexSourceChange>
        {
            new(LatexSourceOffsets.ByteOffset(source, start), LatexSourceOffsets.ByteOffset(source, end), snippet + suffix),
        };
        var extra = 0;
        if (package is not null && !source.Contains(package, StringComparison.Ordinal) &&
            source.IndexOf(@"\begin{document}", StringComparison.Ordinal) is >= 0 and var begin && begin < start)
        {
            var declaration = $"\\usepackage{{{package}}}\n";
            var at = LatexSourceOffsets.ByteOffset(source, begin);
            edits.Add(new LatexSourceChange(at, at, declaration));
            extra = declaration.Length;
        }
        if (ApplyEditorEdits(pane, source, edits))
        {
            SelectCode(pane, start + extra + snippet.Length, 0);
        }
    }

    private string? LatexSourceFile() => externalSourcePath is { } path
        ? DocumentFileName.RelativeSourcePath(LatexProjectRoot(), path) : null;

    private string? LatexProjectRoot() =>
        externalResources ?? SettingsService.FindProjectRoot(projectPath) ??
        (projectPath is null ? null : DocumentFileName.SourceDirectory(projectPath));
}
