// SPDX-License-Identifier: Apache-2.0
using TeXSync.Protocol;

namespace TeXSync.Interop;

public enum WordFigureWrap { Inline, Square, Tight, TopAndBottom, BehindText, InFrontOfText }
public enum WordVisualShape { None, Rectangle, Ellipse, Triangle }
public enum WordGroupStyle { Subfigure, Minipage, Overlay }
public enum WordDocumentTheme { Academic, Ieee, ModernSans, Thesis, Executive }
public readonly record struct WordCrop(uint Left, uint Top, uint Right, uint Bottom);
public sealed record WordFigureVisual(WordFigureWrap Wrap = WordFigureWrap.TopAndBottom, byte WidthPercent = 65,
    WordCrop? Crop = null, bool Caption = false, short Rotation = 0, short X = 0, short Y = 0,
    string? GroupId = null, WordGroupStyle GroupStyle = WordGroupStyle.Subfigure, WordVisualShape Shape = WordVisualShape.None, short Layer = 0, byte Frame = 0);

public sealed record WordPageOptions(bool Landscape = false, bool Letter = false, ushort Margin = 71, byte Columns = 1,
    string Language = "", string Header = "", string Footer = "", string Watermark = "", string Color = "",
    bool NumberPages = false, bool NumberLines = false);

public enum CitationKind { Article, Book, Conference, Online }
public enum BibliographyStyle { Apa, Ieee, Bibtex }
public sealed record ProjectCitation(string Key, CitationKind Kind, string Author, string Title, string Year,
    string Publication = "", string Doi = "", string Url = "")
{
    public override string ToString() => $"{Key} · {Author} · {Title}";
}
public sealed record ProjectBibliography(IReadOnlyList<ProjectCitation> Entries, BibliographyStyle Style, string? Error);
public readonly record struct ProjectCitationUsage(uint Start, uint End, uint Line, string? File = null);
public sealed record CitationLocation(string? Root, string? File);

public sealed partial class DocumentSession
{
    public ulong UpdateFigurePlacement(ulong revision, uint asset, uint? position = null,
        WordFigureVisual? visual = null, FigurePosition? alignment = null) =>
        Dispatch(new Payload(new UpdateFigurePlacement
        {
            Revision = revision, Asset = asset, Position = position ?? uint.MaxValue, Visual = WriteVisual(visual),
            SetAlignment = alignment.HasValue,
            Alignment = alignment switch
            {
                FigurePosition.Left => FigureAlignment.Left,
                FigurePosition.Right => FigureAlignment.Right,
                _ => FigureAlignment.Center,
            },
        }), static change => change.Revision);

    public ulong SetFigureCrop(ulong revision, uint asset, WordCrop? crop) =>
        Dispatch(new Payload(new CropFigure
        {
            Revision = revision, Asset = asset, ResetCrop = crop is null,
            Rect = crop is { } rect ? new CropRect { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom } : null,
        }), static change => change.Revision);

    public ulong GroupVisualNodes(ulong revision, uint[] assets, WordGroupStyle? style) =>
        Dispatch(new Payload(new GroupVisualNodes { Revision = revision, Assets = assets, Ungroup = style is null,
            Style = (VisualGroupStyle)style.GetValueOrDefault() }), static change => change.Revision);

    public WordPageOptions ReadWordPageOptions() =>
        DispatchPayload(new Payload(new ReadWordPageSettings()), static payload =>
            payload.TryGet(out WordPageSettings? page)
                ? new WordPageOptions(page.Landscape, page.Letter, page.MarginPt, page.Columns, page.Language ?? "",
                    page.Header ?? "", page.Footer ?? "", page.Watermark ?? "", page.Color ?? "", page.NumberPages, page.NumberLines)
                : throw UnexpectedPayload());

    public ulong UpdateWordPageOptions(ulong revision, WordPageOptions page) =>
        Dispatch(new Payload(new UpdateWordPageSettings
        {
            Revision = revision, Settings = new WordPageSettings
            {
                Landscape = page.Landscape, Letter = page.Letter, MarginPt = page.Margin, Columns = page.Columns,
                Language = page.Language, Header = page.Header, Footer = page.Footer, Watermark = page.Watermark,
                Color = page.Color, NumberPages = page.NumberPages, NumberLines = page.NumberLines,
            },
        }), static change => change.Revision);

    public ulong InsertWordShape(ulong revision, uint position, WordVisualShape shape) =>
        Dispatch(new Payload(new InsertWordShape { Revision = revision, Position = position, Shape = (WordShape)shape }),
            static change => change.Revision);

    public ulong SaveWordTable(ulong revision, IReadOnlyList<IReadOnlyList<string>> rows, uint? asset = null, uint position = 0) =>
        Dispatch(new Payload(new UpdateWordTable { Revision = revision, Asset = asset ?? uint.MaxValue, Position = position,
            Rows = rows.Select(row => new TableRow { Cells = row.ToArray() }).ToArray() }), static change => change.Revision);

    public ulong ToggleFigureCaption(ulong revision, uint asset, bool enabled) =>
        Dispatch(new Payload(new ToggleFigureCaption { Revision = revision, Asset = asset, Enabled = enabled }),
            static change => change.Revision);

    public string? ApplyDocumentTheme(ulong revision, WordDocumentTheme theme, string? source = null) =>
        Dispatch(new Payload(new ApplyDocumentTheme { Revision = revision, Theme = (DocumentTheme)theme, Source = source }),
            static change => change.DocumentText);

    public ProjectBibliography ReadBibliography(string? source = null, CitationLocation? location = null) =>
        DispatchPayload(new Payload(new ReadBibliography { Source = source, ProjectRoot = location?.Root, SourceFile = location?.File }),
            ReadBibliographyResponse);
    public ProjectBibliography ParseBibtex(string text) => DispatchPayload(new Payload(new ParseBibtex { Text = text }), ReadBibliographyResponse);

    public ulong SaveCitationEntry(ulong revision, ProjectCitation citation, string? source = null, CitationLocation? location = null) =>
        Dispatch(new Payload(new SaveCitationEntry { Revision = revision, Entry = WriteCitation(citation), Source = source,
            ProjectRoot = location?.Root, SourceFile = location?.File }),
            static change => change.Revision);

    public string? RenameCitationKey(ulong revision, string oldKey, string newKey, string? source = null, ProjectCitation? details = null, CitationLocation? location = null) =>
        Dispatch(new Payload(new RenameCitationKey { Revision = revision, OldKey = oldKey, NewKey = newKey, Source = source,
            Details = details is null ? null : WriteCitation(details), ProjectRoot = location?.Root, SourceFile = location?.File }),
            static change => change.DocumentText);

    public string? DeleteCitationEntry(ulong revision, string key, string? replacement, string? source = null, CitationLocation? location = null) =>
        Dispatch(new Payload(new DeleteCitationEntry { Revision = revision, Key = key, Replacement = replacement, Source = source,
            ProjectRoot = location?.Root, SourceFile = location?.File }),
            static change => change.DocumentText);

    public string? InsertCitationReference(ulong revision, string key, uint position, string? source = null, CitationLocation? location = null) =>
        Dispatch(new Payload(new InsertCitationReference { Revision = revision, Key = key, Position = position, Source = source,
            ProjectRoot = location?.Root, SourceFile = location?.File }),
            static change => change.DocumentText);

    public ulong SetCitationStyle(ulong revision, BibliographyStyle style) =>
        Dispatch(new Payload(new SetCitationStyle { Revision = revision, Style = (CitationStyle)style }), static change => change.Revision);

    public (string Inline, string Bibliography) FormatCitationPreview(ProjectCitation entry, BibliographyStyle style, uint number = 1) =>
        DispatchPayload(new Payload(new FormatCitationPreview { Entry = WriteCitation(entry), Style = (CitationStyle)style, Number = number }),
            static payload => payload.TryGet(out CitationPreview? result)
                ? (result.InlineText, result.Bibliography) : throw UnexpectedPayload());

    public IReadOnlyList<ProjectCitationUsage> QueryCitationUsages(string key, string? source = null, CitationLocation? location = null) =>
        DispatchPayload(new Payload(new QueryCitationUsages { Key = key, Source = source,
            ProjectRoot = location?.Root, SourceFile = location?.File }), static payload =>
            payload.TryGet(out CitationUsages? result)
                ? result.Usages.Select(use => new ProjectCitationUsage(use.Start, use.End, use.Line, use.File)).ToArray()
                : throw UnexpectedPayload());

    private static ProjectBibliography ReadBibliographyResponse(Payload payload) =>
        payload.TryGet(out BibliographyList? result)
            ? new(result.Entries.Select(e => new ProjectCitation(e.Key, (CitationKind)e.Kind, e.Author ?? "", e.Title,
                e.Year ?? "", e.Publication ?? "", e.Doi ?? "", e.Url ?? "")).ToArray(), (BibliographyStyle)result.Style, result.Error)
            : throw UnexpectedPayload();

    private static BibliographyEntry WriteCitation(ProjectCitation e) => new()
    {
        Key = e.Key, Kind = (BibliographyKind)e.Kind, Author = e.Author, Title = e.Title, Year = e.Year,
        Publication = e.Publication, Doi = e.Doi, Url = e.Url,
    };

    private static FigureVisual? WriteVisual(WordFigureVisual? visual) => visual is null ? null : new()
    {
        Wrap = (FigureWrap)visual.Wrap, WidthPercent = visual.WidthPercent, Caption = visual.Caption,
        Crop = visual.Crop is { } rect ? new CropRect { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom } : null,
        Rotation = visual.Rotation, Layer = visual.Layer, Frame = visual.Frame, XPt = visual.X, YPt = visual.Y, GroupId = visual.GroupId, GroupStyle = (VisualGroupStyle)visual.GroupStyle,
        Shape = (WordShape)visual.Shape,
    };

    private static WordFigureVisual ReadVisual(FigureVisual? value) => value is null ? new() : new((WordFigureWrap)value.Wrap,
        value.WidthPercent, value.Crop is { } crop ? new(crop.Left, crop.Top, crop.Right, crop.Bottom) : null,
        value.Caption, value.Rotation, value.XPt, value.YPt, value.GroupId, (WordGroupStyle)value.GroupStyle, (WordVisualShape)value.Shape, value.Layer, value.Frame);
}
