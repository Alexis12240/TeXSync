// SPDX-License-Identifier: Apache-2.0
using System.IO.Compression;
using TeXSync.Core.Services;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class PdfViewerTests
{
    [Fact]
    public void SyncTexRoundTripsPdfPointsAndUtf8Span()
    {
        using var zipped = new MemoryStream();
        using (var gzip = new GZipStream(zipped, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write("""
                SyncTeX Version:1
                Input:1:./main.tex
                Unit:1
                Magnification:1000
                Content:
                {1
                (1,4:657820,1315640:657820,197346,65782
                }1
                Postamble:
                """u8);
        }
        const string source = "Párrafo.\n\n\\begin{equation}\nx=2\n\\end{equation}\n";
        using var session = new DocumentSession();
        var sync = session.LoadSyncTex(zipped.ToArray(), source, "main.tex");
        session.Dispose();

        using (sync)
        {
            var forward = sync.Forward(4, 1);
            Assert.Equal(PdfSyncQuality.Exact, forward.Quality);
            Assert.Equal(PdfSyncNodeKind.MathBlock, forward.Kind);
            var rect = Assert.Single(forward.Rectangles);
            Assert.Equal(1u, rect.Page);
            Assert.Equal(10, rect.X, 3);
            Assert.Equal(17, rect.Y, 3);
            var reverse = sync.Reverse(1, 11, 18, new(1, 10, 17, 14, 5));
            Assert.Equal("main.tex", reverse.File);
            Assert.Equal(4u, reverse.Line);
            Assert.Equal(PdfSyncNodeKind.MathBlock, reverse.Kind);
            var span = Assert.IsType<PdfSourceSpan>(reverse.Span);
            Assert.Equal((11u, 3u, 5u), (span.StartByte, span.StartLine, span.EndLine));
            Assert.Equal(PdfSyncQuality.NotFound, sync.Reverse(2, 1, 1).Quality);
        }
    }

    [Fact]
    public void SyncTexReturnsTheAcademicNodeFromTheActiveIrProjection()
    {
        using var session = new DocumentSession();
        session.SetText("Inicio.");
        session.InsertEquation("Inicio.", "x = 1");
        var (_, source) = session.ReadLatexSource();
        var line = source[..source.IndexOf("\\end{equation}", StringComparison.Ordinal)].Count(ch => ch == '\n') + 1;
        var input = System.Text.Encoding.UTF8.GetBytes(
            $"SyncTeX Version:1\nInput:1:./main.tex\nContent:\n{{1\n(1,{line}:657820,1315640:657820,197346,65782\n}}1\n");
        using var sync = session.LoadSyncTex(input, source, "main.tex");
        var hit = sync.Reverse(1, 12, 18);
        Assert.Equal(PdfSyncNodeKind.MathBlock, hit.Kind);
        Assert.False(string.IsNullOrWhiteSpace(hit.NodeId));
        Assert.Equal(hit.NodeId, sync.Forward((uint)line, 1).NodeId);
    }

    [Fact]
    public void SwapRestoresTheSameNormalizedOffsetWithNewPageDimensions()
    {
        var before = new PdfViewportLayout([new(600, 800), new(600, 800)], 800, 500, false, false);
        var after = new PdfViewportLayout([new(600, 800), new(800, 600)], 900, 500, false, false);
        var offset = before[1].Y + before[1].Height * .3;
        var anchor = before.Capture(offset);
        var restored = after.Restore(anchor);
        Assert.Equal(1, anchor.PageIndex);
        Assert.Equal(.3, (restored - after[1].Y) / after[1].Height, 8);
    }

    [Fact]
    public void FacingPagesHitTestTheirOwnBoundsAndRasterIsCappedOnBothAxes()
    {
        var layout = new PdfViewportLayout([new(600, 1200), new(600, 800)], 1200, 1000, false, true);
        Assert.Equal((0, 2), layout.PageRange(0, 500));
        Assert.Equal(1, layout.PageAt(layout[1].X + 3, layout[1].Y + 8));
        var bucket = PdfViewportLayout.RasterBucket(layout[0], 2.5, 4);
        Assert.Equal(2048u, bucket);
    }
}
