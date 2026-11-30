using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class FigureAnchorTests
{
    [Fact]
    public void FigureMovesBetweenWordAndLatexWithoutReplacingTheAsset()
    {
        var folder = Directory.CreateTempSubdirectory("texsync-figure-anchor-");
        try
        {
            var file = Path.Combine(folder.FullName, "figura.png");
            var bytes = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGNgAAIAAAUAAXpeqz8AAAAASUVORK5CYII=");
            File.WriteAllBytes(file, bytes);
            using var document = new DocumentSession();
            const string text = "Inicio.\nEntre.\nFinal.";
            document.SetText(text);
            document.InsertFigure("", file, "Figura estable");
            var page = document.RenderPdfPage(0);
            var asset = Assert.Single(page.Figures).Asset;
            Assert.Equal(TsResultCode.InvalidArg,
                Assert.Throws<TeXSyncNativeException>(() => document.MoveFigure(page, asset, -8, 80)).ResultCode);
            Assert.Equal(page.Revision, document.MoveFigure(page, asset, page.Width / 2, 10));

            var moved = document.MoveFigure(page, asset, page.Width / 2, page.Height - 10);
            var (revision, source) = document.ReadLatexSource();
            Assert.Equal(moved, revision);
            Assert.True(source.IndexOf("Final.", StringComparison.Ordinal) <
                source.IndexOf(@"\begin{figure}", StringComparison.Ordinal));
            Assert.Equal(TsResultCode.StaleRevision,
                Assert.Throws<TeXSyncNativeException>(() => document.MoveFigure(page, asset, 100, 160)).ResultCode);
            Assert.True(Assert.Single(document.RenderPdfPage(0).Figures).Y > Assert.Single(page.Figures).Y);

            document.InsertEquation("Inicio.", "x = 1");
            (revision, source) = document.ReadLatexSource();
            const string end = "\n\\end{figure}\n\n";
            var from = source.IndexOf("\n\n\\begin{figure}", StringComparison.Ordinal);
            var length = source.IndexOf(end, from, StringComparison.Ordinal) + end.Length - from;
            var block = source.Substring(from, length);
            var edited = source.Remove(from, length).Insert(source.IndexOf("Inicio.", StringComparison.Ordinal), block);

            Assert.Equal(text, document.ApplyLatex(revision, edited));
            var figure = Assert.Single(document.ReadAcademicElements().OfType<AcademicElement.Figure>());
            Assert.Equal(0u, figure.TextPosition);
            Assert.Equal("figuras/figura-1.png", figure.LatexPath);
            Assert.Equal(bytes, figure.Image);
            Assert.Single(document.ReadAcademicElements().OfType<AcademicElement.Equation>());
            var updated = document.RenderPdfPage(0);
            Assert.Equal(asset, Assert.Single(updated.Figures).Asset);
            Assert.Equal(Assert.Single(page.Figures).Y, Assert.Single(updated.Figures).Y);

            var current = document.ReadLatexSource();
            var target = edited.IndexOf("Final.", StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => document.ApplyLatex(current.Revision, edited.Insert(target, block)));
            Assert.Equal(current, document.ReadLatexSource());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
