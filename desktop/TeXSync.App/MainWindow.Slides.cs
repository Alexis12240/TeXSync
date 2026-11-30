using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private PresentationSlides? presentation;
    private bool updatingSlidePicker;

    private sealed record SlideThumbnail(string Number, string Preview)
    {
        public override string ToString() => $"Diapositiva {Number}: {Preview}";
    }

    private void RefreshSlides(DocumentPane pane)
    {
        IReadOnlyList<string> slides;
        if (showExample)
        {
            slides = [exampleBlocks[0], exampleBlocks[2]];
        }
        else
        {
            try
            {
                presentation ??= document.ReadPresentation();
                slides = presentation.Slides;
            }
            catch (InvalidOperationException error)
            {
                pane.SlidePicker.ItemsSource = null;
                pane.SlideStage.Child = null;
                pane.EditSlideButton.IsEnabled = false;
                pane.SlideStatus.Text = "Presentación no disponible";
                FileStatus.Text = error.Message;
                return;
            }
        }

        if (!ReferenceEquals(pane.SlideTexts, slides))
        {
            pane.SlideTexts = slides;
            updatingSlidePicker = true;
            try
            {
                pane.SlidePicker.ItemsSource = slides.Select((text, index) =>
                    new SlideThumbnail((index + 1).ToString(), text.Split('\n', 2)[0])).ToArray();
                pane.SlidePicker.SelectedIndex = slides.Count == 0
                    ? -1
                    : Math.Clamp(pane.SelectedSlide, 0, slides.Count - 1);
                pane.SelectedSlide = pane.SlidePicker.SelectedIndex;
            }
            finally
            {
                updatingSlidePicker = false;
            }
        }
        RenderSlide(pane);
    }

    private void OnSlideSelection(DocumentPane pane)
    {
        if (!updatingSlidePicker && pane.SlidePicker.SelectedIndex >= 0)
        {
            finishPreviewEdit?.Invoke(true);
            pane.SelectedSlide = pane.SlidePicker.SelectedIndex;
            RenderSlide(pane);
        }
    }

    private void ScrollSlides(DocumentPane pane, PointerRoutedEventArgs args)
    {
        var wheel = args.GetCurrentPoint(pane.SlideScroll).Properties;
        if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0 ||
            (args.KeyModifiers & VirtualKeyModifiers.Control) != 0 ||
            pane.SlideScroll.ScrollableHeight > 1 || pane.SlideTexts is not { Count: > 1 } slides ||
            previewEditingPane == pane)
        {
            return;
        }
        var index = Math.Clamp(pane.SelectedSlide - Math.Sign(wheel.MouseWheelDelta), 0, slides.Count - 1);
        if (index != pane.SelectedSlide)
        {
            pane.SlidePicker.SelectedIndex = index;
            args.Handled = true;
        }
    }

    private void SizeSlide(DocumentPane pane)
    {
        var fit = Math.Min(680, Math.Min(pane.SlideScroll.ActualWidth - 30,
            (pane.SlideScroll.ActualHeight - 30) * 16 / 9));
        pane.SlideStage.Width = Math.Max(1, fit);
        pane.SlideStage.Height = pane.SlideStage.Width * 9 / 16;
    }

    private void RenderSlide(DocumentPane pane)
    {
        if (pane.SlideTexts is not { } slides || pane.SelectedSlide < 0 || pane.SelectedSlide >= slides.Count)
        {
            pane.SlideStage.Child = null;
            pane.EditSlideButton.IsEnabled = false;
            pane.SlideStatus.Text = "Presentación sin diapositivas";
            return;
        }
        var index = pane.SelectedSlide;
        var body = new StackPanel { Spacing = 13 };
        if (showExample)
        {
            body.Children.Add(Label(DocumentTitle.Text, 28, paperAccent, bold: true));
            body.Children.Add(Rule());
            body.Children.Add(ExampleBlockCard(index * 2, 1.5, onPaper: true));
            body.Children.Add(ExampleBlockCard(index * 2 + 1, 1.5, onPaper: true));
        }
        else
        {
            var text = Label(slides[index].Length == 0 ? "Haz clic para escribir" : slides[index], 29, paperInk);
            body.Children.Add(text);
            if (presentation is { } current && index < current.Starts.Count && index < current.Ends.Count)
            {
                var nextStart = index + 1 < current.Starts.Count ? current.Starts[index + 1] : uint.MaxValue;
                for (var asset = 0; asset < academicElements.Count; asset++)
                {
                    var element = academicElements[asset];
                    if (element.TextPosition < current.Starts[index] || element.TextPosition >= nextStart ||
                        element is AcademicElement.Citation)
                    {
                        continue;
                    }
                    var card = AcademicCard(asset, 1.45, allowRemove: false, showHeading: false, editingPane: pane);
                    body.Children.Add(card);
                    if (element is AcademicElement.Figure)
                    {
                        AttachDocumentFigureMenu(card, pane, asset);
                    }
                }
            }
        }
        var frame = Frame(body, paperBackground, new Thickness(53), border: true);
        frame.Width = 960;
        frame.Height = 540;
        frame.CornerRadius = new CornerRadius(2);
        frame.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 960, 540) };
        frame.Tapped += (_, _) => OnEditSlide(pane);
        pane.SlideStage.Child = frame;
        pane.SlideStatus.Text = $"Diapositiva {index + 1} de {slides.Count}";
        pane.EditSlideButton.Visibility = VisibilityFor(!showExample);
        pane.EditSlideButton.IsEnabled = !fileOperation && !showExample && directPreviewEditing;
        SizeSlide(pane);
    }

    private void OnEditSlide(DocumentPane pane)
    {
        var index = pane.SelectedSlide;
        if (finishPreviewEdit is not null || !CanStartPreviewEdit() || presentation is not { } snapshot ||
            index < 0 || index >= snapshot.Slides.Count || pane.SlideStage.Child is not Border frame ||
            frame.Child is not StackPanel body)
        {
            return;
        }
        var original = snapshot.Slides[index];
        LinkSourceSelection(snapshot.Starts[index], snapshot.Ends[index]);
        var originalText = body.Children[0];
        var field = PreviewTextField(original, 29, "Texto de la diapositiva");
        field.MinHeight = 42;
        field.FontFamily = new FontFamily(writingFont);
        var menu = new MenuFlyout();
        foreach (var (label, glyph, action) in new (string, string, Action)[]
        {
            ("Cortar", "\uE8C6", () => CopyWordSelection(pane, cut: true)),
            ("Copiar", "\uE8C8", () => CopyWordSelection(pane, cut: false)),
            ("Pegar", "\uE77F", () => _ = RunWindowAction(() => PasteWordSelectionAsync(pane))),
            ("Mostrar en LaTeX", "\uE943", () => RevealLinkedSource(pane, SelectionStart(),
                SelectionStart() + (uint)System.Text.Encoding.UTF8.GetByteCount(WithLf(field.SelectedText)))),
        })
        {
            var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        field.ContextFlyout = menu;
        var revision = snapshot.Revision;
        StartPreviewEdit(pane, field, original, () => body.Children[0] = originalText, value =>
        {
            var changed = document.UpdateSlideText(revision, (uint)index, value);
            revision = changed.Revision;
            return changed.Text;
        }, original.Length, SelectionStart, () =>
        {
            var start = field.SelectionLength == 0 ? snapshot.Starts[index] : SelectionStart();
            var length = (uint)System.Text.Encoding.UTF8.GetByteCount(
                WithLf(field.SelectionLength == 0 ? field.Text : field.SelectedText));
            LinkSourceSelection(start, start + length);
        });
        uint SelectionStart() => snapshot.Starts[index] +
            (uint)System.Text.Encoding.UTF8.GetByteCount(WithLf(field.Text[..field.SelectionStart]));
        body.Children[0] = field;
    }
    private void AttachDocumentFigureMenu(FrameworkElement card, DocumentPane pane, int index)
    {
        var menu = new MenuFlyout();
        var move = new MenuFlyoutItem { Text = "Mover al cursor de texto", Icon = new FontIcon { Glyph = "\uE7C2" } };
        menu.Opening += (_, _) => move.IsEnabled = previewInsertPoint is { } anchor && anchor.Pane == pane;
        move.Click += (_, _) => _ = RunFileOperation(async () =>
        {
            if (previewInsertPoint is not { } anchor || anchor.Pane != pane)
            {
                return;
            }
            document.MoveFigureToText(document.Render(640).Revision, (uint)index, anchor.Position);
            await AcademicChanged("Imagen movida al cursor.", reuseThumbnails: true);
            LinkSourceSelection(asset: (uint)index);
            await SaveProjectAssets();
        });
        menu.Items.Add(move);
        var alignment = new MenuFlyoutSubItem { Text = "Alinear en la hoja", Icon = new FontIcon { Glyph = "\uE8E4" } };
        foreach (var (name, value) in new[] { ("Izquierda", FigurePosition.Left), ("Centro", FigurePosition.Center), ("Derecha", FigurePosition.Right) })
        {
            AddMenuAction(alignment.Items, name, async () =>
            {
                var revision = document.Render(640).Revision;
                document.SetFigureAlignment(revision, (uint)index, value);
                await AcademicChanged("Imagen alineada.", reuseThumbnails: true);
                LinkSourceSelection(asset: (uint)index);
                await SaveProjectAssets();
            });
        }
        menu.Items.Add(alignment);
        AddMenuAction(menu.Items, "Recortar imagen…", () => CropImage(document.Render(640).Revision, (uint)index));
        var locate = new MenuFlyoutItem { Text = "Mostrar en LaTeX", Icon = new FontIcon { Glyph = "\uE943" } };
        locate.Click += (_, _) => RevealLinkedSource(pane, asset: (uint)index);
        menu.Items.Add(locate);
        card.ContextFlyout = menu;
        card.Tapped += (_, _) => LinkSourceSelection(asset: (uint)index);
    }
}
