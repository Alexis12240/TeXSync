using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// El panel Archivo: ocupa la ventana, con las órdenes a la izquierda y el documento, sus copias en otros formatos y los
/// recientes a la derecha. Cualquier orden vuelve antes al documento, donde se ve su resultado; Esc también.
/// </summary>
public sealed partial class MainWindow
{
    private void BuildFilePanel()
    {
        FileButton.Click += (_, _) => OpenFilePanel();
        BackButton.Click += (_, _) => CloseFilePanel();
        OpenButton.Click += (_, _) => FromFilePanel(() => OnOpen(null, new RoutedEventArgs()));
        SaveButton.Click += (_, _) => FromFilePanel(() => _ = SaveAsync());
        SaveAsButton.Click += (_, _) => FromFilePanel(() => _ = SaveAsAsync());
        PrintButton.Click += (_, _) => FromFilePanel(Print);
        ConvertKindButton.Click += (_, _) => FromFilePanel(ConvertKind);
        ExportPdfButton.Click += (_, _) => FromFilePanel(ExportPdf);
        ExportWordButton.Click += (_, _) => FromFilePanel(() => ExportCopy(DocumentFile.Word));
        ExportSlidesButton.Click += (_, _) => FromFilePanel(() => ExportCopy(DocumentFile.PowerPoint));
        ExportLatexButton.Click += (_, _) => FromFilePanel(() => ExportCopy(DocumentFile.Latex));
        ClearRecentButton.Click += (_, _) =>
        {
            WriteSetting(RecentFile, string.Empty);
            FillRecent();
            BackButton.Focus();
        };

        var create = new MenuFlyout { Placement = PlacementMode.RightEdgeAlignedTop };
        var document = Item("\ue89c", "Documento", null, () => FromFilePanel(New));
        document.InputGesture = new KeyGesture(Key.N, KeyModifiers.Control);
        create.Items.Add(Wire(document));
        create.Items.Add(Wire(Item("\ue41b", "Presentación", null, () => FromFilePanel(NewPresentation))));
        NewButton.Flyout = create;

        // Esc vuelve; un atajo de la ventana, como Ctrl+S, también, para que se vea lo que hizo.
        FilePanel.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseFilePanel();
                e.Handled = true;
            }
            else if (KeyBindings.Any(b => b.Gesture?.Matches(e) == true))
            {
                CloseFilePanel();
            }
        };
    }

    /// <summary>Abre el panel; con <paramref name="export"/>, con el foco ya en los formatos para exportar.</summary>
    internal async void OpenFilePanel(bool export = false)
    {
        ShowFileCard();
        FillRecent();
        Main.IsVisible = false;
        FilePanel.IsVisible = true;
        CaptionButtons.Classes.Add("onCard");
        FileScroll.Offset = default;
        FilePanel.Focus();
        if (Motion.Enabled)
        {
            await SlideIn.RunAsync(FilePanel);
        }

        // El marco del foco se dibuja donde está el botón al recibirlo: por eso, al terminar de entrar.
        if (FilePanel.IsFocused)
        {
            (export ? ExportWordButton : BackButton).Focus(NavigationMethod.Directional);
        }
    }

    internal void CloseFilePanel()
    {
        FilePanel.IsVisible = false;
        Main.IsVisible = true;
        CaptionButtons.Classes.Remove("onCard");
        Pages.Focus();
    }

    private void FromFilePanel(Action action)
    {
        CloseFilePanel();
        action();
    }

    private static readonly Animation SlideIn = new()
    {
        Duration = TimeSpan.FromMilliseconds(260),
        Easing = new CubicEaseOut(),
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 0d), new Setter(TranslateTransform.XProperty, -48d) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1d), new Setter(TranslateTransform.XProperty, 0d) } },
        },
    };

    /// <summary>El documento abierto: su formato, su carpeta y si lo que se ve está en el disco.</summary>
    private void ShowFileCard()
    {
        var format = DocumentFile.FormatOf(_name, Pages.Document);
        FileTitle.Text = Path.GetFileNameWithoutExtension(_name);
        FileNameText.Text = _name;
        SetSheet(FileSheet, FileSheetText, format);
        FileFolderText.Text = _path is null ? "Todavía no tiene archivo" : Path.GetDirectoryName(Path.GetFullPath(_path));
        FileStateText.Text = !_hasFile ? "Sin guardar"
            : _path is not null && !File.Exists(_path) ? "El archivo ya no está en esa carpeta"
            : Edited ? "Tiene cambios sin guardar"
            : _path is null ? "Guardado"
            : $"Guardado. Última modificación: {File.GetLastWriteTime(_path).ToString("d MMM yyyy, H:mm", CultureInfo.GetCultureInfo("es"))}";

        var article = Pages.Document?.Kind != DocumentKind.Presentation;
        ConvertKindLabel.Text = article ? "Convertir en presentación" : "Convertir en artículo";
        ConvertKindDetail.Text = article
            ? "Abre una copia con una diapositiva por sección"
            : "Abre una copia en texto seguido, con los títulos de las diapositivas como secciones";
        SaveButton.IsEnabled = SaveAsButton.IsEnabled = PrintButton.IsEnabled = ExportCards.IsEnabled = ConvertKindButton.IsEnabled = Pages.Document is not null;
    }

    private static void SetSheet(Avalonia.Controls.Border sheet, TextBlock label, string format)
    {
        (string Class, string Text) = format switch
        {
            DocumentFile.Latex => ("latex", "TEX"),
            DocumentFile.PowerPoint => ("slides", "PPT"),
            DocumentFile.Pdf => ("pdf", "PDF"),
            _ => ("word", "W"),
        };
        sheet.Classes.RemoveAll(["word", "latex", "slides", "pdf"]);
        sheet.Classes.Add(Class);
        label.Text = Text;
    }

    /// <summary>
    /// Escribe una copia en Word, PowerPoint o LaTeX. A diferencia de Guardar como, el documento abierto sigue siendo el
    /// mismo, con su archivo y sus cambios pendientes.
    /// </summary>
    private async void ExportCopy(string format)
    {
        if (Pages.Document is not { } document)
        {
            return;
        }

        var types = DocumentFile.SaveTypes(format, document);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar una copia",
            DefaultExtension = DocumentFile.ExtensionFor(format, document)[1..],
            SuggestedFileName = Path.GetFileNameWithoutExtension(_name) + (format == DocumentFile.FormatOf(_name, document) ? " (copia)" : string.Empty),
            FileTypeChoices = [types[0]],
        });
        if (file is null)
        {
            return;
        }

        var path = file.TryGetLocalPath();
        if (DocumentFile.IsTemplate(file.Name))
        {
            Status.Text = "No se exportó: TeXSync no cambia plantillas. Elige otro nombre.";
            return;
        }

        if (path is not null && _path is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase))
        {
            Status.Text = "No se exportó: ese es el archivo abierto. Para cambiarlo, usa Guardar (Ctrl+S).";
            return;
        }

        try
        {
            System.Collections.Immutable.ImmutableArray<string> warnings;
            if (path is not null)
            {
                warnings = DocumentFile.Save(document, path);
            }
            else
            {
                await using var stream = await file.OpenWriteAsync();
                warnings = DocumentFile.Save(document, stream, file.Name);
            }

            Status.Text = $"Exportado a {file.Name}" + (warnings.IsEmpty ? "." : $"   ·   Avisos: {string.Join("; ", warnings)}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo exportar: {FileErrors.Explain(exception, path)}";
        }
    }

    /// <summary>Los últimos documentos. Uno que ya no está se quita de la lista al pulsarlo.</summary>
    private void FillRecent()
    {
        RecentList.Children.Clear();
        var paths = RecentPaths();
        ClearRecentButton.IsVisible = paths.Count > 0;
        if (paths.Count == 0)
        {
            RecentList.Children.Add(new TextBlock { Classes = { "detail" }, Text = "Aquí aparecerán los documentos que abras o guardes.", Margin = new Thickness(10, 0) });
            return;
        }

        foreach (var path in paths)
        {
            var exists = File.Exists(path);
            var folder = exists ? Path.GetDirectoryName(path) : "Ya no está en " + Path.GetDirectoryName(path);
            var label = new TextBlock();
            var sheet = new Avalonia.Controls.Border { Classes = { "sheet" }, Child = label };
            SetSheet(sheet, label, DocumentFile.IsPdf(path) ? DocumentFile.Pdf : DocumentFile.FormatOf(path));
            var text = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = Path.GetFileName(path), FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Classes = { "detail" }, Text = folder, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
            Grid.SetColumn(text, 1);
            var row = new Button
            {
                Classes = { "row" },
                Opacity = exists ? 1 : 0.6,
                Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14, Children = { sheet, text } },
            };
            ToolTip.SetTip(row, path);
            AutomationProperties.SetName(row, $"{Path.GetFileName(path)}, {folder}");
            row.Click += (_, _) => FromFilePanel(() =>
            {
                if (File.Exists(path))
                {
                    OpenFile(path);
                }
                else
                {
                    Forget(path);
                    Status.Text = $"Ya no existe: {path}. Se quitó de los recientes.";
                }
            });
            RecentList.Children.Add(row);
        }
    }
}
