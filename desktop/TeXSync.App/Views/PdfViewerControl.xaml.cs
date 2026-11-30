// SPDX-License-Identifier: Apache-2.0
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TeXSync.App.Controls;
using TeXSync.App.Services.Pdf;
using TeXSync.Core.Services;
using TeXSync.Interop;
using Windows.Foundation;
using Windows.System;

namespace TeXSync.App.Views;

public sealed partial class PdfViewerControl : UserControl
{
    private readonly PdfSyncHighlightLayer highlight = new();
    private readonly DispatcherTimer pulseTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private PdfDoubleBufferedDocumentService.Snapshot? snapshot;
    private PdfViewportLayout? layout;
    private (uint Pointer, int Page, Point Origin)? gesture;
    private long pulseStart;
    private bool updating;
    private bool rasterizing;
    private bool rasterRequested;
    private XamlRoot? monitoredRoot;
    private double previousDisplayScale;
    private bool fitPage;
    private bool invert;
    private int currentPage;

    public PdfViewerControl()
    {
        InitializeComponent();
        IsTabStop = true;
        SetIcon(ZoomOutButton, "Alejar", "M5,12 H19", "M4,10 H20 V14 H4 Z");
        SetIcon(ZoomInButton, "Acercar", "M5,12 H19 M12,5 V19", "M4,10 H20 V14 H4 Z");
        SetIcon(PreviousButton, "Página anterior", "M14,5 L7,12 L14,19", "M7,12 L16,5 V19 Z");
        SetIcon(NextButton, "Página siguiente", "M10,5 L17,12 L10,19", "M17,12 L8,5 V19 Z");
        SetIcon(FacingButton, "Alternar páginas enfrentadas", "M3,5 H21 V19 H3 Z M12,5 V19", "M4,6 H12 V18 H4 Z");
        SetIcon(HighlightButton, "Modo Resaltar para sincronizar", "M6,15 L15,6 L19,10 L10,19 H6 Z M4,20 H12", "M6,15 L15,6 L19,10 L10,19 H6 Z", "DuotoneAmber");
        SetIcon(FollowButton, "Seguir cursor automáticamente", "M12,4 V20 M4,12 H20 M8,8 H16 V16 H8 Z", "M8,8 H16 V16 H8 Z");
        SetIcon(RecompileButton, "Recompilar", "M19,11 A7,7 0 1 0 18,17 M19,5 V11 H13", "M8,9 H16 V15 H8 Z", "DuotoneGreen");
        SetIcon(StatusButton, "Log y estado de compilación", "M6,4 H18 V20 H6 Z M9,9 H15 M9,13 H15 M9,16 H13", "M6,4 H18 V8 H6 Z");
        ZoomChoice.SelectedIndex = 0;
        pulseTimer.Tick += (_, _) =>
        {
            var elapsed = Environment.TickCount64 - pulseStart;
            highlight.PulseOpacity = Math.Max(0, 1 - elapsed / 950f);
            Pages.Invalidate();
            if (highlight.PulseOpacity == 0) pulseTimer.Stop();
        };
        Loaded += (_, _) =>
        {
            monitoredRoot = XamlRoot;
            if (monitoredRoot is not null)
            {
                previousDisplayScale = monitoredRoot.RasterizationScale;
                monitoredRoot.Changed += DpiChanged;
            }
        };
        Unloaded += (_, _) =>
        {
            pulseTimer.Stop();
            if (monitoredRoot is not null) monitoredRoot.Changed -= DpiChanged;
            monitoredRoot = null;
        };
        HighlightButton.Unchecked += (_, _) => ClearRequested?.Invoke();
        UpdateNavigation();
    }

    internal event Action? RecompileRequested;
    internal event Action? ResourcesRequested;
    internal event Action? EngineRequested;
    internal event Action? LuaRequested;
    internal event Action? ClearRequested;
    internal event Action<PdfReverseMatch>? SelectionResolved;
    internal event Action<Exception>? RenderFailed;
    internal ScrollViewer ViewerScroll => DocumentScroll;
    internal bool FollowCursor => FollowButton.IsChecked == true && FollowButton.IsEnabled;
    internal bool HasSnapshot(PdfDoubleBufferedDocumentService.Snapshot value) => snapshot == value;

    internal async Task PrepareAsync(PdfDoubleBufferedDocumentService.Snapshot next)
    {
        var initial = Capture();
        var projected = Arrange(next);
        await LoadVisibleAsync(next, projected, projected.Restore(initial));
        var latest = Capture();
        var latestLayout = Arrange(next);
        await LoadVisibleAsync(next, latestLayout, latestLayout.Restore(latest), onlyViewport: true);
    }

    internal void Show(PdfDoubleBufferedDocumentService.Snapshot? next)
    {
        if (snapshot == next) return;
        var anchor = Capture();
        snapshot = next;
        Clear();
        Reflow(anchor);
        EmptyMessage.Visibility = next is null ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void UpdateAppearance(bool night)
    {
        if (invert == night) return;
        invert = night;
        Pages.Invalidate();
    }

    internal void SetEngineActions(string? action, bool allowLua, bool busy)
    {
        EngineButton.Content = action;
        EngineButton.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        LuaButton.Visibility = allowLua ? Visibility.Visible : Visibility.Collapsed;
        EngineButton.IsEnabled = LuaButton.IsEnabled = ResourcesButton.IsEnabled = !busy;
    }

    internal void SetCompilationStatus(string notice, bool busy, bool canCompile, bool syncEnabled, string? log = null)
    {
        var message = string.IsNullOrWhiteSpace(notice) ? "PDF compilado." : notice;
        CompileMessage.Text = message;
        CompileLog.Text = log ?? "";
        LogScroll.Visibility = string.IsNullOrEmpty(log) ? Visibility.Collapsed : Visibility.Visible;
        EmptyMessage.Text = string.IsNullOrWhiteSpace(notice) ? "Esperando compilación LaTeX…" : notice;
        CompileProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RecompileButton.IsEnabled = canCompile && !busy;
        FollowButton.IsEnabled = HighlightButton.IsEnabled = syncEnabled;
    }

    internal void Pulse(IReadOnlyList<PdfSyncRect> rects)
    {
        if (rects.Count == 0 || layout is null) return;
        highlight.ForwardPulse = rects;
        highlight.PulseOpacity = 1;
        pulseStart = Environment.TickCount64;
        pulseTimer.Start();
        if (Project(rects[0]) is { } target)
        {
            var zoom = DocumentScroll.ZoomFactor;
            var position = target.Top * zoom;
            if (position < DocumentScroll.VerticalOffset ||
                target.Bottom * zoom > DocumentScroll.VerticalOffset + DocumentScroll.ViewportHeight)
            {
                DocumentScroll.ChangeView(null, Math.Max(0, position - DocumentScroll.ViewportHeight * .35),
                    null, disableAnimation: false);
            }
        }
        Pages.Invalidate();
    }

    internal void ReleaseCanvas() => Pages.RemoveFromVisualTree();

    internal void Clear()
    {
        gesture = null;
        pulseTimer.Stop();
        highlight.Clear();
        Pages.Invalidate();
    }

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == VirtualKey.Escape)
        {
            ClearRequested?.Invoke();
            e.Handled = true;
        }
    }

    private static void SetIcon(ButtonBase button, string label, string stroke, string fill, string role = "DuotoneBlue")
    {
        var resources = Application.Current.Resources.MergedDictionaries
            .Single(dictionary => dictionary.ContainsKey("DuotoneIcon24Template"));
        // The fallback brush is used before an element has inherited its theme.
        UpdateIcon();
        button.ActualThemeChanged += (_, _) => UpdateIcon();
        void UpdateIcon()
        {
            var theme = button.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
            var brush = (Brush)((ResourceDictionary)resources.ThemeDictionaries[theme])[role];
            button.Content = new SettingsWindow.DuotoneIcon(18, stroke, fill, brush);
        }
        button.ContentTemplate = (DataTemplate)resources["DuotoneIcon24Template"];
        ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, label);
    }

    private PdfViewportLayout Arrange(PdfDoubleBufferedDocumentService.Snapshot value) =>
        new(value.Sizes, Math.Max(180, DocumentScroll.ActualWidth - 2),
            Math.Max(150, DocumentScroll.ActualHeight), fitPage, FacingButton.IsChecked == true);

    private PdfScrollAnchor Capture() =>
        layout?.Capture(DocumentScroll.VerticalOffset / DocumentScroll.ZoomFactor) ?? default;

    private void Reflow(PdfScrollAnchor anchor)
    {
        if (Pages is null || PageNumber is null) return;
        updating = true;
        try
        {
            layout = snapshot is { } next ? Arrange(next) : null;
            Pages.Width = layout?.Width ?? 1;
            Pages.Height = layout?.Height ?? 1;
            currentPage = Math.Clamp(anchor.PageIndex, 0, Math.Max(0, (layout?.Count ?? 0) - 1));
            if (layout is { } pages)
            {
                DocumentScroll.UpdateLayout();
                DocumentScroll.ChangeView(null, pages.Restore(anchor) * DocumentScroll.ZoomFactor, null,
                    disableAnimation: true);
                TrackVisiblePage(pages);
            }
            UpdateNavigation();
        }
        finally
        {
            updating = false;
        }
        Pages.Invalidate();
        _ = RequestRasterAsync();
    }

    private uint Bucket(PdfPageBounds bounds) =>
        PdfViewportLayout.RasterBucket(bounds, XamlRoot?.RasterizationScale ?? 1, DocumentScroll.ZoomFactor);

    private async Task LoadVisibleAsync(PdfDoubleBufferedDocumentService.Snapshot value, PdfViewportLayout pages,
        double offset, bool onlyViewport = false)
    {
        var height = Math.Max(1, DocumentScroll.ViewportHeight) / DocumentScroll.ZoomFactor;
        var visible = pages.PageRange(offset, height);
        var nearby = onlyViewport ? visible : pages.PageRange(offset, height, extraRows: 1);
        for (var page = nearby.First; page < nearby.End; page++)
        {
            await value.EnsurePageAsync(page, Bucket(pages[page]));
        }
    }

    private void DpiChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (previousDisplayScale == sender.RasterizationScale) return;
        previousDisplayScale = sender.RasterizationScale;
        _ = RequestRasterAsync();
    }

    private async Task RequestRasterAsync()
    {
        rasterRequested = true;
        if (rasterizing) return;
        rasterizing = true;
        try
        {
            while (rasterRequested)
            {
                rasterRequested = false;
                if (snapshot is not { } current || layout is not { } pages) continue;
                try
                {
                    await LoadVisibleAsync(current, pages, DocumentScroll.VerticalOffset / DocumentScroll.ZoomFactor);
                    if (snapshot == current) Pages.Invalidate();
                }
                catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    if (snapshot == current) RenderFailed?.Invoke(error);
                }
            }
        }
        finally
        {
            rasterizing = false;
        }
    }

    private void DrawRegions(CanvasVirtualControl sender, CanvasRegionsInvalidatedEventArgs args)
    {
        if (snapshot is not { } current || layout is not { } pages) return;
        foreach (var region in args.InvalidatedRegions)
        {
            using var drawing = sender.CreateDrawingSession(region);
            var (first, end) = pages.PageRange(region.Top, region.Height);
            for (var page = first; page < end; page++)
            {
                var bounds = pages[page];
                var dest = AsRect(bounds);
                if (dest.Left > region.Right || dest.Right < region.Left || dest.Bottom < region.Top || dest.Top > region.Bottom)
                    continue;
                var bitmap = current.Get(page, Bucket(bounds));
                if (bitmap is null) continue;
                if (invert)
                {
                    using var inverse = new InvertEffect { Source = bitmap };
                    using var exposure = new LinearTransferEffect
                    {
                        Source = inverse, RedSlope = .86f, GreenSlope = .86f, BlueSlope = .86f,
                        RedOffset = .06f, GreenOffset = .07f, BlueOffset = .085f,
                    };
                    drawing.DrawImage(exposure, dest, bitmap.Bounds);
                }
                else
                {
                    drawing.DrawImage(bitmap, dest);
                }
            }
            highlight.Draw(drawing, region, Project);
        }
    }

    private Rect? Project(PdfSyncRect rect)
    {
        if (layout is not { } pages || snapshot is not { } current || rect.Page == 0 || rect.Page > pages.Count)
            return null;
        var page = (int)rect.Page - 1;
        var bounds = pages[page];
        var size = current.Sizes[page];
        var scale = bounds.Width / size.Width * (96.0 / 72.0);
        var x = Math.Clamp(bounds.X + rect.X * scale, bounds.X, bounds.X + bounds.Width);
        var y = Math.Clamp(bounds.Y + rect.Y * scale, bounds.Y, bounds.Bottom);
        var right = Math.Clamp(bounds.X + (rect.X + rect.Width) * scale, x, bounds.X + bounds.Width);
        var bottom = Math.Clamp(bounds.Y + (rect.Y + rect.Height) * scale, y, bounds.Bottom);
        return right > x && bottom > y ? new Rect(x, y, right - x, bottom - y) : null;
    }

    private static Rect AsRect(PdfPageBounds bounds) => new(bounds.X, bounds.Y, bounds.Width, bounds.Height);

    private void StartSelection(object sender, PointerRoutedEventArgs args)
    {
        if (HighlightButton.IsChecked != true || !HighlightButton.IsEnabled || snapshot?.Sync is null ||
            layout is not { } pages) return;
        var position = args.GetCurrentPoint(Pages);
        var page = pages.PageAt(position.Position.X, position.Position.Y);
        if (!position.Properties.IsLeftButtonPressed || page < 0) return;
        if (!Pages.CapturePointer(args.Pointer)) return;
        gesture = (args.Pointer.PointerId, page, position.Position);
        Focus(FocusState.Pointer);
        args.Handled = true;
    }

    private void MoveSelection(object sender, PointerRoutedEventArgs args)
    {
        if (gesture is not { } active || active.Pointer != args.Pointer.PointerId || layout is not { } pages) return;
        highlight.DragMarquee = Marquee(active.Origin, args.GetCurrentPoint(Pages).Position, pages[active.Page]);
        Pages.Invalidate();
        args.Handled = true;
    }

    private void CommitSelection(object sender, PointerRoutedEventArgs args)
    {
        if (gesture is not { } active || active.Pointer != args.Pointer.PointerId) return;
        var box = highlight.DragMarquee;
        gesture = null;
        highlight.DragMarquee = null;
        Pages.ReleasePointerCapture(args.Pointer);
        args.Handled = true;
        if (snapshot is not { Sync: { } sync } current || layout is not { } pages) return;
        var bounds = pages[active.Page];
        var scale = current.Sizes[active.Page].Width / bounds.Width * (72.0 / 96.0);
        var page = (uint)active.Page + 1;
        var selection = box is { Width: > 3, Height: > 3 } drag
            ? new PdfSyncRect(page, (float)((drag.X - bounds.X) * scale), (float)((drag.Y - bounds.Y) * scale),
                (float)(drag.Width * scale), (float)(drag.Height * scale)) : (PdfSyncRect?)null;
        var match = sync.Reverse(page, (float)((active.Origin.X - bounds.X) * scale),
            (float)((active.Origin.Y - bounds.Y) * scale), selection);
        if (match.Quality == PdfSyncQuality.NotFound)
        {
            ClearRequested?.Invoke();
        }
        else
        {
            highlight.PinnedHighlight = match.Rectangles;
            SelectionResolved?.Invoke(match);
        }
        Pages.Invalidate();
    }

    private static Rect Marquee(Point a, Point b, PdfPageBounds bounds)
    {
        var x = Math.Clamp(b.X, bounds.X, bounds.X + bounds.Width);
        var y = Math.Clamp(b.Y, bounds.Y, bounds.Bottom);
        return new Rect(Math.Min(a.X, x), Math.Min(a.Y, y), Math.Abs(a.X - x), Math.Abs(a.Y - y));
    }

    private void CancelSelection(object sender, PointerRoutedEventArgs args)
    {
        if (gesture is not { } active || active.Pointer != args.Pointer.PointerId) return;
        gesture = null;
        highlight.DragMarquee = null;
        Pages.Invalidate();
    }

    private void ViewportChanged(object sender, SizeChangedEventArgs args) => Reflow(Capture());

    private void ScrollChanged(object sender, ScrollViewerViewChangedEventArgs args)
    {
        if (updating || layout is not { Count: > 0 } pages) return;
        if (TrackVisiblePage(pages)) UpdateNavigation();
        _ = RequestRasterAsync();
    }

    private bool TrackVisiblePage(PdfViewportLayout pages)
    {
        if (pages.Count == 0) return false;
        var center = (DocumentScroll.VerticalOffset + DocumentScroll.ViewportHeight * .35) / DocumentScroll.ZoomFactor;
        var index = pages.FirstPageInRow(center);
        if (pages[currentPage].Y == pages[index].Y) return false;
        currentPage = index;
        return true;
    }

    private void Navigate(int page)
    {
        if (layout is not { Count: > 0 } pages) return;
        currentPage = Math.Clamp(page, 0, pages.Count - 1);
        DocumentScroll.ChangeView(null, pages[currentPage].Y * DocumentScroll.ZoomFactor, null, disableAnimation: false);
        UpdateNavigation();
    }

    private void UpdateNavigation()
    {
        var wasUpdating = updating;
        updating = true;
        var count = layout?.Count ?? 0;
        PageNumber.IsEnabled = count > 0;
        PageNumber.Maximum = Math.Max(1, count);
        PageNumber.Value = count > 0 ? currentPage + 1 : double.NaN;
        PageCount.Text = $"/ {count}";
        PreviousButton.IsEnabled = currentPage > 0;
        NextButton.IsEnabled = currentPage + 1 < count;
        updating = wasUpdating;
    }

    private void PageNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!updating && double.IsFinite(args.NewValue)) Navigate((int)args.NewValue - 1);
    }

    private void PreviousClick(object sender, RoutedEventArgs args) => Navigate(currentPage - 1);
    private void NextClick(object sender, RoutedEventArgs args) => Navigate(currentPage + 1);
    private void FacingClick(object sender, RoutedEventArgs args) => Reflow(Capture());
    private void RecompileClick(object sender, RoutedEventArgs args) => RecompileRequested?.Invoke();
    private void LuaClick(object sender, RoutedEventArgs args) => LuaRequested?.Invoke();
    private void EngineClick(object sender, RoutedEventArgs args) => EngineRequested?.Invoke();
    private void ResourcesClick(object sender, RoutedEventArgs args) => ResourcesRequested?.Invoke();
    private void ZoomInClick(object sender, RoutedEventArgs args) => ZoomBy(1.15f);
    private void ZoomOutClick(object sender, RoutedEventArgs args) => ZoomBy(1 / 1.15f);
    private void ZoomBy(float factor) =>
        DocumentScroll.ChangeView(null, null, Math.Clamp(DocumentScroll.ZoomFactor * factor, .25f, 4f), disableAnimation: false);

    private void ZoomChanged(object sender, SelectionChangedEventArgs args)
    {
        if (DocumentScroll is null || ZoomChoice.SelectedIndex < 0) return;
        var anchor = Capture();
        var option = ZoomChoice.SelectedIndex;
        fitPage = option == 1;
        Reflow(anchor);
        var zoom = option switch { 2 => .5f, 3 => .75f, 5 => 1.25f, 6 => 1.5f, 7 => 2f, _ => 1f };
        DocumentScroll.ChangeView(null, layout?.Restore(anchor) * zoom, zoom, disableAnimation: true);
    }
}
