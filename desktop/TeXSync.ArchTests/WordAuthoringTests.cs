// SPDX-License-Identifier: Apache-2.0
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class WordAuthoringTests
{
    [Fact]
    public void TableAppearanceAndPageBandsPersistAndExportToWord()
    {
        using var directory = new TemporaryDirectory();
        using var session = new DocumentSession();
        var revision = session.SaveWordTable(session.Render(640).Revision, [new[] { "a", "b" }, new[] { "c", "d" }]);
        var originalWidth = session.RenderPdfPage(0).Cells[0].Width;
        var appearance = new WordTableAppearance(0, 60, WordTableStyle.Header);
        revision = session.UpdateTableAppearance(revision, appearance);
        Assert.InRange(session.RenderPdfPage(0).Cells[0].Width / originalWidth, .599, .601);
        session.UpdateWordPageOptions(revision, new WordPageOptions(Header: "Encabezado", Footer: "Pie", NumberPages: true));

        var project = Path.Combine(directory.Path, "formato.tsync");
        session.SaveProject(project, "Formato");
        using var reopened = new DocumentSession();
        reopened.OpenProject(project);
        Assert.Equal(appearance, Assert.Single(reopened.ReadWordAuthoring().Tables));
        var file = Path.Combine(directory.Path, "formato.docx");
        reopened.SaveDocument(file);
        using var word = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(file, false);
        Assert.Empty(new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(word));
        var part = word.MainDocumentPart!;
        Assert.Contains("Encabezado", Assert.Single(part.HeaderParts).Header!.InnerText);
        Assert.Contains("Pie", Assert.Single(part.FooterParts).Footer!.InnerText);
        Assert.Contains("3000", part.Document!.OuterXml);
    }

    [Fact]
    public void WordOverlayUsesTheSamePagePositionAndWidthInNativePdfAndLatex()
    {
        using var session = new DocumentSession();
        session.SetText("Hola chicos");
        var revision = session.InsertWordShape(session.Render(640).Revision, 9, WordVisualShape.Rectangle);
        session.UpdateFigurePlacement(revision, 0,
            visual: new WordFigureVisual(WordFigureWrap.InFrontOfText, 30, X: 94, Y: 187, Shape: WordVisualShape.Rectangle));

        var picture = Assert.Single(session.RenderPdfPage(0).Figures);
        Assert.Equal(94f, picture.X);
        Assert.Equal(187f, picture.Y);
        Assert.InRange(picture.Width, 135.9, 136.1);
        Assert.Contains("xshift=94pt,yshift=-187pt", session.GetLatexSource());
        Assert.Contains(@"0.30\textwidth", session.GetLatexSource());

        session.InsertWordShape(session.Render(640).Revision, 9, WordVisualShape.Ellipse);
        Assert.Equal(new[] { 1u, 0u }, session.RenderPdfPage(0).Figures.Select(figure => figure.Asset));
    }

    [Fact]
    public void FormattingNotesPlotsAndMergedCellsSurviveProjectReopen()
    {
        using var directory = new TemporaryDirectory();
        using var session = new DocumentSession();
        session.SetText("Café");
        var revision = session.FormatText(session.Render(640).Revision, 0, 5, "Bold");
        revision = session.InsertField(revision, 5, "Footnote", "20%");
        revision = session.InsertField(revision, 5, "Plot", "0,0;1,2");
        revision = session.SaveWordTable(revision, [new[] { "uno", "dos" }], position: 5);
        revision = session.MergeCells(revision, 0, 0, 0, 2);
        Assert.Contains(@"\multicolumn{2}{l}{uno dos}", session.GetLatexSource());
        Assert.Contains(@"\footnote{20\%}", session.GetLatexSource());
        Assert.Contains(@"\addplot coordinates", session.GetLatexSource());

        var project = Path.Combine(directory.Path, "sample.tsync");
        session.SaveProject(project, "Prueba");
        using var reloaded = new DocumentSession();
        reloaded.OpenProject(project);
        var state = reloaded.ReadWordAuthoring();
        Assert.Equal(new WordTextMark(0, 5, "Bold", ""), Assert.Single(state.Marks));
        Assert.Equal(2, state.Fields.Length);
        Assert.Equal(new WordTableSpan(0, 0, 0, 2), Assert.Single(state.Spans));
        reloaded.MergeCells(reloaded.Render(640).Revision, 0, 0, 0, 0);
        Assert.Empty(reloaded.ReadWordAuthoring().Spans);
        Assert.Contains("uno & dos", reloaded.GetLatexSource());
    }

    [Fact]
    public void TrackingComparesAcceptsAndRejectsThroughTheNativeSession()
    {
        using var session = new DocumentSession();
        session.SetText("é viejo");
        session.TrackText(session.Render(640).Revision, "Start");
        session.SetText("é nuevo");
        Assert.Equal((3u, "viej", "nuev"), session.CompareText());
        session.TrackText(session.Render(640).Revision, "Accept");
        session.SetText("é otro");
        Assert.Equal("é nuevo", session.TrackText(session.Render(640).Revision, "Reject"));
        session.TrackText(session.Render(640).Revision, "Stop");
        Assert.False(session.ReadWordAuthoring().Tracking);
    }

    [Fact]
    public void ExternalBibliographyCanBeRenamedAndDeletedAcrossFiles()
    {
        using var directory = new TemporaryDirectory();
        using var session = new DocumentSession();
        var child = Path.Combine(directory.Path, "chap.tex");
        var bib = Path.Combine(directory.Path, "refs.bib");
        File.WriteAllText(child, @"% \cite{old}" + "\n" + @"\cite{old}");
        File.WriteAllText(bib, "@article{old,title={Título},year=2026,volume={12}}");
        const string source = @"\input{chap}\bibliography{refs}\cite{old}";
        var location = new CitationLocation(directory.Path, "main.tex");
        var entry = Assert.Single(session.ReadBibliography(source, location).Entries);
        Assert.Equal("old", entry.Key);
        const string standalone = @"\documentclass{article}\begin{document}\bibliography{refs}\end{document}";
        Assert.Contains(@"\cite{old}\end{document}", session.InsertCitationReference(session.Render(640).Revision,
            entry.Key, uint.MaxValue, standalone, location));
        Assert.Equal(new[] { "main.tex", "chap.tex" },
            session.QueryCitationUsages(entry.Key, source, location).Select(usage => usage.File));
        var next = Assert.IsType<string>(session.RenameCitationKey(session.Render(640).Revision,
            entry.Key, "newkey", source, entry with { Key = "newkey", Title = "Título corregido", Author = "García" }, location));
        Assert.EndsWith(@"\cite{newkey}", next);
        Assert.Contains("@article{newkey,", File.ReadAllText(bib));
        Assert.EndsWith(@"\cite{newkey}", File.ReadAllText(child));
        Assert.Contains("volume={12}", File.ReadAllText(bib));
        Assert.Contains("author = {García}", File.ReadAllText(bib));
        var updated = Assert.Single(session.ReadBibliography(next, location).Entries);
        Assert.Equal("Título corregido", updated.Title);
        session.SaveCitationEntry(session.Render(640).Revision, updated with { Title = "Título final" }, next, location);
        Assert.Contains("title={Título final}", File.ReadAllText(bib));
        session.DeleteCitationEntry(session.Render(640).Revision, "newkey", null, next, location);
        Assert.Empty(File.ReadAllText(bib));
        Assert.Equal("% " + @"\cite{old}" + "\n", File.ReadAllText(child));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("texsync-word-");
        public string Path => directory.FullName;
        public void Dispose() => directory.Delete(recursive: true);
    }
}
