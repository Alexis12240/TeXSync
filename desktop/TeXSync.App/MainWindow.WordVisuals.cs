// SPDX-License-Identifier: Apache-2.0
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using TeXSync.App.Controls;
using TeXSync.App.Views;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private FrameworkElement CreateWordFigure(DocumentPane pane, int asset, AcademicElement.Figure figure, int groupSize = 1, Canvas? page = null)
    {
        var visual = new WordCanvasController(figure, Math.Max(40, (WordPageWidth(pane) - 2 * WordMarginDip(pane)) / groupSize)) { Asset = asset };
        pane.WordVisuals.Add(visual);
        visual.Present(pane.WordVisualSelection.Contains(asset), pane.WordCropMode);
        visual.SelectRequested += extend =>
        {
            if (pane.WordReadMode || fileOperation) return;
            finishPreviewEdit?.Invoke(true);
            if (!extend) pane.WordVisualSelection.Clear();
            if (!pane.WordVisualSelection.Add(asset) && extend) pane.WordVisualSelection.Remove(asset);
            pane.WordSelectedTable = null;
            textFocus = pane;
            RefreshSharedRibbon();
            PresentWordVisuals(pane, activate: true);
            LinkSourceSelection(asset: (uint)asset);
        };
        visual.LoadFailed += error => FileStatus.Text = error;
        visual.CropCommitted += crop => RunWordChange(() => document.SetFigureCrop(WordRevision(), (uint)asset, crop), "Recorte aplicado.");
        visual.WidthCommitted += width => RunWordChange(() => document.UpdateFigurePlacement(WordRevision(),
            (uint)asset, visual: figure.Visual with { WidthPercent = width }), "Ancho actualizado.");
        visual.MoveCommitted += (x, y) =>
        {
            if (page is null) return;
            var scale = WordPaperWidthPoints(pane) / WordPageWidth(pane);
            var origin = visual.TransformToVisual(page).TransformPoint(new Windows.Foundation.Point(0, 0));
            var next = figure.Visual with
            {
                Wrap = figure.Visual.Wrap == WordFigureWrap.BehindText ? WordFigureWrap.BehindText : WordFigureWrap.InFrontOfText,
                X = (short)Math.Clamp(Math.Round((origin.X + x) * scale), -1200, 1200),
                Y = (short)Math.Clamp(Math.Round((origin.Y + y) * scale), -1200, 1200),
            };
            RunWordChange(() => document.UpdateFigurePlacement(WordRevision(), (uint)asset, visual: next), "Posición actualizada.");
        };
        visual.ContextFlyout = new MenuFlyout
        {
            Items =
            {
                FigureMenuItem("Recortar en lienzo", () =>
                {
                    pane.WordVisualSelection.Clear();
                    pane.WordVisualSelection.Add(asset);
                    pane.WordCropMode = !pane.WordCropMode;
                    PresentWordVisuals(pane, activate: true);
                }),
                FigureMenuItem("Mostrar en LaTeX", () => RevealLinkedSource(pane, asset: (uint)asset)),
            },
        };
        var body = new StackPanel { Spacing = 3, Children = { visual } };
        if (figure.Visual.Caption)
        {
            var caption = Label(figure.Caption, 11, paperMuted);
            caption.TextAlignment = TextAlignment.Center;
            body.Children.Add(caption);
        }
        return body;
    }

    private static MenuFlyoutItem FigureMenuItem(string title, Action action)
    {
        var item = new MenuFlyoutItem { Text = title };
        item.Click += (_, _) => action();
        return item;
    }

    private void ClearWordSelection(DocumentPane pane)
    {
        if (pane.WordVisualSelection.Count == 0 && pane.WordSelectedTable is null) return;
        pane.WordVisualSelection.Clear();
        pane.WordSelectedTable = null;
        pane.WordCropMode = false;
        PresentWordVisuals(pane);
    }

    private void SelectWordTable(DocumentPane pane, int asset)
    {
        pane.WordVisualSelection.Clear();
        pane.WordSelectedTable = asset;
        textFocus = pane;
        RefreshSharedRibbon();
        pane.WordSelectedCell = default;
        pane.WordCropMode = false;
        PresentWordVisuals(pane, activate: true);
    }

    private void PresentWordVisuals(DocumentPane pane, bool activate = false)
    {
        foreach (var surface in pane.WordVisuals)
            surface.Present(pane.WordVisualSelection.Contains(surface.Asset), pane.WordCropMode);
        var tab = pane.WordSelectedTable.HasValue ? WordRibbonTab.Table : SelectedFigure(pane) is { } selected
            ? selected.Figure.Visual.Shape == WordVisualShape.None ? WordRibbonTab.Picture : WordRibbonTab.Shape
            : (WordRibbonTab?)null;
        pane.WordToolbar.SetContext(tab, activate);
    }

    private (int Asset, AcademicElement.Figure Figure)? SelectedFigure(DocumentPane pane)
    {
        foreach (var index in pane.WordVisualSelection.Order())
            if ((uint)index < academicElements.Count && academicElements[index] is AcademicElement.Figure figure)
                return (index, figure);
        return null;
    }

    private void UpdateSelectedFigure(DocumentPane pane, Action<ulong, uint, AcademicElement.Figure> mutate)
    {
        if (SelectedFigure(pane) is not { } selected) return;
        RunWordChange(() => mutate(WordRevision(), (uint)selected.Asset, selected.Figure), "Figura actualizada.");
    }

    private void UpdateVisual(DocumentPane pane, Func<WordFigureVisual, WordFigureVisual> mutate) =>
        UpdateSelectedFigure(pane, (revision, asset, figure) => document.UpdateFigurePlacement(revision, asset, visual: mutate(figure.Visual)));

    private void ToggleSelectedCaption(DocumentPane pane) =>
        UpdateSelectedFigure(pane, (revision, asset, figure) => document.ToggleFigureCaption(revision, asset, !figure.Visual.Caption));

    private Button WrapPicker(DocumentPane pane) => Choices("Ajustar texto",
        ("En línea", () => WrapSelectedFigure(pane, WordFigureWrap.Inline)), ("Cuadrado", () => WrapSelectedFigure(pane, WordFigureWrap.Square)),
        ("Estrecho", () => WrapSelectedFigure(pane, WordFigureWrap.Tight)), ("Arriba y abajo", () => WrapSelectedFigure(pane, WordFigureWrap.TopAndBottom)),
        ("Detrás del texto", () => WrapSelectedFigure(pane, WordFigureWrap.BehindText)), ("Delante del texto", () => WrapSelectedFigure(pane, WordFigureWrap.InFrontOfText)));

    private void WrapSelectedFigure(DocumentPane pane, WordFigureWrap wrap) =>
        UpdateVisual(pane, visual => visual with { Wrap = wrap });

    private Button AlignPicker(DocumentPane pane) => Choices("Alinear",
        ("Izquierda", () => AlignSelectedFigure(pane, FigurePosition.Left)),
        ("Centrar", () => AlignSelectedFigure(pane, FigurePosition.Center)),
        ("Derecha", () => AlignSelectedFigure(pane, FigurePosition.Right)));

    private void AlignSelectedFigure(DocumentPane pane, FigurePosition alignment) =>
        UpdateSelectedFigure(pane, (revision, asset, _) => document.UpdateFigurePlacement(revision, asset, alignment: alignment));

    private Button GroupPicker(DocumentPane pane) => Choices("Agrupar",
        ("Subfiguras", () => ChangeGroup(pane, WordGroupStyle.Subfigure)),
        ("Minipáginas", () => ChangeGroup(pane, WordGroupStyle.Minipage)),
        ("Superponer", () => ChangeGroup(pane, WordGroupStyle.Overlay)),
        ("Desagrupar", () => ChangeGroup(pane, null)));

    private void ChangeGroup(DocumentPane pane, WordGroupStyle? style)
    {
        var assets = pane.WordVisualSelection.Select(i => (uint)i).ToArray();
        if (assets.Length == 0 || style.HasValue && assets.Length < 2)
        {
            FileStatus.Text = "Selecciona varias imágenes o formas con Ctrl + clic.";
            return;
        }
        RunWordChange(() => document.GroupVisualNodes(WordRevision(), assets, style),
            style.HasValue ? "Objetos agrupados." : "Objetos desagrupados.");
    }

    private uint WordInsertPosition(DocumentPane pane) => previewInsertPoint is { } point && point.Pane == pane
        ? point.Position : (uint)Encoding.UTF8.GetByteCount(document.Render(640).Text);

    private void InsertShape(DocumentPane pane, WordVisualShape shape) =>
        RunWordChange(() => document.InsertWordShape(WordRevision(), WordInsertPosition(pane), shape), "Forma insertada.");

    private DropDownButton TableGrid(DocumentPane pane)
    {
        var grid = new Grid { RowSpacing = 2, ColumnSpacing = 2 };
        var preview = new TextBlock { Text = "Tamaño de la tabla" };
        var pop = new Flyout { Content = new StackPanel { Spacing = 5, Children = { preview, grid } } };
        for (var i = 0; i < 8; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }
        for (var row = 1; row <= 8; row++)
            for (var column = 1; column <= 8; column++)
            {
                var size = (Rows: row, Columns: column);
                var label = $"{size.Columns} × {size.Rows}";
                var cell = new Button { Width = 21, Height = 21, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, label);
                cell.PointerEntered += (_, _) => preview.Text = label;
                cell.Click += (_, _) =>
                {
                    pop.Hide();
                    var rows = Enumerable.Range(0, size.Rows).Select(_ => (IReadOnlyList<string>)Enumerable.Repeat("", size.Columns).ToArray()).ToArray();
                    RunWordChange(() => document.SaveWordTable(WordRevision(), rows, position: WordInsertPosition(pane)), "Tabla insertada.");
                };
                Grid.SetRow(cell, row - 1);
                Grid.SetColumn(cell, column - 1);
                grid.Children.Add(cell);
            }
        return new DropDownButton { Content = "Tabla", Flyout = pop };
    }

    private void ChangeTable(DocumentPane pane, Action<List<List<string>>, (int Row, int Column)> change)
    {
        if (pane.WordSelectedTable is not int asset || (uint)asset >= academicElements.Count ||
            academicElements[asset] is not AcademicElement.Table table) return;
        var rows = table.Rows.Select(row => row.ToList()).ToList();
        change(rows, pane.WordSelectedCell);
        RunWordChange(() => document.SaveWordTable(WordRevision(), rows, asset: (uint)asset), "Tabla actualizada.");
    }

    private void RunWordChange(Action apply, string message)
    {
        if (externalLatex || fileOperation || showExample) return;
        _ = RunFileOperation(async () =>
        {
            finishPreviewEdit?.Invoke(true);
            apply();
            await AcademicChanged(message);
        });
    }
}
