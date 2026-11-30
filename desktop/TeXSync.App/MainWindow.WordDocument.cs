using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TeXSync.Interop;
using Windows.System;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private sealed class WordRange(uint start, uint end)
    {
        public uint Start = start;
        public uint End = end;
    }

    private void FocusNewDocument(DocumentPane pane)
    {
        if (pane.View == DocumentView.Word)
        {
            pane.WordPages.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                pane.WordScroll.UpdateLayout();
                if (pane.WordFirstField is { } field)
                {
                    field.Focus(FocusState.Programmatic);
                    field.Select(0, 0);
                }
            });
        }
        else if (pane.View == DocumentView.PowerPoint)
        {
            pane.DispatcherQueue.TryEnqueue(() => OnEditSlide(pane));
        }
        else
        {
            pane.Editor.Focus(FocusState.Programmatic);
        }
    }

    private void RenderWordDocument(DocumentPane pane)
    {
        var snapshot = document.Render(640);
        if (pane.WordStoryRevision == snapshot.Revision && pane.WordStoryFont == writingFont &&
            pane.WordStoryRuler == showWordRuler && pane.WordPages.Children.Count > 0)
        {
            return;
        }
        var offset = pane.WordScroll.VerticalOffset;
        pane.WordStoryRevision = snapshot.Revision;
        pane.WordStoryFont = writingFont;
        pane.WordStoryRuler = showWordRuler;
        pane.WordPages.Children.Clear();
        pane.WordFirstField = null;
        var text = Encoding.UTF8.GetBytes(snapshot.Text);
        var ranges = new List<WordRange>();
        var revision = snapshot.Revision;
        var length = (uint)text.Length;
        var current = NewSheet();
        var position = 0u;
        var reachedEndWithObject = false;

        foreach (var asset in Enumerable.Range(0, academicElements.Count).OrderBy(index => academicElements[index].TextPosition))
        {
            var anchor = academicElements[asset].TextPosition;
            if (anchor < position || anchor > length)
            {
                continue;
            }
            AppendText(anchor);
            var card = AcademicCard(asset, 1, allowRemove: false, showHeading: false, editingPane: pane);
            current.Children.Add(card);
            if (academicElements[asset] is AcademicElement.Figure)
            {
                AttachDocumentFigureMenu(card, pane, asset);
            }
            reachedEndWithObject = anchor == length;
        }
        AppendText(length, force: reachedEndWithObject || current.Children.Count == 0);
        if (offset > 0)
        {
            pane.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => pane.WordScroll.ChangeView(null, offset, null, disableAnimation: true));
        }

        StackPanel NewSheet()
        {
            var body = new StackPanel { Spacing = 8 };
            var paper = Frame(body, paperBackground, new Thickness(66, 56, 66, 62));
            paper.Width = WordPageWidth(pane);
            paper.MinHeight = paper.Width * 1.294;
            paper.HorizontalAlignment = HorizontalAlignment.Center;
            paper.CornerRadius = new CornerRadius(2);
            if (showWordRuler)
            {
                var ruler = new Grid { Width = WordPageWidth(pane), Height = 24, ColumnSpacing = 0, Background = surface };
                for (var index = 0; index < 16; index++)
                {
                    ruler.ColumnDefinitions.Add(new ColumnDefinition());
                    var tick = Label($"│ {index + 1}", 10, muted);
                    tick.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(tick, index);
                    ruler.Children.Add(tick);
                }
                pane.WordPages.Children.Add(ruler);
            }
            pane.WordPages.Children.Add(paper);
            paper.Tapped += (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, paper) && body.Children.OfType<TextBox>().LastOrDefault() is { } field)
                {
                    field.Focus(FocusState.Pointer);
                    field.Select(field.Text.Length, 0);
                }
            };
            return body;
        }

        void AppendText(uint end, bool force = false)
        {
            var split = Array.IndexOf(text, (byte)'\f', (int)position, (int)(end - position));
            while (split >= 0)
            {
                AddField(position, (uint)split);
                position = (uint)split + 1;
                current = NewSheet();
                split = Array.IndexOf(text, (byte)'\f', (int)position, (int)(end - position));
                force = true;
            }
            if (position < end || force)
            {
                AddField(position, end);
            }
            position = end;
        }

        void AddField(uint start, uint end)
        {
            var range = new WordRange(start, end);
            ranges.Add(range);
            var previous = Encoding.UTF8.GetString(text.AsSpan((int)start, (int)(end - start)));
            var field = PreviewTextField(previous, 16, "Texto de Word");
            field.Padding = new Thickness(0, 0, 0, 3);
            field.MinHeight = 24;
            field.IsReadOnly = !directPreviewEditing || fileOperation;
            ToolTipService.SetToolTip(field, null);
            pane.WordFirstField ??= field;

            uint SelectionStart() => range.Start + (uint)Encoding.UTF8.GetByteCount(WithLf(field.Text[..field.SelectionStart]));
            void TrackSelection(bool link)
            {
                if (!ReferenceEquals(wordEditField, field))
                {
                    return;
                }
                var offset = SelectionStart();
                var selectedBytes = (uint)Encoding.UTF8.GetByteCount(WithLf(field.SelectedText));
                previewInsertPoint = (pane, offset);
                UpdateWordEditingActions(pane);
                if (link && selectedBytes != 0)
                {
                    LinkSourceSelection(offset, offset + selectedBytes);
                }
            }

            bool Publish(string value)
            {
                if (value == previous)
                {
                    return true;
                }
                if (fileOperation || !CanStartPreviewEdit())
                {
                    return false;
                }
                try
                {
                    var before = new PdfTextSelection(revision, range.Start, range.End, previous);
                    var edited = document.UpdatePdfText(before, value);
                    var newEnd = range.Start + (uint)Encoding.UTF8.GetByteCount(value);
                    var shift = (long)newEnd - range.End;
                    foreach (var next in ranges.Skip(ranges.IndexOf(range) + 1))
                    {
                        next.Start = (uint)(next.Start + shift);
                        next.End = (uint)(next.End + shift);
                    }
                    range.End = newEnd;
                    previous = value;
                    revision = edited.Revision;
                    pane.WordStoryRevision = revision;
                    UpdateEditors(edited.Text);
                    MarkProjectChanged();
                    RefreshPanelsAfterEdit();
                    return true;
                }
                catch (InvalidOperationException error)
                {
                    FileStatus.Text = error.Message;
                    return false;
                }
            }

            void BreakPage()
            {
                var caret = SelectionStart() + 1;
                var value = field.Text.Remove(field.SelectionStart, field.SelectionLength).Insert(field.SelectionStart, "\f");
                if (Publish(WithLf(value)))
                {
                    pane.WordStoryRevision = null;
                    RenderWordDocument(pane);
                    var afterBreak = pane.WordPages.Children.OfType<Border>()
                        .SelectMany(sheet => (sheet.Child as StackPanel)?.Children.OfType<TextBox>() ?? [])
                        .FirstOrDefault(candidate => candidate.Tag is uint begin && begin == caret);
                    afterBreak?.Focus(FocusState.Programmatic);
                }
            }

            field.Tag = start;
            field.GotFocus += (_, _) =>
            {
                finishPreviewEdit?.Invoke(true);
                previewEditingPane = textFocus = pane;
                wordEditField = field;
                wordInsertPageBreak = BreakPage;
                field.IsReadOnly = !CanStartPreviewEdit();
                TrackSelection(link: false);
                LinkSourceSelection(range.Start, range.End);
            };
            field.SelectionChanged += (_, _) => TrackSelection(link: true);
            field.TextChanged += (_, _) =>
            {
                var value = WithLf(field.Text);
                if (value != previous && !Publish(value))
                {
                    field.Text = previous;
                }
                TrackSelection(link: false);
            };
            field.Paste += (_, args) => PasteWorkspaceImage(pane, args, SelectionStart());
            field.PreviewKeyDown += (_, args) =>
            {
                if (args.Key == VirtualKey.Enter && Microsoft.UI.Input.InputKeyboardSource
                    .GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                {
                    args.Handled = true;
                    BreakPage();
                }
            };
            var menu = new MenuFlyout();
            field.ContextFlyout = menu;
            menu.Opening += (_, _) =>
            {
                field.Focus(FocusState.Programmatic);
                menu.Items.Clear();
                var selected = field.SelectionLength != 0;
                MenuAction("Cortar", "\uE8C6", () => CopyWordSelection(pane, cut: true), selected && !field.IsReadOnly);
                MenuAction("Copiar", "\uE8C8", () => CopyWordSelection(pane, cut: false), selected);
                MenuAction("Pegar", "\uE77F", () => _ = RunWindowAction(() => PasteWordSelectionAsync(pane)), !field.IsReadOnly);
                menu.Items.Add(new MenuFlyoutSeparator());
                MenuAction("Seleccionar todo el texto", "\uE8B3", field.SelectAll, field.Text.Length > 0);
                MenuAction("Salto de página", "\uE7C3", BreakPage, !field.IsReadOnly);
                MenuAction("Mostrar en LaTeX", "\uE943", () => RevealLinkedSource(pane, SelectionStart(),
                    SelectionStart() + (uint)Encoding.UTF8.GetByteCount(WithLf(field.SelectedText))), true);
            };
            field.LostFocus += (_, _) =>
            {
                if (ReferenceEquals(wordEditField, field))
                {
                    previewEditingPane = null;
                }
            };
            current.Children.Add(field);

            void MenuAction(string name, string glyph, Action action, bool enabled)
            {
                var item = new MenuFlyoutItem { Text = name, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }
        }
    }

    private static double WordPageWidth(DocumentPane pane) =>
        pane.WordScroll.ActualWidth <= 0 ? 760 : Math.Clamp(pane.WordScroll.ActualWidth - 38, 360, 760);

    private static void ResizeWordDocument(DocumentPane pane)
    {
        var width = WordPageWidth(pane);
        foreach (var sheet in pane.WordPages.Children.OfType<FrameworkElement>())
        {
            sheet.Width = width;
            if (sheet is Border)
            {
                sheet.MinHeight = width * 1.294;
            }
        }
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
