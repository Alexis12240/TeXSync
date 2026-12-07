// SPDX-License-Identifier: Apache-2.0
using System.Runtime.InteropServices;
using TeXSync.Core.Models;
using TeXSync.Core.Services;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class LatexViewerTests
{
    [Fact]
    public void CanonicalAbiExposesTheEditorEntryPoints()
    {
        var library = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "texsync_core.dll"));
        try
        {
            foreach (var symbol in new[]
            {
                "texsync_ir_sync_from_latex", "texsync_ir_format_latex", "texsync_ir_complete", "texsync_buffer_free",
            })
            {
                Assert.True(NativeLibrary.TryGetExport(library, symbol, out _), symbol);
            }
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    [Fact]
    public void SnapshotDiagnosticsCarryEditsAndRejectReplay()
    {
        using var session = new DocumentSession();
        var source = "\\documentclass{memoir}\n\\usepackage{fontspec}\n% notas\n\\includegraphics{río.png}";
        var stamp = new DocumentChange(Guid.NewGuid(), Guid.NewGuid(), 4);
        var result = session.SyncLatexSource(stamp, source, engine: LatexEngine.PdfLatex,
            missing: "fontspec.sty", errorLine: 2, error: "Paquete faltante");
        Assert.Equal("memoir", result.DocumentClass);
        Assert.Equal(4UL, result.Revision);
        Assert.Contains(result.Diagnostics, item => item.Code == "TSX002" && item.Fix?.Edit?.Replacement == @"[width=0.65\textwidth]");
        Assert.Contains(result.Diagnostics, item => item.Code == "TSX003" && item.Fix?.Edit?.Replacement.Contains("xelatex") == true);
        Assert.Contains(result.Diagnostics, item => item.Code == "TSX004" && item.Fix?.PackageFile == "fontspec.sty");
        Assert.Contains(result.Diagnostics, item => item.Code == "TeX");
        Assert.Throws<TeXSyncNativeException>(() => session.SyncLatexSource(stamp, source));
    }

    [Fact]
    public void FormatterAndCompletionsUseUtf8RangesWithUnicodeText()
    {
        using var session = new DocumentSession();
        const string source = "% río 🐢\n\\begin{align}\nx&=2\nlarga&=1\n\\end{align}\n\\label{ecuación}\n\\ref{ec}";
        var caret = source.Length - 1;
        var completion = Assert.Single(session.CompleteLatexSource(source, LatexSourceOffsets.ByteOffset(source, caret)));
        Assert.Equal("ecuación", completion.Label);
        var boundaries = LatexSourceOffsets.Utf16Boundaries(source, [completion.Edit.Start, completion.Edit.End]);
        Assert.Equal("ec", source[boundaries[completion.Edit.Start]..boundaries[completion.Edit.End]]);
        var formatted = session.FormatLatexSource(source);
        Assert.Contains("  x     & =2\n  larga & =1", formatted.Text);
        Assert.StartsWith("% río 🐢", formatted.Text);
        Assert.Equal(2, formatted.Edits.Count);
    }

    [Fact]
    public void CrossPaneRangeIsBoundToTheDisplayedSourceAndDoesNotPublishAChange()
    {
        const string source = "río 🐢\nTexto";
        var state = new LatexEditorViewModel();
        var notice = new LatexDiagnostic(1, 5, "1", "Ejemplo");
        var range = ChktexDiagnosticsService.Locate(source, notice);
        Assert.Equal(new SourceTextRange(4, 2), range);
        var highlight = new CrossPaneHighlightEvent(source, range!.Value);
        Assert.True(highlight.Matches(source));
        Assert.False(highlight.Matches(source + "% otra versión"));
        state.ApplyPatch(() => Assert.True(state.IsApplyingPatch));
        Assert.False(state.IsApplyingPatch);
        Assert.Null(state.TakePending());
    }
}
