using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private bool panesSwapped;
    private double leftShare = 0.5;
    private uint? dividerPointer;

    private void OnToggleNavigation(object sender, RoutedEventArgs args)
    {
        var visible = NavigationToggle.IsChecked == true;
        NavigationColumn.Width = new GridLength(visible ? 224 : 0);
        Navigation.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnModeChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => ApplyWorkspaceMode();

    private void OnPreviewKindChanged(object sender, SelectionChangedEventArgs args)
    {
        var showSource = PreviewKind.SelectedIndex == 1;
        LatexSource.Visibility = showSource ? Visibility.Visible : Visibility.Collapsed;
        Preview.Visibility = PageNavigation.Visibility = showSource ? Visibility.Collapsed : Visibility.Visible;
        RefreshLatexView();
        Preview.Invalidate();
    }

    private void RefreshLatexView()
    {
        if (LatexSource?.Visibility == Visibility.Visible)
        {
            LatexSource.Text = document.GetLatexSource();
        }
    }

    private void OnSwapPanes(object sender, RoutedEventArgs args)
    {
        panesSwapped = !panesSwapped;
        ApplyWorkspaceMode();
    }

    private void OnDividerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (dividerPointer is null && args.GetCurrentPoint(Divider).Properties.IsLeftButtonPressed
            && Divider.CapturePointer(args.Pointer))
        {
            dividerPointer = args.Pointer.PointerId;
            args.Handled = true;
        }
    }

    private void OnDividerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (dividerPointer != args.Pointer.PointerId || Panes.ActualWidth <= 6)
        {
            return;
        }

        var point = args.GetCurrentPoint(Panes).Position;
        leftShare = Math.Clamp((point.X - 3) / (Panes.ActualWidth - 6), 0.28, 0.72);
        ApplyWorkspaceMode();
        args.Handled = true;
    }

    private void OnDividerReleased(object sender, PointerRoutedEventArgs args) =>
        Divider.ReleasePointerCapture(args.Pointer);

    private void OnDividerCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (dividerPointer == args.Pointer.PointerId)
        {
            dividerPointer = null;
        }
    }

    private void ApplyWorkspaceMode()
    {
        var selected = Mode.SelectedItem;
        var split = selected == SplitMode;
        WritingPane.Visibility = selected == PreviewMode ? Visibility.Collapsed : Visibility.Visible;
        PreviewPane.Visibility = selected == WritingMode ? Visibility.Collapsed : Visibility.Visible;
        Divider.Visibility = SwapPanes.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(WritingPane, split && panesSwapped ? 2 : 0);
        Grid.SetColumn(PreviewPane, split && !panesSwapped ? 2 : 0);
        FirstPane.Width = new GridLength(split ? leftShare : 1, GridUnitType.Star);
        DividerColumn.Width = new GridLength(split ? 6 : 0);
        SecondPane.Width = new GridLength(split ? 1 - leftShare : 0, GridUnitType.Star);
        Preview.Invalidate();
    }
}
