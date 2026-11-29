using System.Numerics;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Interop;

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

    internal uint RequestedPage { get; set; }
    internal PdfPreview? LastPage { get; set; }
    internal Matrix3x2 PdfTransform { get; set; }
    internal (ulong Revision, uint Page, Matrix3x2 Transform)? FigureStamp { get; set; }
    internal bool CodeStarted { get; set; }
    internal bool CodeReady { get; set; }
    internal int CodeGeneration { get; set; }
    internal string? CodeProjection { get; set; }
    internal (bool Dark, string Font, double Size, bool ReadOnly)? CodeOptions { get; set; }
    internal string? CodeError { get; set; }
    internal string? CodeTargetPath { get; set; }
    internal string? PendingEditorProjection { get; set; }
    internal IReadOnlyList<string>? SlideTexts { get; set; }
    internal int SelectedSlide { get; set; }
}
