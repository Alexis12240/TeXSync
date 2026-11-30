using System.Text;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class SourceLinkTests
{
    [Fact]
    public void MapsRenderedTextAndImageAcrossUnicodeAndLatexEscapes()
    {
        using var document = new DocumentSession();
        const string text = "Árbol 🐢 & río";
        const string suffix = "río";
        document.SetText(text);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAQSURBVBhXY2Bg6P7PgBUAACQMAYuLa9I5AAAAAElFTkSuQmCC");
        var anchor = (uint)Encoding.UTF8.GetByteCount(text[..^suffix.Length]);
        document.InsertClipboardFigure(anchor, png);

        var origin = document.ReadLatexSource();
        var location = document.LocateLatex(origin.Revision, 0, anchor);
        Assert.NotNull(location);
        Assert.Equal(@"Árbol 🐢 \& ", origin.Source.Substring(location.Value.Start, location.Value.Length));
        var suffixLocation = document.LocateLatex(origin.Revision, anchor, (uint)Encoding.UTF8.GetByteCount(text));
        Assert.NotNull(suffixLocation);
        Assert.Equal(suffix, origin.Source.Substring(suffixLocation.Value.Start, suffixLocation.Value.Length));
        var image = document.LocateLatex(origin.Revision, asset: 0);
        Assert.NotNull(image);
        Assert.Contains(@"\includegraphics", origin.Source.Substring(image.Value.Start, image.Value.Length));

        var center = Assert.Single(document.RenderPdfPage(0).Figures).X;
        document.SetFigureAlignment(origin.Revision, 0, FigurePosition.Left);
        var left = document.ReadLatexSource();
        Assert.Contains(@"\raggedright", left.Source);
        Assert.True(Assert.Single(document.RenderPdfPage(0).Figures).X < center);
        document.ApplyLatex(left.Revision, left.Source.Replace(@"\raggedright", @"\raggedleft"));
        Assert.True(Assert.Single(document.RenderPdfPage(0).Figures).X > center);
        Assert.Equal(TsResultCode.StaleRevision,
            Assert.Throws<TeXSyncNativeException>(() => document.LocateLatex(origin.Revision, asset: 0)).ResultCode);
    }

    [Fact]
    public void InsertsRealCitationsAndAnEquationIntoAPastedSourceWithAnExistingBibliography()
    {
        using var document = new DocumentSession();
        const string source = """
            \documentclass{article}
            \usepackage{amsmath}
            \begin{document}
            Texto con acento.
            \begin{thebibliography}{9}
            \bibitem{prev} Referencia del documento.
            \end{thebibliography}
            \end{document}
            """;
        var prose = document.UpdateLatexProse(source, 4, "Nuevo & seguro.");
        Assert.Contains(@"Nuevo \& seguro.", prose);
        var cleared = document.UpdateLatexProse(source, 4, "");
        Assert.Equal(source.Replace("Texto con acento.", "", StringComparison.Ordinal), cleared);
        Assert.Contains(@"\begin{thebibliography}{9}", prose);
        Assert.Throws<InvalidOperationException>(() => document.UpdateLatexProse(source, 5, "Otro valor"));
        var caret = (uint)Encoding.UTF8.GetByteCount(source.AsSpan(0, source.IndexOf("acento.", StringComparison.Ordinal) + "acento.".Length));
        var cited = document.InsertLatexCitation(source, caret, "Ana & Luis", "Control #1", "2026", "Revista", "10.1234/test");
        Assert.Contains(@"Texto con acento.~\cite{texsync-ref-1}", cited);
        Assert.Contains(@"\bibitem{prev} Referencia del documento.", cited);
        Assert.Contains(@"\bibitem{texsync-ref-1} Ana \& Luis. \textit{Control \#1} (2026). Revista. 10.1234/test.", cited);
        Assert.Contains(@"~\cite{texsync-ref-2}", document.InsertLatexCitation(cited, caret, "Ana", "Otra obra", "2026", "", ""));
        var equation = document.InsertLatexEquation(cited, uint.MaxValue, "a+b", "2", false);
        Assert.Contains(@"\frac{a+b}{2}", equation);
        Assert.True(equation.IndexOf(@"\end{equation}", StringComparison.Ordinal)
            < equation.IndexOf(@"\begin{thebibliography}", StringComparison.Ordinal));
        Assert.Empty(document.ReadAcademicElements());
    }
}
