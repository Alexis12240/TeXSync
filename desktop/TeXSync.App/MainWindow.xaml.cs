using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow : Window
{
    private DocumentSession document = new();
    private DocumentPane[] panes = [];
    private DocumentPane? activeEditor;
    private bool closed;
    private bool fileOperation;
    private bool updatingEditors;
    private bool showExample = true;
    private int academicCount;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.SetIcon(AppContext.BaseDirectory + "Assets\\TeXSync.ico");
        panes = [LeftPane, RightPane];
        WirePane(LeftPane, "Izquierda:", isLeft: true);
        WirePane(RightPane, "Derecha:", isLeft: false);
        SetExample();
        Closed += OnClosed;
    }

    private void WirePane(DocumentPane pane, string side, bool isLeft)
    {
        pane.SideLabel.Text = side;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pane.ViewSelector, $"Modo del panel {(isLeft ? "izquierdo" : "derecho")}");
        pane.ViewSelector.SelectionChanged += (_, _) =>
        {
            if (!updatingViews)
            {
                RefreshPane(pane);
                UpdateFooter();
            }
        };
        pane.InsertSection.Click += OnInsertSection;
        pane.InsertFigure.Click += OnInsertFigure;
        pane.InsertEquation.Click += OnInsertEquation;
        pane.InsertCitation.Click += OnInsertCitation;
        pane.SwapButton.Click += OnSwapPanes;
        pane.Editor.GotFocus += (_, _) => activeEditor = pane;
        pane.Editor.TextChanged += (_, _) => OnEditorChanged(pane);
        pane.PdfCanvas.Draw += (sender, args) => DrawPdf(pane, sender, args);
        pane.PdfCanvas.PointerPressed += (_, args) => OnPreviewPointerPressed(pane, args);
        pane.PdfScroll.SizeChanged += (_, _) => ResizePdf(pane);
        pane.CardsView.SizeChanged += (_, _) => ResizeCards(pane);
        pane.PreviousPage.Click += (_, _) => MovePage(pane, -1);
        pane.NextPage.Click += (_, _) => MovePage(pane, 1);
    }

    private void OnEditorChanged(DocumentPane pane)
    {
        if (updatingEditors || showExample)
        {
            return;
        }

        activeEditor = pane;
        document.SetText(pane.Editor.Text);
        UpdateEditors(pane.Editor.Text, pane);
        RefreshPanelsAfterEdit();
    }

    private void UpdateEditors(string text, DocumentPane? source = null)
    {
        updatingEditors = true;
        try
        {
            foreach (var pane in panes)
            {
                if (pane != source && pane.Editor.Text != text)
                {
                    pane.Editor.Text = text;
                }
            }
        }
        finally
        {
            updatingEditors = false;
        }
    }

    private void RefreshPanelsAfterEdit()
    {
        foreach (var pane in panes)
        {
            if (pane.View != DocumentView.Visual)
            {
                RefreshPane(pane);
            }
        }
        UpdateFooter();
    }

    private async void OnNewDocument(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            if (!await ConfirmReplace("Nuevo documento", "Crear"))
            {
                return;
            }

            var previous = document;
            document = new DocumentSession();
            previous.Dispose();
            await ShowWorkingDocument("Documento sin título", "");
            SetViews(DocumentView.Visual, DocumentView.Pdf);
            ApplyLayout(LayoutMode.Split);
            LeftPane.Editor.Focus(FocusState.Programmatic);
        });
    }

    private async void OnShowExample(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(() =>
        {
            SetExample();
            return Task.CompletedTask;
        });
    }

    private async void OnOpenOffice(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".docx");
            picker.FileTypeFilter.Add(".pptx");
            var selected = await picker.PickSingleFileAsync();
            if (closed || selected is null || !await ConfirmReplace("¿Reemplazar el documento actual?", "Abrir"))
            {
                return;
            }

            var path = selected.Path;
            var text = await Task.Run(() => document.ImportOfficeText(path));
            if (!closed)
            {
                await ShowWorkingDocument(path.Split('\\', '/')[^1], text);
                SetViews(DocumentView.Visual, path.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase)
                    ? DocumentView.PowerPoint : DocumentView.Word);
                ApplyLayout(LayoutMode.Split);
                FileStatus.Text = "Texto abierto. El formato original sigue en el archivo de Office.";
            }
        });
    }

    private async Task ShowWorkingDocument(string title, string text)
    {
        showExample = false;
        DocumentTitle.Text = title;
        workingTitle = title;
        FileStatus.Text = "";
        activeEditor = null;
        foreach (var pane in panes)
        {
            pane.RequestedPage = 0;
            pane.LastPage = null;
        }
        UpdateEditors(text);
        await RefreshAcademicList();
        RefreshWorkspace();
    }

    private async void OnReturnToDocument(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            showExample = false;
            DocumentTitle.Text = workingTitle;
            SetViews(DocumentView.Visual, DocumentView.Pdf);
            ApplyLayout(LayoutMode.Split);
            FileStatus.Text = "";
            await RefreshAcademicList();
            RefreshWorkspace();
        });
    }

    private async void OnExportOffice(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: string extension })
        {
            return;
        }
        if (showExample)
        {
            FileStatus.Text = "Abre o crea un documento para exportarlo.";
            return;
        }
        await RunFileOperation(async () =>
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = "Documento TeXSync" };
            var label = extension switch
            {
                ".docx" => "Documento de Word",
                ".pptx" => "Presentación de PowerPoint",
                ".pdf" => "Documento PDF",
                _ => "Proyecto LaTeX",
            };
            picker.FileTypeChoices.Add(label, new List<string> { extension });
            var selected = await picker.PickSaveFileAsync();
            if (closed || selected is null)
            {
                return;
            }
            await Task.Run(() => document.SaveDocument(selected.Path));
            if (!closed)
            {
                FileStatus.Text = "Documento exportado.";
            }
        });
    }

    private async Task<bool> ConfirmReplace(string title, string action)
    {
        if (LeftPane.Editor.Text.Length == 0 && academicCount == 0 && workingTitle == "Documento sin título")
        {
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = title,
            Content = "Se reemplazará el documento de esta sesión.",
            PrimaryButtonText = action,
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !closed;
    }

    private async Task RunFileOperation(Func<Task> operation)
    {
        if (fileOperation || editingPreview)
        {
            return;
        }
        fileOperation = true;
        UpdateActions();
        try
        {
            await operation();
        }
        catch (Exception error)
        {
            if (!closed)
            {
                FileStatus.Text = error.Message;
            }
        }
        finally
        {
            fileOperation = false;
            if (!closed)
            {
                UpdateActions();
                foreach (var pane in panes)
                {
                    pane.PdfCanvas.Invalidate();
                }
            }
        }
    }

    private void UpdateActions()
    {
        FileMenu.IsEnabled = !fileOperation;
        ExportOffice.IsEnabled = !fileOperation;
        ExportWord.IsEnabled = ExportPresentation.IsEnabled = ExportPdf.IsEnabled = showExample || academicCount == 0;
        DocumentTitle.IsReadOnly = fileOperation;
        foreach (var pane in panes)
        {
            pane.InsertButton.IsEnabled = !fileOperation;
            pane.Editor.IsReadOnly = fileOperation;
            pane.EditorBlocks.IsHitTestVisible = !fileOperation;
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closed = true;
        foreach (var pane in panes)
        {
            pane.PdfCanvas.RemoveFromVisualTree();
        }
        textFormat.Dispose();
        document.Dispose();
    }
}
