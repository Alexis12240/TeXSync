using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private enum LayoutMode { Left, Split, Right }

    private readonly SolidColorBrush hairline = Brush(226, 229, 236);
    private readonly SolidColorBrush chrome = Brush(246, 247, 249);
    private readonly SolidColorBrush muted = Brush(82, 82, 91);
    private readonly SolidColorBrush ink = Brush(24, 24, 27);
    private readonly SolidColorBrush accent = Brush(30, 64, 175);
    private readonly SolidColorBrush selectedSurface = Brush(238, 240, 244);
    private readonly SolidColorBrush surface = new(Colors.White);
    private static readonly SolidColorBrush transparent = new(Colors.Transparent);

    private LayoutMode layout = LayoutMode.Split;
    private DocumentView lastOutputView = DocumentView.Pdf;
    private readonly Dictionary<ScrollViewer, float> opticalFactors = [];
    private bool updatingViews;
    private bool navigationOpen = true;
    private bool commentsOpen = true;
    private bool pointersVisible = true;
    private bool layoutSized;
    private bool navigationChosen;
    private bool commentsChosen;
    private int navigationTab;
    private DocumentPane? activeZoomPane;
    private double leftShare = .48;
    private uint? dividerPointer;
    private string workingTitle = "Documento sin título";

    private static SolidColorBrush Brush(byte r, byte g, byte b) => new(ColorHelper.FromArgb(255, r, g, b));

    private void SetViews(DocumentView left, DocumentView right)
    {
        finishPreviewEdit?.Invoke(true);
        updatingViews = true;
        try
        {
            LeftPane.View = left;
            RightPane.View = right;
        }
        finally
        {
            updatingViews = false;
        }
        RefreshPane(LeftPane);
        RefreshPane(RightPane);
        UpdateFooter();
    }

    private bool renamingTitle;

    private void OnRenameTitle(object sender, RoutedEventArgs args)
    {
        renamingTitle = true;
        RenameTitle.Visibility = Visibility.Collapsed;
        DocumentTitle.Visibility = Visibility.Visible;
        Root.DispatcherQueue.TryEnqueue(() =>
        {
            if (renamingTitle)
            {
                DocumentTitle.Focus(FocusState.Programmatic);
                DocumentTitle.SelectAll();
            }
        });
    }

    private void OnTitleLostFocus(object sender, RoutedEventArgs args) => FinishTitleEdit(commit: true);

    private void OnTitleKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape)
        {
            args.Handled = true;
            FinishTitleEdit(args.Key == Windows.System.VirtualKey.Enter);
            RenameTitle.Focus(FocusState.Programmatic);
        }
    }

    private void FinishTitleEdit(bool commit)
    {
        if (!renamingTitle)
        {
            return;
        }
        DocumentTitle.Text = commit && !string.IsNullOrWhiteSpace(DocumentTitle.Text) ? DocumentTitle.Text.Trim() : workingTitle;
        renamingTitle = false;
        DocumentTitle.Visibility = Visibility.Collapsed;
        RenameTitle.Visibility = Visibility.Visible;
        UpdateTitle();
    }

    private void SetTitle(string title)
    {
        DocumentTitle.Text = title;
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        if (panes.Length == 0)
        {
            return;
        }
        TitleLabel.Text = DocumentTitle.Text;
        if (!showExample && workingTitle != DocumentTitle.Text)
        {
            workingTitle = DocumentTitle.Text;
            MarkProjectChanged();
            if (navigationTab == 3)
            {
                RenderNavigation();
            }
        }
        foreach (var pane in panes)
        {
            if (showExample || pane.View is DocumentView.Word or DocumentView.PowerPoint)
            {
                RefreshPane(pane);
            }
        }
        UpdateFooter();
    }

    private void OnToggleNavigationShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OnToggleNavigation(sender, new RoutedEventArgs());
    }

    private void OnToggleNavigation(object sender, RoutedEventArgs args)
    {
        navigationChosen = true;
        navigationOpen = !navigationOpen;
        UpdateSidebars();
    }

    private void OnToggleComments(object sender, RoutedEventArgs args)
    {
        commentsChosen = true;
        commentsOpen = !commentsOpen;
        UpdateSidebars();
    }

    private void UpdateSidebars()
    {
        NavigationColumn.Width = new GridLength(navigationOpen ? 248 : 0);
        Navigation.Visibility = VisibilityFor(navigationOpen);
        CommentsColumn.Width = new GridLength(commentsOpen ? 288 : 0);
        Comments.Visibility = VisibilityFor(commentsOpen);
    }

    private void OnWorkspaceSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (panes.Length == 0)
        {
            return;
        }
        if (!layoutSized && args.NewSize.Width > 0)
        {
            layoutSized = true;
            if (!navigationChosen)
            {
                navigationOpen = args.NewSize.Width >= 720;
            }
            if (!commentsChosen)
            {
                commentsOpen = args.NewSize.Width >= 960;
            }
            UpdateSidebars();
        }
        CommentsLabel.Visibility = VisibilityFor(args.NewSize.Width >= 940);
        PresenceLabel.Visibility = VisibilityFor(args.NewSize.Width >= 990);
        Presence.Visibility = VisibilityFor(showExample && args.NewSize.Width >= 780);
    }

    private void OnModeClick(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string mode } && Enum.TryParse<LayoutMode>(mode, out var value))
        {
            ApplyLayout(value);
        }
    }

    private void ApplyLayout(LayoutMode mode)
    {
        finishPreviewEdit?.Invoke(true);
        layout = mode;
        for (var index = 0; index < RightPane.ViewSelector.Items.Count; index++)
        {
            ((ComboBoxItem)RightPane.ViewSelector.Items[index]).Visibility =
                VisibilityFor(mode != LayoutMode.Right || IsOutputView((DocumentView)index));
        }
        if (mode == LayoutMode.Right && !IsOutputView(RightPane.View))
        {
            RightPane.View = lastOutputView;
        }
        var split = mode == LayoutMode.Split;
        LeftPane.Visibility = VisibilityFor(mode != LayoutMode.Right);
        RightPane.Visibility = VisibilityFor(mode != LayoutMode.Left);
        Grid.SetColumn(RightPane, split ? 2 : 0);
        Divider.Visibility = VisibilityFor(split);
        LeftPane.SwapButton.Visibility = Visibility.Collapsed;
        RightPane.SwapButton.Visibility = VisibilityFor(split);
        SetSelected(SingleMode, mode == LayoutMode.Left);
        SetSelected(SplitMode, split);
        SetSelected(FinalMode, mode == LayoutMode.Right);
        ResizeColumns();
        foreach (var pane in panes)
        {
            RequestPdfPreview(pane);
        }
        foreach (var pane in panes.Where(pane => !CanFind(pane)))
        {
            CloseFind(pane);
        }
        ScheduleLatexReview();
        UpdateFooter();
    }

    private static bool IsOutputView(DocumentView view) =>
        view is DocumentView.Word or DocumentView.Pdf or DocumentView.PowerPoint;

    private void ResizeColumns()
    {
        var split = layout == LayoutMode.Split;
        FirstPane.Width = new GridLength(split ? leftShare : 1, GridUnitType.Star);
        DividerColumn.Width = new GridLength(split ? 6 : 0);
        SecondPane.Width = new GridLength(split ? 1 - leftShare : 0, GridUnitType.Star);
    }

    private void OnSwapPanes(object sender, RoutedEventArgs args) => SetViews(RightPane.View, LeftPane.View);

    private void OnDividerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (dividerPointer is null && args.GetCurrentPoint(Divider).Properties.IsLeftButtonPressed
            && Divider.CapturePointer(args.Pointer))
        {
            dividerPointer = args.Pointer.PointerId;
            SetDividerHighlight(true);
            args.Handled = true;
        }
    }

    private void OnDividerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (dividerPointer != args.Pointer.PointerId || Panes.ActualWidth <= 6)
        {
            return;
        }
        var position = args.GetCurrentPoint(Panes).Position;
        var width = Panes.ActualWidth - 6;
        var limit = Math.Clamp(260 / width, .25, .5);
        leftShare = Math.Clamp((position.X - 3) / width, limit, 1 - limit);
        ResizeColumns();
        args.Handled = true;
    }

    private void OnDividerReleased(object sender, PointerRoutedEventArgs args) =>
        Divider.ReleasePointerCapture(args.Pointer);

    private void OnDividerCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (dividerPointer == args.Pointer.PointerId)
        {
            dividerPointer = null;
            SetDividerHighlight(false);
        }
    }

    private void OnDividerPointerChanged(object sender, PointerRoutedEventArgs args)
    {
        var position = args.GetCurrentPoint(Divider).Position;
        SetDividerHighlight(dividerPointer is not null || position.X >= 0 && position.X < Divider.ActualWidth);
    }

    private void SetDividerHighlight(bool highlight)
    {
        DividerLine.Width = highlight ? 2 : 1;
        DividerLine.Background = highlight ? accent : hairline;
    }

    private void OnTogglePointers(object sender, RoutedEventArgs args)
    {
        pointersVisible = !pointersVisible;
        UpdatePointers();
    }

    private void OnPointerLayerResized(object sender, SizeChangedEventArgs args)
    {
        Canvas.SetLeft(MariaPointer, args.NewSize.Width * .58);
        Canvas.SetTop(MariaPointer, args.NewSize.Height * .34);
        Canvas.SetLeft(CarlosPointer, args.NewSize.Width * .28);
        Canvas.SetTop(CarlosPointer, args.NewSize.Height * .56);
    }

    private void UpdatePointers()
    {
        SamplePointers.Visibility = VisibilityFor(showExample && pointersVisible);
        Presence.Visibility = VisibilityFor(showExample && (Root.ActualWidth == 0 || Root.ActualWidth >= 780));
        PresenceLabel.Text = pointersVisible ? "En vivo" : "Pausado";
    }

    private DocumentPane ZoomPane => layout switch
    {
        LayoutMode.Right => RightPane,
        LayoutMode.Left => LeftPane,
        _ => activeZoomPane ?? LeftPane,
    };

    private void SelectZoomPane(DocumentPane pane)
    {
        activeZoomPane = pane;
        UpdateZoomControls();
    }

    private void OnZoom(object sender, RoutedEventArgs args)
    {
        var pane = ZoomPane;
        SetZoom(pane, pane.Zoom + (ReferenceEquals(sender, ZoomIn) ? 10 : -10));
    }

    private void OnWorkspaceWheel(DocumentPane pane, PointerRoutedEventArgs args)
    {
        if ((args.KeyModifiers & Windows.System.VirtualKeyModifiers.Control) == 0)
        {
            return;
        }
        SelectZoomPane(pane);
        for (var visual = args.OriginalSource as DependencyObject; visual is not null && visual != pane;
            visual = VisualTreeHelper.GetParent(visual))
        {
            if (visual is ScrollViewer { ZoomMode: ZoomMode.Enabled })
            {
                return;
            }
        }
        var delta = args.GetCurrentPoint(pane).Properties.MouseWheelDelta;
        if (delta != 0)
        {
            args.Handled = true;
            SetZoom(pane, pane.Zoom + Math.Sign(delta) * Math.Max(1, Math.Abs(delta) / 12));
        }
    }

    private void OnOpticalZoom(DocumentPane pane, ScrollViewer viewer, ScrollViewerViewChangedEventArgs args)
    {
        if (args.IsIntermediate || viewer != OpticalViewer(pane) || pane.Visibility != Visibility.Visible || viewer.ActualWidth <= 0)
        {
            return;
        }
        var factor = viewer.ZoomFactor;
        if (Math.Abs(opticalFactors.GetValueOrDefault(viewer, 1) - factor) > 0.006)
        {
            opticalFactors[viewer] = factor;
            pane.ZoomLevels[pane.View] = (int)Math.Round(factor * 100);
            SelectZoomPane(pane);
        }
    }

    private static ScrollViewer? OpticalViewer(DocumentPane pane) =>
        pane.CompiledPdfView.Visibility == Visibility.Visible ? pane.CompiledPdfView.ViewerScroll :
        pane.ExternalSourceView.Visibility == Visibility.Visible ? pane.ExternalPdfScroll :
        pane.PdfView.Visibility == Visibility.Visible ? pane.PdfScroll :
        pane.WordScroll.Visibility == Visibility.Visible ? pane.WordScroll :
        pane.CardsView.Visibility == Visibility.Visible ? pane.CardsView :
        pane.SlidesView.Visibility == Visibility.Visible ? pane.SlideScroll : null;

    private void ApplyPaneZoom(DocumentPane pane)
    {
        var factor = pane.Zoom / 100f;
        pane.Code.FontSize = codeSize * factor;
        pane.CodeView.Overlay.Invalidate();
        pane.Editor.FontSize = writingSize * factor;
        if (OpticalViewer(pane) is { } viewer && Math.Abs(viewer.ZoomFactor - factor) > 0.006)
        {
            opticalFactors[viewer] = factor;
            if (!viewer.ChangeView(null, null, factor, disableAnimation: true))
            {
                opticalFactors[viewer] = viewer.ZoomFactor;
            }
        }
    }

    private void OnZoomShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        var pane = ZoomPane;
        SetZoom(pane, sender.Key switch
        {
            Windows.System.VirtualKey.Number0 => 100,
            Windows.System.VirtualKey.Subtract => pane.Zoom - 10,
            _ => pane.Zoom + 10,
        });
    }

    private void SetZoom(DocumentPane pane, int requested)
    {
        pane.ZoomLevels[pane.View] = Math.Clamp(requested, 50, 200);
        ApplyPaneZoom(pane);
        UpdateZoomControls();
    }

    private void UpdateZoomControls()
    {
        var pane = ZoomPane;
        var side = pane == LeftPane ? "izquierdo" : "derecho";
        ZoomLabel.Text = $"{pane.Zoom}%";
        ZoomTarget.Text = layout == LayoutMode.Split ? (pane == LeftPane ? "Izq." : "Der.") : "";
        ToolTipService.SetToolTip(ZoomLabel, $"Zoom del panel {side} · {ViewLabel(pane.View)}");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ZoomLabel, $"Zoom del panel {side}: {pane.Zoom}%");
        ZoomOut.IsEnabled = pane.Zoom > 50;
        ZoomIn.IsEnabled = pane.Zoom < 200;
    }

    private void RefreshWorkspace()
    {
        UpdateProjectStatus();
        UpdateActions();
        UpdatePointers();
        RenderNavigation();
        RenderComments();
        foreach (var pane in panes)
        {
            RefreshPane(pane);
        }
        UpdateFooter();
    }

    private void RefreshPane(DocumentPane pane)
    {
        var mode = pane.View;
        var pageLayout = !showExample && !externalLatex && mode == DocumentView.Pdf;
        var wordStory = !showExample && !externalLatex && mode == DocumentView.Word;
        pane.CodeView.Visibility = VisibilityFor(mode == DocumentView.Latex);
        pane.EditorView.Visibility = VisibilityFor(!showExample && mode == DocumentView.Visual);
        pane.PdfView.Visibility = VisibilityFor(pageLayout);
        pane.WordScroll.Visibility = VisibilityFor(wordStory);
        if (wordStory)
        {
            RenderWordDocument(pane);
        }
        pane.WordRulerButton.Visibility = VisibilityFor(mode == DocumentView.Word);
        if ((mode is DocumentView.Word or DocumentView.PowerPoint) && !showExample)
        {
            pane.WordToolbar.SetWordMode(mode == DocumentView.Word);
            if (mode == DocumentView.Word) PresentWordVisuals(pane);
            UpdateWordEditingActions(pane);
            var fonts = new[] { "Georgia", "Cambria", "Arial", "Times New Roman", "Aptos", writingFont }
                .Concat(downloadedFonts).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (pane.WordEditingFont.ItemsSource is not string[] previous || !previous.SequenceEqual(fonts))
            {
                pane.WordEditingFont.ItemsSource = fonts;
            }
            pane.WordEditingFont.SelectedItem = writingFont;
        }
        pane.CardsView.Visibility = VisibilityFor((mode == DocumentView.Word && showExample) ||
            (showExample && mode is DocumentView.Visual or DocumentView.Pdf));
        pane.SlidesView.Visibility = VisibilityFor(mode == DocumentView.PowerPoint);
        pane.InsertButton.Visibility = VisibilityFor(mode != DocumentView.Latex &&
            (ReferenceEquals(pane, LeftPane) || mode == DocumentView.Visual));

        if (mode == DocumentView.Latex)
        {
            pane.Code.ApplyTemplate();
            ConnectCodeScroll(pane);
            RefreshCode(pane);
        }
        if (pane.CardsView.Visibility == Visibility.Visible)
        {
            RenderCards(pane);
        }
        if (pane.PdfView.Visibility == Visibility.Visible)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pane.PdfCanvas,
                mode == DocumentView.Word ? "Hoja Word editable" : "Vista PDF del documento");
            ResizePdf(pane);
        }
        RequestPdfPreview(pane);
        if (pane.SlidesView.Visibility == Visibility.Visible)
        {
            RefreshSlides(pane);
        }
        RefreshExternalPreview(pane);
        ApplyPaneZoom(pane);
        if (!CanFind(pane))
        {
            CloseFind(pane);
        }
        ScheduleLatexReview();
    }

    private void RefreshSharedRibbon()
    {
        var wordPanes = panes.Where(pane => pane.Visibility == Visibility.Visible && pane.View == DocumentView.Word);
        var target = wordPanes.FirstOrDefault(pane => pane == textFocus) ?? wordPanes.FirstOrDefault() ??
            panes.FirstOrDefault(pane => pane.Visibility == Visibility.Visible && pane.View == DocumentView.PowerPoint);
        var toolbar = showExample ? null : target?.WordToolbar;
        if (!ReferenceEquals(SharedRibbon.Content, toolbar)) SharedRibbon.Content = toolbar;
    }

    private void UpdateFooter()
    {
        RefreshSharedRibbon();
        var left = ViewLabel(LeftPane.View);
        var right = ViewLabel(RightPane.View);
        ViewPair.Text = layout switch
        {
            LayoutMode.Left => left,
            LayoutMode.Right => right,
            _ => $"{left} ↔ {right}",
        };
        var text = showExample ? $"{DocumentTitle.Text} {ExampleText}" : LeftPane.Editor.Text;
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        WordCount.Text = externalLatex ? "" : $"·  {words:N0} {(words == 1 ? "palabra" : "palabras")}";
        var blocks = showExample ? 4 : academicCount;
        BlockCount.Text = externalLatex && latexDraft is { } source ? $"{source.AsSpan().Count('\n') + 1} líneas" :
            $"{blocks} {(blocks == 1 ? "bloque" : "bloques")}";
        UpdateZoomControls();
    }

    private static string ViewLabel(DocumentView view) => view switch
    {
        DocumentView.Visual => "Editor visual",
        DocumentView.Latex => "Código LaTeX",
        DocumentView.Word => "Word (.docx)",
        DocumentView.Pdf => "PDF (.pdf)",
        DocumentView.PowerPoint => "PowerPoint (.pptx)",
        _ => throw new ArgumentOutOfRangeException(nameof(view)),
    };

    private static Visibility VisibilityFor(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void SetSelected(Button button, bool selected)
    {
        button.Background = selected ? surface : transparent;
        button.BorderBrush = selected ? hairline : transparent;
        button.Foreground = selected ? ink : muted;
    }
}
