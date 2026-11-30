// SPDX-License-Identifier: Apache-2.0
using TeXSync.Core.Services;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class WordViewerTests
{
    [Fact]
    public void WordCommandsRoundTripPlacementTrimGroupAndCaption()
    {
        using var session = new DocumentSession();
        session.SetText("Texto.");
        var revision = session.Render(640).Revision;
        revision = session.InsertWordShape(revision, 0, WordVisualShape.Rectangle);
        revision = session.InsertWordShape(revision, 6, WordVisualShape.Ellipse);
        revision = session.UpdateFigurePlacement(revision, 0, position: 6,
            visual: new WordFigureVisual(WordFigureWrap.Square, 65, Shape: WordVisualShape.Rectangle),
            alignment: FigurePosition.Right);

        var first = Assert.IsType<AcademicElement.Figure>(session.ReadAcademicElements()[0]);
        Assert.Equal((6u, WordFigureWrap.Square, FigurePosition.Right), (first.TextPosition, first.Visual.Wrap, first.Alignment));
        Assert.Contains(@"\begin{wrapfigure}{r}{0.65\textwidth}", session.GetLatexSource());
        revision = session.GroupVisualNodes(revision, [0u, 1u], WordGroupStyle.Subfigure);
        var grouped = session.ReadAcademicElements().OfType<AcademicElement.Figure>().ToArray();
        Assert.NotNull(grouped[0].Visual.GroupId);
        Assert.Equal(grouped[0].Visual.GroupId, grouped[1].Visual.GroupId);
        Assert.Equal(2, session.GetLatexSource().Split(@"\begin{subfigure}").Length - 1);
        revision = session.GroupVisualNodes(revision, [0u, 1u], null);
        revision = session.ToggleFigureCaption(revision, 0, true);
        Assert.Contains(@"\caption{}", session.GetLatexSource());
        Assert.Throws<TeXSyncNativeException>(() => session.ToggleFigureCaption(revision - 1, 0, false));
    }

    [Fact]
    public void CropRectKeepsTheOriginalStagedImageAndCanBeReset()
    {
        using var session = new DocumentSession();
        var revision = session.InsertWordShape(session.Render(640).Revision, 0, WordVisualShape.Rectangle);
        var figure = Assert.IsType<AcademicElement.Figure>(session.ReadAcademicElements()[0]);
        revision = session.UpdateFigurePlacement(revision, 0, visual: new WordFigureVisual());
        revision = session.SetFigureCrop(revision, 0, new WordCrop(8, 10, 2, 4));
        Assert.Contains("trim={8bp 4bp 2bp 10bp},clip", session.GetLatexSource());
        Assert.Equal(figure.Image, Assert.IsType<AcademicElement.Figure>(session.ReadAcademicElements()[0]).Image);
        session.SetFigureCrop(revision, 0, null);
        Assert.DoesNotContain("trim=", session.GetLatexSource());
    }

    [Fact]
    public void PageOptionsEmitGeometryAndLanguageFromTheIr()
    {
        using var session = new DocumentSession();
        var options = new WordPageOptions(Landscape: true, Letter: true, Language: "es-MX");
        session.UpdateWordPageOptions(session.Render(640).Revision, options);
        Assert.Equal(options, session.ReadWordPageOptions());
        Assert.Contains("letterpaper,landscape,margin=71pt", session.GetLatexSource());
    }

    [Fact]
    public void CitationEntryRenameDeleteAndFormatPreserveExactReferences()
    {
        using var session = new DocumentSession();
        const string before = "\\documentclass{article}\n% keep \\cite{diaz}\n\\begin{document}\nUna frase.\n\\end{document}\n";
        var parsed = session.ParseBibtex("@article{diaz, author={Díaz, L.}, title={TeXSync}, year=2026}");
        var entry = Assert.Single(parsed.Entries);
        Assert.Null(parsed.Error);
        Assert.Equal("(Díaz, 2026)", session.FormatCitationPreview(entry, BibliographyStyle.Apa).Inline);
        Assert.Equal("[3]", session.FormatCitationPreview(entry, BibliographyStyle.Ieee, 3).Inline);
        Assert.Contains("@article{diaz,", session.FormatCitationPreview(entry, BibliographyStyle.Bibtex).Bibliography);
        var revision = session.SaveCitationEntry(session.Render(640).Revision, entry);
        var withCitation = Assert.IsType<string>(session.InsertCitationReference(revision, entry.Key, uint.MaxValue, before));
        Assert.Single(session.QueryCitationUsages(entry.Key, withCitation));
        var renamed = Assert.IsType<string>(session.RenameCitationKey(revision, "diaz", "diaz2026", withCitation));
        Assert.Single(session.QueryCitationUsages("diaz2026", renamed));
        Assert.Contains("% keep \\cite{diaz}", renamed);
        revision = session.Render(640).Revision;
        var cleaned = Assert.IsType<string>(session.DeleteCitationEntry(revision, "diaz2026", null, renamed));
        Assert.Empty(session.ReadBibliography().Entries);
        Assert.Empty(session.QueryCitationUsages("diaz2026", cleaned));
        Assert.Contains("% keep \\cite{diaz}", cleaned);
        Assert.DoesNotContain("thebibliography", cleaned);
    }

    [Theory]
    [InlineData("- ", "• ")]
    [InlineData("1. ", "1.\u00a0")]
    [InlineData("--", "–")]
    [InlineData("–-", "—")]
    [InlineData("\"", "“")]
    public void AutoformatReturnsAnExactCaretEdit(string before, string after)
    {
        var edit = Assert.IsType<WordAutoFormatEdit>(WordAutoFormatEngine.AtCaret(before, before.Length));
        Assert.Equal(after, before.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Replacement));
    }
}
