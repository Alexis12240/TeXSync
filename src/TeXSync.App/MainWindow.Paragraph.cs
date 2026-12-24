using Avalonia.Controls;
using Avalonia.Input;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Sangría y espaciado del párrafo: Aumentar y Disminuir sangría y el menú de interlineado de Inicio, y el
/// grupo Párrafo de Disposición, como en Word.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Sangría especial que ofrece el menú: la de Word (1,27 cm).</summary>
    private const double SpecialIndent = 36;

    /// <summary>Espacio que añade "Agregar espacio antes/después del párrafo".</summary>
    private const double AddedSpace = 12;

    private const double PointsPerCm = 72 / 2.54;

    private static readonly double[] LineSpacings = [1, 1.15, 1.5, 2, 2.5, 3];

    private void BuildParagraphControls()
    {
        ParagraphLauncher.Click += (_, _) => OpenParagraphDialog();
        LayoutParagraphLauncher.Click += (_, _) => OpenParagraphDialog();
        BulletsButton.Click += (_, _) => Act(() => Pages.ToggleList(numbered: false));
        NumberingButton.Click += (_, _) => Act(() => Pages.ToggleList(numbered: true));
        var bullets = new MenuFlyout();
        foreach (var bullet in Editing.BulletLibrary)
        {
            var item = new MenuItem { Header = bullet, FontSize = 16 };
            item.Click += (_, _) => Act(() => Pages.SetListFormat(NumberFormat.Bullet, bullet));
            bullets.Items.Add(item);
        }

        BulletsMenuButton.Flyout = bullets;
        var numbers = new MenuFlyout();
        foreach (var (format, text) in Editing.NumberingLibrary)
        {
            var sample = string.Join("   ", Enumerable.Range(1, 3).Select(n => text.Replace("%1", ListCounter.Format(format, n), StringComparison.Ordinal)));
            var item = new MenuItem { Header = sample };
            item.Click += (_, _) => Act(() => Pages.SetListFormat(format, text));
            numbers.Items.Add(item);
        }

        NumberingMenuButton.Flyout = numbers;

        IncreaseIndentButton.Click += (_, _) => Act(() => Pages.StepIndent(1));
        DecreaseIndentButton.Click += (_, _) => Act(() => Pages.StepIndent(-1));
        SpecialIndentButton.Flyout = new LiveMenu { Fill = FillSpecialIndentMenu, Placement = PlacementMode.BottomEdgeAlignedLeft };

        var menu = new LiveMenu { Fill = FillLineSpacingMenu, Placement = PlacementMode.BottomEdgeAlignedLeft };
        LineSpacingButton.Flyout = menu;

        IndentLeftBox.ValueChanged += (_, e) => ApplyParagraphBox(e.NewValue, (style, format, value) => format.WithIndents(style, left: value * PointsPerCm));
        IndentRightBox.ValueChanged += (_, e) => ApplyParagraphBox(e.NewValue, (_, format, value) => format with { RightIndent = value * PointsPerCm });
        SpaceBeforeBox.ValueChanged += (_, e) => ApplyParagraphBox(e.NewValue, (_, format, value) => format with { SpaceBefore = value });
        SpaceAfterBox.ValueChanged += (_, e) => ApplyParagraphBox(e.NewValue, (_, format, value) => format with { SpaceAfter = value });
    }

    /// <summary>Abre el cuadro Párrafo con el formato del párrafo del cursor y aplica lo que se cambió en él.</summary>
    private async void OpenParagraphDialog()
    {
        if (Pages.CurrentParagraphStyle is not { } style)
        {
            return;
        }

        var result = await new ParagraphDialog(style, Pages.SelectedParagraphStyles, Pages.CurrentAlignment ?? style.Alignment).ShowDialog<ParagraphDialog.Result?>(this);
        if (result is not null)
        {
            Act(() => Pages.FormatParagraphs(result.Change, result.Alignment));
        }
    }

    /// <summary>Sangría especial: ninguna, de primera línea o francesa, con la del párrafo marcada y su medida si no es la de siempre.</summary>
    private void FillSpecialIndentMenu(List<Control> items)
    {
        if (Pages.CurrentParagraphStyle is not { } style)
        {
            return;
        }

        foreach (var (title, sign, keys) in new[] { ("Ninguna", 0, (KeyGesture?)null), ("Primera línea", 1, null), ("Francesa", -1, new KeyGesture(Key.T, KeyModifiers.Control)) })
        {
            var chosen = Math.Abs(style.FirstLineIndent) < 0.005 ? sign == 0 : Math.Sign(style.FirstLineIndent) == sign;
            var size = chosen && sign != 0 ? Math.Abs(style.FirstLineIndent) : SpecialIndent;
            var item = new MenuItem
            {
                Header = sign == 0 ? title : $"{title} ({Cm(size / 72)})",
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = chosen,
                InputGesture = keys,
            };
            item.Click += (_, _) => Act(() => Pages.FormatParagraphs((own, format) => format.WithIndents(own, first: sign * size)));
            items.Add(item);
        }

        items.Add(new Separator());
        var options = new MenuItem { Header = "Opciones de sangría..." };
        options.Click += (_, _) => OpenParagraphDialog();
        items.Add(options);
    }

    /// <summary>Opciones de interlineado, con la actual marcada, y agregar o quitar espacio antes y después.</summary>
    private void FillLineSpacingMenu(List<Control> items)
    {
        if (Pages.CurrentParagraphStyle is not { } style)
        {
            return;
        }

        foreach (var spacing in LineSpacings)
        {
            var item = new MenuItem
            {
                Header = spacing.ToString("0.0#", System.Globalization.CultureInfo.CurrentCulture),
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = style.ExactLineHeight is null && style.MinimumLineHeight is null && Math.Abs(style.LineSpacing - spacing) < 0.01,
            };
            item.Click += (_, _) => Act(() => Pages.FormatParagraphs((_, format) => format with { LineSpacing = spacing, ExactLineHeight = null, MinimumLineHeight = null }));
            items.Add(item);
        }

        items.Add(new Separator());
        var options = new MenuItem { Header = "Opciones de interlineado..." };
        options.Click += (_, _) => OpenParagraphDialog();
        items.Add(options);
        items.Add(new Separator());
        var before = style.SpaceBefore > 0;
        var after = style.SpaceAfter > 0;
        items.Add(SpaceItem(before ? "Quitar espacio antes del párrafo" : "Agregar espacio antes del párrafo",
            format => format with { SpaceBefore = before ? 0 : AddedSpace }));
        items.Add(SpaceItem(after ? "Quitar espacio después del párrafo" : "Agregar espacio después del párrafo",
            format => format with { SpaceAfter = after ? 0 : AddedSpace }));
    }

    private MenuItem SpaceItem(string title, Func<ParagraphFormat, ParagraphFormat> change)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) => Act(() => Pages.FormatParagraphs((_, format) => change(format)));
        return item;
    }

    private void ApplyParagraphBox(decimal? value, Func<ParagraphStyle, ParagraphFormat, double, ParagraphFormat> change)
    {
        if (!_syncing && value is { } number)
        {
            Pages.FormatParagraphs((style, format) => change(style, format, (double)number));
        }
    }

    /// <summary>Pone el grupo Párrafo de Disposición al día con el párrafo del cursor.</summary>
    private void SyncParagraphControls(ParagraphStyle? style)
    {
        foreach (var control in new Control[] { ParagraphLauncher, LayoutParagraphLauncher, BulletsButton, NumberingButton, BulletsMenuButton, NumberingMenuButton, IncreaseIndentButton, DecreaseIndentButton, LineSpacingButton, SpecialIndentButton, IndentLeftBox, IndentRightBox, SpaceBeforeBox, SpaceAfterBox })
        {
            control.IsEnabled = style is not null;
        }

        if (style is null)
        {
            return;
        }

        IndentLeftBox.Value = (decimal)Math.Round(style.TextLeft / PointsPerCm, 2);
        IndentRightBox.Value = (decimal)Math.Round(style.RightIndent / PointsPerCm, 2);
        SpaceBeforeBox.Value = (decimal)Math.Round(style.SpaceBefore, 1);
        SpaceAfterBox.Value = (decimal)Math.Round(style.SpaceAfter, 1);
        var list = Pages.CurrentList;
        BulletsButton.IsChecked = list == false;
        NumberingButton.IsChecked = list == true;
        DecreaseIndentButton.IsEnabled = style.LeftIndent > 0 || list is not null;
    }
}
