using System.Numerics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TeXSync.Interop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private void PasteWorkspaceImage(DocumentPane pane, TextControlPasteEventArgs args, uint? position = null)
    {
        if (showExample || fileOperation || latexDraft is not null)
        {
            return;
        }
        try
        {
            var clipboard = Clipboard.GetContent();
            if (!clipboard.Contains(StandardDataFormats.Bitmap))
            {
                return;
            }
            args.Handled = true;
            _ = PasteImageAsync(clipboard, position ?? (uint)Encoding.UTF8.GetByteCount(WithLf(pane.Editor.Text[..pane.Editor.SelectionStart])));
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            FileStatus.Text = "No se pudo leer la imagen del portapapeles.";
        }
    }

    private Task PasteImageAsync(DataPackageView clipboard, uint position) => RunFileOperation(async () =>
    {
        const int maximumBytes = 8 * 1024 * 1024;
        var reference = await clipboard.GetBitmapAsync();
        using var input = await reference.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(input);
        if (decoder.PixelWidth > 8192 || decoder.PixelHeight > 8192 ||
            (ulong)decoder.PixelWidth * decoder.PixelHeight > 32_000_000)
        {
            FileStatus.Text = "La imagen del portapapeles es demasiado grande.";
            return;
        }
        using var encoded = new InMemoryRandomAccessStream();
        IRandomAccessStream image = input;
        if (decoder.DecoderInformation.CodecId != BitmapDecoder.PngDecoderId || input.Size > maximumBytes)
        {
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, encoded);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            image = encoded;
        }
        if (image.Size > maximumBytes)
        {
            FileStatus.Text = "La imagen PNG supera el límite de 8 MB.";
            return;
        }
        using var reader = new DataReader(image.GetInputStreamAt(0));
        var bytes = new byte[(int)image.Size];
        if (await reader.LoadAsync((uint)bytes.Length) != bytes.Length) return;
        reader.ReadBytes(bytes);
        byte? width = null;
        if (previewInsertPoint?.Pane is { View: DocumentView.Word } word)
        {
            var pageWidth = Math.Max(1, WordPaperWidthPoints(word) - word.WordMargin * 2);
            var dpi = decoder.DpiX is >= 36 and <= 1200 ? decoder.DpiX : 96;
            width = (byte)Math.Clamp(Math.Round(decoder.PixelWidth * 72 / dpi / pageWidth * 100), 5, 100);
        }
        document.InsertClipboardFigure(position, bytes, width);
        await AcademicChanged("Imagen pegada en el proyecto.");
        await RevealInsertedFigure();
        await SaveProjectAssets();
    });

    private void ShowPageMenu(DocumentPane pane, RightTappedRoutedEventArgs args)
    {
        if (showExample || fileOperation || latexDraft is not null || pane.View != DocumentView.Pdf ||
            !IsCurrentPdfPreview(pane) ||
            pane.LastPage is not { } page || !Matrix3x2.Invert(pane.PdfTransform, out var inverse))
        {
            return;
        }

        var point = args.GetPosition(pane.PdfCanvas);
        var location = Vector2.Transform(new Vector2((float)point.X, (float)point.Y), inverse);
        if (!IsWithinPage(page, location))
        {
            return;
        }

        var menu = new MenuFlyout();
        foreach (var figure in page.Figures)
        {
            if (location.X < figure.X || location.X > figure.X + figure.Width ||
                location.Y < figure.Y || location.Y > figure.Y + figure.Height)
            {
                continue;
            }
            var above = page.Rows.LastOrDefault(row => row.Baseline > 0 && row.Baseline < figure.Y);
            var below = page.Rows.FirstOrDefault(row => row.Baseline > figure.Y + figure.Height + page.FontSize);
            var move = new MenuFlyoutSubItem { Text = "Mover en el documento", Icon = new FontIcon { Glyph = "\uE7C2" } };
            AddMenuAction(move.Items, "Antes del párrafo anterior", async () =>
            {
                document.MoveFigure(page, figure.Asset, page.Width / 2, above.Baseline - page.FontSize);
                await AcademicChanged("Figura reubicada.", reuseThumbnails: true);
                await SaveProjectAssets();
            }, above.Baseline > 0);
            AddMenuAction(move.Items, "Después del párrafo siguiente", async () =>
            {
                document.MoveFigure(page, figure.Asset, page.Width / 2, Math.Min(page.Height, below.Baseline + page.FontSize));
                await AcademicChanged("Figura reubicada.", reuseThumbnails: true);
                await SaveProjectAssets();
            }, below.Baseline > 0);
            move.IsEnabled = above.Baseline > 0 || below.Baseline > 0;
            menu.Items.Add(move);
            var align = new MenuFlyoutSubItem { Text = "Alinear en la hoja", Icon = new FontIcon { Glyph = "\uE8E4" } };
            foreach (var (label, position) in new[] { ("Izquierda", FigurePosition.Left),
                ("Centro", FigurePosition.Center), ("Derecha", FigurePosition.Right) })
            {
                AddMenuAction(align.Items, label, async () =>
                {
                    document.SetFigureAlignment(page.Revision, figure.Asset, position);
                    await AcademicChanged("Alineación de imagen aplicada.", reuseThumbnails: true);
                    LinkSourceSelection(asset: figure.Asset);
                    await SaveProjectAssets();
                });
            }
            menu.Items.Add(align);
            AddMenuAction(menu.Items, "Recortar imagen…", () => CropImage(page.Revision, figure.Asset));
            menu.Items.Add(new MenuFlyoutSeparator());
            var code = new MenuFlyoutItem { Text = "Ir al código de la imagen", Icon = new FontIcon { Glyph = "\uE943" } };
            code.Click += (_, _) => LinkSourceSelection(asset: figure.Asset);
            menu.Items.Add(code);
            break;
        }

        if (menu.Items.Count == 0)
        {
            var paste = new MenuFlyoutItem { Text = "Pegar imagen desde el portapapeles" };
            DataPackageView clipboard;
            try
            {
                clipboard = Clipboard.GetContent();
                paste.IsEnabled = clipboard.Contains(StandardDataFormats.Bitmap);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return;
            }
            paste.Click += (_, _) =>
            {
                try
                {
                    var row = document.HitTestPdf(page, PageMargin + 0.5f, location.Y);
                    var position = row?.End ?? (uint)Encoding.UTF8.GetByteCount(document.Render(page.Width).Text);
                    _ = PasteImageAsync(clipboard, position);
                }
                catch (InvalidOperationException error)
                {
                    FileStatus.Text = error.Message;
                }
            };
            menu.Items.Add(paste);
        }
        args.Handled = true;
        menu.ShowAt(pane.PdfCanvas, point);
    }

    private void AddMenuAction(IList<MenuFlyoutItemBase> items, string label, Func<Task> action, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = label, IsEnabled = enabled };
        item.Click += (_, _) => _ = RunFileOperation(action);
        items.Add(item);
    }

    private async Task CropImage(ulong revision, uint asset)
    {
        string[] labels = ["Izquierda (%)", "Arriba (%)", "Derecha (%)", "Abajo (%)"];
        var fields = labels.Select(label => new NumberBox
        {
            Header = label, Value = 0, Minimum = 0, Maximum = 95, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        }).ToArray();
        var form = new StackPanel { Spacing = 8 };
        foreach (var field in fields)
        {
            form.Children.Add(field);
        }
        if (!await ConfirmInsert("Recortar imagen", form))
        {
            return;
        }
        var insets = fields.Select(field => double.IsFinite(field.Value) ? (uint)field.Value : 0).ToArray();
        if (insets.All(value => value == 0))
        {
            return;
        }
        await Task.Run(() => document.CropFigure(revision, asset, insets[0], insets[1], insets[2], insets[3]));
        await AcademicChanged("Imagen recortada.");
        await SaveProjectAssets();
    }
}
