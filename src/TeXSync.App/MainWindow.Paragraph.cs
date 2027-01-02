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
        Pages.SetUpParagraph = OpenParagraphDialog;
        ParagraphLauncher.Click += (_, _) => OpenParagraphDialog();
        LayoutParagraphLauncher.Click += (_, _) => OpenParagraphDialog();
        BulletsButton.Click += (_, _) => Act(() => Pages.ToggleList(numbered: false));
        NumberingButton.Click += (_, _) => Act(() => Pages.ToggleList(numbered: true));
        BulletsMenuButton.Flyout = Gallery(menu =>
        {
            menu.Title("Viñetas");
            menu.Tiles(4, Editing.BulletLibrary.Select(b => new Choice("Viñeta " + b, Sketches.List([b]), () => Pages.SetListFormat(NumberFormat.Bullet, b))), named: false);
        });
        NumberingMenuButton.Flyout = Gallery(menu =>
        {
            menu.Title("Numeración");
            menu.Tiles(4, Editing.NumberingLibrary.Select(n =>
            {
                string[] marks = [.. Enumerable.Range(1, 3).Select(k => n.Text.Replace("%1", ListCounter.Format(n.Format, k), StringComparison.Ordinal))];
                return new Choice(string.Join("  ", marks), Sketches.List(marks), () => Pages.SetListFormat(n.Format, n.Text));
            }), named: false);
        });

        IncreaseIndentButton.Click += (_, _) => Act(() => Pages.StepIndent(1));
        DecreaseIndentButton.Click += (_, _) => Act(() => Pages.StepIndent(-1));
        SpecialIndentButton.Flyout = Gallery(FillSpecialIndentMenu);

        LineSpacingButton.Flyout = Gallery(FillLineSpacingMenu);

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
    private void FillSpecialIndentMenu(Gallery menu)
    {
        if (Pages.CurrentParagraphStyle is not { } style)
        {
            return;
        }

        foreach (var (title, sign, keys) in new[] { ("Ninguna", 0, (KeyGesture?)null), ("Primera línea", 1, null), ("Francesa", -1, new KeyGesture(Key.T, KeyModifiers.Control)) })
        {
            var chosen = Math.Abs(style.FirstLineIndent) < 0.005 ? sign == 0 : Math.Sign(style.FirstLineIndent) == sign;
            var size = chosen && sign != 0 ? Math.Abs(style.FirstLineIndent) : SpecialIndent;
            menu.Rows([new Choice(title, Sketches.SpecialIndent(sign), () => Pages.FormatParagraphs((own, format) => format.WithIndents(own, first: sign * size)))
            {
                Detail = sign switch { 0 => "Todas las líneas empiezan igual", 1 => $"Solo la primera entra {Cm(size / 72)}", _ => $"Entran {Cm(size / 72)} todas menos la primera, como en una bibliografía" },
                Chosen = chosen,
                Keys = keys,
            }]);
        }

        menu.Rule();
        menu.Command("\uf1e4", "Opciones de sangría...", OpenParagraphDialog);
    }

    /// <summary>Opciones de interlineado, con la actual marcada, y agregar o quitar espacio antes y después.</summary>
    private void FillLineSpacingMenu(Gallery menu)
    {
        if (Pages.CurrentParagraphStyle is not { } style)
        {
            return;
        }

        menu.Title("Entre líneas");
        menu.Tiles(3, LineSpacings.Select(spacing => new Choice(spacing.ToString("0.0#", System.Globalization.CultureInfo.CurrentCulture), Sketches.LineSpacing(spacing),
            () => Pages.FormatParagraphs((_, format) => format with { LineSpacing = spacing, ExactLineHeight = null, MinimumLineHeight = null }))
        {
            Chosen = style.ExactLineHeight is null && style.MinimumLineHeight is null && Math.Abs(style.LineSpacing - spacing) < 0.01,
        }));
        var before = style.SpaceBefore > 0;
        var after = style.SpaceAfter > 0;
        menu.Title("Entre párrafos");
        menu.Rows(
        [
            new Choice("Espacio antes", Sketches.ParagraphSpace(before: true), () => Pages.FormatParagraphs((_, format) => format with { SpaceBefore = before ? 0 : AddedSpace })) { Chosen = before, Detail = before ? "Lo tiene; tócalo para quitarlo" : "Lo separa del párrafo de arriba" },
            new Choice("Espacio después", Sketches.ParagraphSpace(before: false), () => Pages.FormatParagraphs((_, format) => format with { SpaceAfter = after ? 0 : AddedSpace })) { Chosen = after, Detail = after ? "Lo tiene; tócalo para quitarlo" : "Lo separa del párrafo de abajo" },
        ]);
        menu.Rule();
        menu.Command("\uf1e4", "Opciones de interlineado...", OpenParagraphDialog);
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
