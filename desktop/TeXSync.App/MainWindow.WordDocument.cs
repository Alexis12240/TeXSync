using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TeXSync.Interop;
using TeXSync.Core.Services;
using TeXSync.App.Views;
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
        var pageOptions = document.ReadWordPageOptions();
        var authoring = document.ReadWordAuthoring();
        var nextField = 0;
        pane.WordLandscape = pageOptions.Landscape;
        pane.WordLetter = pageOptions.Letter;
        pane.WordMargin = pageOptions.Margin;
        pane.WordLanguage = pageOptions.Language.Length > 0 ? pageOptions.Language : "es-MX";
        var offset = pane.WordScroll.VerticalOffset;
        pane.WordStoryRevision = snapshot.Revision;
        pane.WordStoryFont = writingFont;
        pane.WordStoryRuler = showWordRuler;
        pane.WordPages.Children.Clear();
        pane.WordVisuals.Clear();
        pane.WordFirstField = null;
        var text = Encoding.UTF8.GetBytes(snapshot.Text);
        var ranges = new List<WordRange>();
        var revision = snapshot.Revision;
        var length = (uint)text.Length;
        var sheets = 0;
        var floating = new List<(Canvas Layer, FrameworkElement Visual, short Order)>();
        var overlays = new Dictionary<StackPanel, (Canvas Back, Canvas Front)>();
        var current = NewSheet();
        var position = 0u;
        var reachedEndWithObject = false;

        var wordGroups = new Dictionary<string, StackPanel>();
        foreach (var asset in Enumerable.Range(0, academicElements.Count).OrderBy(index => academicElements[index].TextPosition))
        {
            var anchor = academicElements[asset].TextPosition;
            if (anchor < position || anchor > length)
            {
                continue;
            }
            AppendText(anchor);
            if (academicElements[asset] is AcademicElement.Figure figure)
            {
                var layer = figure.Visual.Wrap switch
                {
                    WordFigureWrap.BehindText => overlays[current].Back,
                    WordFigureWrap.InFrontOfText => overlays[current].Front,
                    _ => null,
                };
                if (layer is not null && figure.Visual.GroupId is null)
                {
                    var visual = CreateWordFigure(pane, asset, figure, page: layer);
                    var scale = WordPageWidth(pane) / WordPaperWidthPoints(pane);
                    Canvas.SetLeft(visual, figure.Visual.X * scale);
                    Canvas.SetTop(visual, figure.Visual.Y * scale);
                    floating.Add((layer, visual, figure.Visual.Layer));
                }
                else if (figure.Visual.GroupId is { } group)
                {
                    if (!wordGroups.TryGetValue(group, out var row))
                    {
                        row = new StackPanel { Orientation = figure.Visual.GroupStyle == WordGroupStyle.Overlay
                            ? Orientation.Vertical : Orientation.Horizontal, Spacing = 5,
                            HorizontalAlignment = HorizontalAlignment.Center };
                        wordGroups.Add(group, row);
                        current.Children.Add(row);
                    }
                    var count = academicElements.OfType<AcademicElement.Figure>().Count(item => item.Visual.GroupId == group);
                    row.Children.Add(CreateWordFigure(pane, asset, figure, count));
                }
                else
                {
                    current.Children.Add(CreateWordFigure(pane, asset, figure, page: overlays[current].Front));
                }
            }
            else
            {
                var card = AcademicCard(asset, 1, allowRemove: false, showHeading: false, editingPane: pane);
                current.Children.Add(card);
                if (academicElements[asset] is AcademicElement.Table)
                    card.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => SelectWordTable(pane, asset)), true);
            }
            reachedEndWithObject = anchor == length;
        }
        AppendText(length, force: reachedEndWithObject || ranges.Count == 0);
        foreach (var floatingObject in floating.OrderBy(item => item.Order))
            floatingObject.Layer.Children.Add(floatingObject.Visual);
        if (offset > 0)
        {
            pane.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => pane.WordScroll.ChangeView(null, offset, null, disableAnimation: true));
        }

        StackPanel NewSheet()
        {
            var margin = WordMarginDip(pane);
            var body = new StackPanel { Spacing = 8, Margin = new Thickness(margin) };
            var behind = new Canvas();
            var front = new Canvas();
            var sheet = new Grid { Children = { behind, body, front } };
            overlays.Add(body, (behind, front));
            sheets++;
            var header = WordPageBand(pane, pageOptions, footer: false, sheets);
            var footer = WordPageBand(pane, pageOptions, footer: true, sheets);
            header.VerticalAlignment = VerticalAlignment.Top;
            header.Margin = new Thickness(margin, Math.Max(2, margin * .28), margin, 0);
            footer.VerticalAlignment = VerticalAlignment.Bottom;
            footer.Margin = new Thickness(margin, 0, margin, Math.Max(2, margin * .28));
            sheet.Children.Add(header);
            sheet.Children.Add(footer);
            if (pageOptions.Watermark.Length > 0)
            {
                var watermark = Label(pageOptions.Watermark, 25, paperMuted);
                watermark.Opacity = .28;
                watermark.HorizontalAlignment = HorizontalAlignment.Center;
                body.Children.Add(watermark);
            }
            var background = paperBackground;
            if (uint.TryParse(pageOptions.Color, System.Globalization.NumberStyles.HexNumber, null, out var color))
                background = Brush((byte)(color >> 16), (byte)(color >> 8), (byte)color);
            var paper = Frame(sheet, background, new Thickness(0));
            paper.Width = WordPageWidth(pane);
            paper.MinHeight = paper.Width * WordPageRatio(pane);
            paper.HorizontalAlignment = HorizontalAlignment.Center;
            paper.CornerRadius = new CornerRadius(2);
            if (showWordRuler || pane.WordGridLines)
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
                if (ReferenceEquals(args.OriginalSource, paper) && body.Children.OfType<Grid>().SelectMany(grid => grid.Children.OfType<TextBox>()).LastOrDefault() is { } field)
                {
                    field.Focus(FocusState.Pointer);
                    field.Select(field.Text.Length, 0);
                }
            };
            return body;
        }

        void AppendText(uint end, bool force = false)
        {
            while (nextField < authoring.Fields.Length && authoring.Fields[nextField].Position <= end)
            {
                var field = authoring.Fields[nextField++];
                AppendSegment(field.Position, false);
                current.Children.Add(WordFieldView(field, authoring, text));
            }
            AppendSegment(end, force);
        }

        void AppendSegment(uint end, bool force)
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
            var marks = authoring.Marks.Where(mark => mark.Start < end && mark.End > start).ToArray();
            var formatted = marks.Length > 0 ? WordFormattedText(text, start, end, marks) : null;
            var host = new Grid { Children = { field } };
            if (formatted is not null)
            {
                field.Opacity = 0;
                formatted.IsHitTestVisible = false;
                host.Children.Add(formatted);
            }
            field.Padding = new Thickness(0, 0, 0, 3);
            field.Background = transparent;
            field.Resources["TextControlBackgroundFocused"] = transparent;
            field.Resources["TextControlBackgroundPointerOver"] = transparent;
            field.MinHeight = 24;
            if (pageOptions.NumberLines) field.Header = $"Línea {Encoding.UTF8.GetString(text.AsSpan(0, (int)start)).Count(ch => ch == '\n') + 1}";
            field.IsReadOnly = !directPreviewEditing || fileOperation || pane.WordReadMode;
            field.IsSpellCheckEnabled = true;
            field.Language = pane.WordLanguage;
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
                        .SelectMany(sheet => (sheet.Child as Grid)?.Children.OfType<StackPanel>().SelectMany(body => body.Children.OfType<Grid>()) ?? [])
                        .SelectMany(grid => grid.Children.OfType<TextBox>())
                        .FirstOrDefault(candidate => candidate.Tag is WordRange begin && begin.Start == caret);
                    afterBreak?.Focus(FocusState.Programmatic);
                }
            }

            field.Tag = range;
            (string Formatted, string Original, int Caret)? autoFormatUndo = null;
            var projecting = false;
            field.GotFocus += (_, _) =>
            {
                if (formatted is not null)
                {
                    formatted.Visibility = Visibility.Collapsed;
                    field.Opacity = 1;
                }
                finishPreviewEdit?.Invoke(true);
                previewEditingPane = textFocus = pane;
                RefreshSharedRibbon();
                wordEditField = field;
                wordInsertPageBreak = BreakPage;
                field.IsReadOnly = pane.WordReadMode || !CanStartPreviewEdit();
                ClearWordSelection(pane);
                TrackSelection(link: false);
                LinkSourceSelection(range.Start, range.End);
            };
            field.SelectionChanged += (_, _) => TrackSelection(link: true);
            field.TextChanged += (_, _) =>
            {
                if (projecting) return;
                var displayed = field.Text;
                var caret = field.SelectionStart;
                var value = WithLf(displayed);
                var typed = value.Length == previous.Length + 1 && caret > 0 && caret <= displayed.Length &&
                    WithLf(displayed.Remove(caret - 1, 1)) == previous;
                autoFormatUndo = null;
                if (typed && displayed[caret - 1] == '@' && !field.IsReadOnly)
                {
                    Project(displayed.Remove(caret - 1, 1), caret - 1);
                    TrackSelection(link: false);
                    OpenQuickCitation(field);
                    return;
                }
                if (typed && pane.WordAutoFormat && WordAutoFormatEngine.AtCaret(displayed, caret) is { } edit && !field.IsReadOnly)
                {
                    var formatted = displayed.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Replacement);
                    if (Publish(WithLf(formatted)))
                    {
                        autoFormatUndo = (formatted, displayed, caret);
                        Project(formatted, edit.Start + edit.Replacement.Length);
                    }
                }
                else if (value != previous && !Publish(value))
                {
                    Project(previous, Math.Min(caret, previous.Length));
                }
                TrackSelection(link: false);

                void Project(string text, int position)
                {
                    projecting = true;
                    field.Text = text;
                    field.Select(position, 0);
                    projecting = false;
                }
            };
            field.Paste += (_, args) => PasteWorkspaceImage(pane, args, SelectionStart());
            field.PreviewKeyDown += (_, args) =>
            {
                var control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (args.Key == VirtualKey.Z && control && autoFormatUndo is { } undo && field.Text == undo.Formatted)
                {
                    args.Handled = true;
                    autoFormatUndo = null;
                    if (Publish(WithLf(undo.Original)))
                    {
                        projecting = true;
                        field.Text = undo.Original;
                        field.Select(undo.Caret, 0);
                        projecting = false;
                    }
                }
                else if (args.Key == VirtualKey.Enter && control)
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
                if (formatted is not null && WithLf(field.Text) == Encoding.UTF8.GetString(text.AsSpan((int)start, (int)(end - start))))
                {
                    formatted.Visibility = Visibility.Visible;
                    field.Opacity = 0;
                }
            };
            current.Children.Add(host);

            void MenuAction(string name, string glyph, Action action, bool enabled)
            {
                var item = new MenuFlyoutItem { Text = name, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }
        }
    }

    private ContentControl WordPageBand(DocumentPane pane, WordPageOptions options, bool footer, int page)
    {
        var title = footer ? "Pie de página" : "Encabezado";
        var value = footer ? options.Footer : options.Header;
        var number = footer && options.NumberPages ? page.ToString(System.Globalization.CultureInfo.CurrentCulture) : "";
        var displayed = string.Join("   ", new[] { value, number }.Where(text => text.Length > 0));
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var button = new Button
        {
            Content = displayed.Length == 0 ? title : displayed, FontSize = 11, Foreground = paperMuted,
            HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4, 0, 4, 0), MinHeight = 20,
            Background = transparent, BorderThickness = new Thickness(0), Opacity = displayed.Length == 0 ? .52 : 1,
            IsEnabled = !pane.WordReadMode,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Editar {title.ToLowerInvariant()}");
        button.Click += (_, _) =>
        {
            if (!CanStartPreviewEdit()) return;
            finishPreviewEdit?.Invoke(true);
            var current = document.ReadWordPageOptions();
            var original = footer ? current.Footer : current.Header;
            var editor = PreviewTextField(original, 11, title);
            editor.MaxLength = 240;
            editor.AcceptsReturn = false;
            host.Content = editor;
            StartPreviewEdit(pane, editor, original, () => host.Content = button, text =>
            {
                var options = document.ReadWordPageOptions();
                document.UpdateWordPageOptions(WordRevision(), footer ? options with { Footer = text } : options with { Header = text });
                return document.Render(640).Text;
            }, original.Length);
        };
        host.Content = button;
        return host;
    }

    private static double WordPageWidth(DocumentPane pane) =>
        pane.WordScroll.ActualWidth <= 0 ? 760 : Math.Clamp(pane.WordScroll.ActualWidth - 38, 360, 760);

    private static double WordPaperWidthPoints(DocumentPane pane) =>
        pane.WordLandscape ? (pane.WordLetter ? 792 : 841.89) : (pane.WordLetter ? 612 : 595.28);

    private static double WordMarginDip(DocumentPane pane) =>
        pane.WordMargin * WordPageWidth(pane) / WordPaperWidthPoints(pane);

    private static double WordPageRatio(DocumentPane pane) =>
        pane.WordLandscape ? (pane.WordLetter ? 8.5 / 11 : 210d / 297) : (pane.WordLetter ? 11 / 8.5 : 297d / 210);

    private void ResizeWordDocument(DocumentPane pane)
    {
        if (pane.View != DocumentView.Word || pane.WordScroll.ActualWidth <= 0 || externalLatex || showExample ||
            pane.WordPages.Children.OfType<Border>().FirstOrDefault() is not { } sheet ||
            Math.Abs(sheet.Width - WordPageWidth(pane)) < .5) return;
        pane.WordStoryRevision = null;
        RenderWordDocument(pane);
    }

}
