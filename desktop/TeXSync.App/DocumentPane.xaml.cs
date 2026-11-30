using System.Numerics;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TeXSync.Interop;

using TeXSync.Core.Services;

namespace TeXSync.App;

internal enum DocumentView { Visual, Latex, Word, Pdf, PowerPoint }

public sealed partial class DocumentPane : UserControl
{
    public DocumentPane() => InitializeComponent();

    internal DocumentView View
    {
        get => ViewSelector.SelectedIndex < 0 ? DocumentView.Visual : (DocumentView)ViewSelector.SelectedIndex;
        set => ViewSelector.SelectedIndex = (int)value;
    }

    internal Views.WordRibbonControl WordToolbar { get; } = new();
    internal Button WordCopy => WordToolbar.WordCopy;
    internal Button WordCut => WordToolbar.WordCut;
    internal Button WordPaste => WordToolbar.WordPaste;
    internal Button WordSource => WordToolbar.WordSource;
    internal Button WordBreak => WordToolbar.WordBreak;
    internal Button WordImage => WordToolbar.WordImage;
    internal Button WordEquation => WordToolbar.WordEquation;
    internal Button WordReference => WordToolbar.WordReference;
    internal ComboBox WordEditingFont => WordToolbar.WordEditingFont;
    internal Microsoft.UI.Xaml.Controls.Primitives.ToggleButton WordShowRuler => WordToolbar.WordShowRuler;
    internal HashSet<int> WordVisualSelection { get; } = [];
    internal List<Controls.WordCanvasController> WordVisuals { get; } = [];
    internal int? WordSelectedTable { get; set; }
    internal (int Row, int Column) WordSelectedCell { get; set; }
    internal bool WordCropMode { get; set; }
    internal bool WordGridLines { get; set; }
    internal bool WordReadMode { get; set; }
    internal bool WordParallel { get; set; }
    internal bool WordLandscape { get; set; }
    internal bool WordLetter { get; set; }
    internal double WordMargin { get; set; } = 62;
    internal bool WordAutoFormat { get; set; } = true;
    internal string WordLanguage { get; set; } = "es-MX";

    internal Dictionary<DocumentView, int> ZoomLevels { get; } = [];
    internal int Zoom => ZoomLevels.GetValueOrDefault(View, 100);

    internal int ExternalPageNumber { get; set; }
    internal Windows.Data.Pdf.PdfDocument? ExternalDocument { get; set; }
    internal Dictionary<Image, int> ExternalImages { get; } = [];
    internal double ExternalPageHeight { get; set; }
    internal uint RequestedPage { get; set; }
    internal PdfPreviewPages? PdfPages { get; set; }
    internal PdfPreview? LastPage => PdfPages?.Current;
    internal long? PdfPreviewVersion { get; set; }
    internal (long Version, uint Page)? PdfPreviewTarget { get; set; }
    internal CancellationTokenSource? PdfPreviewCancellation { get; set; }
    internal bool ScrollToRequestedPage { get; set; }
    internal bool UpdatingPdfLayout { get; set; }
    internal double PageStride { get; set; }
    internal Matrix3x2 PdfTransform { get; set; }
    internal Dictionary<uint, (ImageSource Source, string Caption)> PdfFigureAssets { get; } = [];
    internal (PdfPreviewPages Pages, Matrix3x2 Transform)? FigureStamp { get; set; }
    internal RichEditBox Code => CodeView.Code;
    internal TextBlock CodeStatus => CodeView.CodeStatus;
    internal TextBlock CodePosition => CodeView.CodePosition;
    internal AppBarButton ReviewStatus => CodeView.ReviewStatus;
    internal AppBarButton ApplyCode => CodeView.ApplyCode;
    internal AppBarButton DiscardCode => CodeView.DiscardCode;
    internal int[] CodeLineStarts { get; set; } = [0];
    internal IReadOnlyList<LatexOverlayMark> LatexMarks { get; set; } = [];
    internal (string Source, int Caret)? CompletionRequest { get; set; }
    internal string? PendingCodeProjection { get; set; }
    internal ScrollViewer? CodeScroll { get; set; }
    internal (int FirstLine, int LastLine)? CodeFold { get; set; }
    internal Guid PaneId { get; } = Guid.NewGuid();
    internal ulong AppliedRevision { get; set; }
    internal DocumentChange? PendingEditorChange { get; set; }
    internal DocumentChange? PendingCodeChange { get; set; }
    internal ulong? WordStoryRevision { get; set; }
    internal string? WordStoryFont { get; set; }
    internal bool WordStoryRuler { get; set; }
    internal TextBox? WordFirstField { get; set; }
    internal string? LastColoredSource { get; set; }
    internal bool SyntaxReady { get; set; }
    internal string? CodeTargetPath { get; set; }
    internal CrossPaneHighlightEvent? SourceHighlight { get; set; }
    internal ulong HighlightRevision { get; set; }
    internal string? PendingEditorProjection { get; set; }
    internal IReadOnlyList<string>? SlideTexts { get; set; }
    internal int SelectedSlide { get; set; }
    internal List<int> FindMatches { get; } = [];
    internal int FindIndex { get; set; } = -1;
    internal (uint Pointer, PdfPreview Page, PdfFigurePlacement Figure, Vector2 Start)? FigureDrag { get; set; }
}
