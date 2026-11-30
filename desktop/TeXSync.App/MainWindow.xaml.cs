using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;
using TeXSync.Core.Services;

namespace TeXSync.App;

public sealed partial class MainWindow : Window
{
    private DocumentSession document = new();
    private readonly DocumentSyncCoordinator syncCoordinator = new();
    private DocumentPane[] panes = [];
    private DocumentPane? activeEditor;
    private bool closed;
    private bool fileOperation;
    private bool showExample;
    private int academicCount;

    public MainWindow(string? launchProjectPath = null)
    {
        InitializeComponent();
        // WinUI's VirtualKey enum does not name VK_OEM_COMMA.
        var openSettings = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Key = (Windows.System.VirtualKey)0xBC,
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
        };
        openSettings.Invoked += OnAppearanceShortcut;
        WorkspaceContent.KeyboardAccelerators.Add(openSettings);
        var quickCitation = new KeyboardAccelerator
        {
            Key = Windows.System.VirtualKey.K,
            Modifiers = Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift,
        };
        quickCitation.Invoked += (_, args) =>
        {
            args.Handled = true;
            OpenQuickCitation((FrameworkElement?)wordEditField ?? (FrameworkElement?)textFocus?.Code ?? WorkspaceContent);
        };
        WorkspaceContent.KeyboardAccelerators.Add(quickCitation);
        AppWindow.SetIcon(AppContext.BaseDirectory + "Assets\\TeXSync.ico");
        panes = [LeftPane, RightPane];
        WirePane(LeftPane, "Izquierda:", isLeft: true);
        WirePane(RightPane, "Derecha:", isLeft: false);
        SetTitle(workingTitle);
        SetNavigationTab(3);
        commentsOpen = false;
        commentsChosen = true;
        UpdateSidebars();
        systemAppearance.ColorValuesChanged += OnSystemColorsChanged;
        ReloadSettings();
        SetDefaultViews();
        ApplyLayout(LayoutMode.Split);
        Root.Loaded += OnLaunchWindow;

        void OnLaunchWindow(object sender, RoutedEventArgs args)
        {
            Root.Loaded -= OnLaunchWindow;
            _ = RunWindowAction(() => ShowLauncherAsync(animate: launchProjectPath is null));
            if (launchProjectPath is not null)
            {
                _ = RunFileOperation(() => OpenProjectPathAsync(launchProjectPath, asTemplate: false));
            }
        }
        AppWindow.Closing += OnWindowClosing;
        Closed += OnClosed;
    }

    private void WirePane(DocumentPane pane, string side, bool isLeft)
    {
        pane.SideLabel.Text = side;
        pane.GotFocus += (_, _) => SelectZoomPane(pane);
        pane.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => SelectZoomPane(pane)), handledEventsToo: true);
        pane.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler((_, args) => OnWorkspaceWheel(pane, args)), handledEventsToo: true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pane.ViewSelector, $"Modo del panel {(isLeft ? "izquierdo" : "derecho")}");
        pane.ViewSelector.SelectionChanged += (_, _) =>
        {
            finishPreviewEdit?.Invoke(true);
            if (ReferenceEquals(pane, RightPane) && IsOutputView(pane.View))
            {
                lastOutputView = pane.View;
            }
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
        pane.Editor.Paste += (_, args) => PasteWorkspaceImage(pane, args);
        pane.Editor.TextChanged += (_, _) =>
        {
            OnEditorChanged(pane);
            if (pane.View == DocumentView.Visual)
            {
                RefreshFind(pane, reveal: false);
            }
        };
        WireCodeShortcuts(pane);
        WireLatexViewer(pane);
        pane.Editor.GotFocus += (_, _) => textFocus = pane;
        pane.Code.GotFocus += (_, _) =>
        {
            textFocus = pane;
            ClearSourceHighlight(pane);
        };
        pane.Code.TextChanged += (_, _) => OnCodeChanged(pane);
        pane.Code.Paste += (sender, args) =>
        {
            args.Handled = true;
            _ = RunWindowAction(() => PasteCodeTextAsync(pane));
        };
        pane.Code.Document.UndoLimit = 0;
        pane.Code.Loaded += (_, _) => ConnectCodeScroll(pane);
        pane.Code.SelectionChanged += (_, _) =>
        {
            UpdateCodePosition(pane);
            QueuePdfFollow(pane);
        };
        WireCompiledPdf(pane);
        WireFind(pane);
        pane.ReviewStatus.Click += (_, _) => ShowLatexNotices(pane);
        pane.SlidePicker.SelectionChanged += (_, _) => OnSlideSelection(pane);
        pane.SlideScroll.SizeChanged += (_, _) => SizeSlide(pane);
        pane.SlideScroll.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler((_, args) => ScrollSlides(pane, args)), handledEventsToo: true);
        pane.EditSlideButton.Click += (_, _) => OnEditSlide(pane);
        pane.ApplyCode.Click += OnApplyCode;
        pane.DiscardCode.Click += OnDiscardCode;
        pane.PdfCanvas.Draw += (sender, args) => DrawPdf(pane, sender, args, pane.LastPage);
        pane.PreviousCanvas.Draw += (sender, args) => DrawPdf(pane, sender, args, pane.PdfPages?.Previous);
        pane.NextCanvas.Draw += (sender, args) => DrawPdf(pane, sender, args, pane.PdfPages?.Next);
        pane.PdfCanvas.PointerPressed += (_, args) => OnPreviewPointerPressed(pane, args);
        pane.PdfCanvas.RightTapped += (_, args) => ShowPageMenu(pane, args);
        pane.WordScroll.ViewChanged += (_, args) => OnOpticalZoom(pane, pane.WordScroll, args);
        pane.WordScroll.SizeChanged += (_, _) => ResizeWordDocument(pane);
        pane.PdfCanvas.PointerMoved += (_, args) => MoveFigurePointer(pane, args);
        pane.PdfCanvas.PointerReleased += (sender, args) => _ = RunWindowAction(() => ReleaseFigurePointerAsync(pane, args));
        pane.PdfCanvas.PointerCaptureLost += (_, _) => CancelFigureDrag(pane);
        pane.PdfScroll.SizeChanged += (_, _) => ResizePdf(pane);
        pane.CardsView.SizeChanged += (_, _) => ResizeCards(pane);
        pane.CardsView.ViewChanged += (_, args) => OnOpticalZoom(pane, pane.CardsView, args);
        pane.PdfScroll.ViewChanged += (_, args) =>
        {
            OnOpticalZoom(pane, pane.PdfScroll, args);
            TrackPdfScroll(pane);
        };
        pane.SlideScroll.ViewChanged += (_, args) => OnOpticalZoom(pane, pane.SlideScroll, args);
        pane.PreviousPage.Click += (_, _) => MovePage(pane, -1);
        pane.NextPage.Click += (_, _) => MovePage(pane, 1);
        pane.EngineAction.Click += OnEngineAction;
        pane.AllowLuaAction.Click += OnAllowLua;
        pane.LinkResourcesAction.Click += OnLinkLatexResources;
        pane.ExternalPdfScroll.SizeChanged += (_, _) => SizeExternalPages(pane);
        pane.ExternalPdfScroll.ViewChanged += (_, args) =>
        {
            OnOpticalZoom(pane, pane.ExternalPdfScroll, args);
            TrackExternalScroll(pane);
        };
        pane.ExternalPages.ElementPrepared += (sender, args) =>
        {
            if (args.Element is Grid page && page.Children[0] is Image image)
            {
                pane.ExternalImages[image] = args.Index;
                if (image.Tag is null)
                {
                    image.Tag = true;
                    image.Tapped += (_, e) =>
                    {
                        if (CompiledLocation(pane, image, e.GetPosition(image)) is { } location)
                        {
                            compiledSelection = location;
                            textFocus = pane;
                            HighlightSourceLine(location.Source, location.Line);
                            QueuePdfFollow(pane, location.Source, location.Line, 0);
                            if (pane.View is DocumentView.Word or DocumentView.PowerPoint)
                            {
                                EditCompiledProse(pane, page, image, e.GetPosition(image), location);
                            }
                            e.Handled = true;
                        }
                    };
                }
                SizeExternalPage(pane, image);
                _ = RunWindowAction(() => LoadExternalPageAsync(pane, image, args.Index));
            }
        };
        pane.ExternalPages.ElementClearing += (_, args) =>
        {
            if (args.Element is Grid page && page.Children[0] is Image image)
            {
                if (page.Children.Count > 1 && previewEditingPane == pane)
                {
                    finishPreviewEdit?.Invoke(true);
                }
                pane.ExternalImages.Remove(image);
                image.Source = null;
            }
        };
        pane.ExternalPreviousPage.Click += (_, _) => MoveExternalPage(pane, -1);
        pane.ExternalNextPage.Click += (_, _) => MoveExternalPage(pane, 1);
        pane.PageFit.SelectionChanged += (_, _) => OnPageFitChanged(pane);
        pane.WordRulerButton.Click += (_, _) => SetWordRuler(!showWordRuler);
        WireWordRibbon(pane);
        pane.WordImage.Click += OnInsertFigure;
        pane.WordEquation.Click += OnInsertEquation;
        pane.WordReference.Click += OnInsertCitation;
        pane.WordEditingFont.SelectionChanged += (_, _) =>
        {
            if (pane.WordEditingFont.SelectedItem is string font && font != writingFont)
            {
                ChangeSettings(settings with { Typography = settings.Typography with { EditorFont = font } });
            }
        };
    }

    private void OnEditorChanged(DocumentPane pane)
    {
        var text = WithLf(pane.Editor.Text);
        var projected = pane.PendingEditorProjection;
        pane.PendingEditorProjection = null;
        var echo = IsProjectionEcho(pane, pane.PendingEditorChange, projected, text);
        pane.PendingEditorChange = null;
        if (echo || showExample)
        {
            return;
        }

        activeEditor = pane;
        document.SetText(text);
        MarkProjectChanged();
        UpdateEditors(text, pane);
        RefreshPanelsAfterEdit();
    }

    private void UpdateEditors(string text, DocumentPane? source = null)
    {
        text = WithLf(text);
        var change = syncCoordinator.Publish((source ?? previewEditingPane ?? activeEditor)?.PaneId ?? Guid.Empty);
        foreach (var pane in panes)
        {
            if (!syncCoordinator.ShouldApply(change, pane.PaneId, pane.AppliedRevision))
            {
                continue;
            }
            pane.AppliedRevision = change.Revision;
            if (pane != source && WithLf(pane.Editor.Text) != text)
            {
                pane.PendingEditorChange = change with { OriginPaneId = pane.PaneId };
                pane.PendingEditorProjection = text;
                pane.Editor.Text = text;
            }
        }
    }

    private bool IsProjectionEcho(DocumentPane pane, DocumentChange? change, string? projected, string current) =>
        projected == current && change is { } stamp && syncCoordinator.IsEcho(stamp, pane.PaneId, pane.AppliedRevision);

    private static string WithLf(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private void RefreshPanelsAfterEdit()
    {
        pdfPreviewVersion++;
        presentation = null;
        foreach (var pane in panes)
        {
            if (pane == previewEditingPane)
            {
                CancelPdfPreview(pane);
            }
            else if (pane.View != DocumentView.Visual)
            {
                RefreshPane(pane);
            }
        }
        UpdateFooter();
    }

    private void OnNewDocument(object sender, RoutedEventArgs args) => NewProject(0);

    private void NewProject(int template)
    {
        _ = RunFileOperation(async () =>
        {
            if (!await ConfirmReplace("Nuevo documento", "Crear"))
            {
                return;
            }

            const string title = "Documento sin título";
            var content = TemplateContent(template, title);
            var created = new DocumentSession();
            try
            {
                created.SetText(content);
            }
            catch
            {
                created.Dispose();
                throw;
            }
            var previous = document;
            document = created;
            previous.Dispose();
            await ShowWorkingDocument(title, content);
            if (closed)
            {
                return;
            }
            if (IsPresentationTemplate(template))
            {
                SetViews(DocumentView.PowerPoint, DocumentView.Pdf);
            }
            else
            {
                SetViews(DocumentView.Word, DocumentView.Pdf);
            }
            ApplyLayout(LayoutMode.Left);
            if (LeftPane.View == DocumentView.Latex)
            {
                LeftPane.Code.Focus(FocusState.Programmatic);
            }
            else
            {
                FocusNewDocument(LeftPane);
            }
        });
    }

    private static bool IsPresentationTemplate(int template) => template is 2 or 4;

    private static string TemplateContent(int template, string title) => template switch
    {
        1 => "Introducción\n\nObjetivo\n\nMetodología\n\nResultados\n\nConclusiones",
        2 => $"{title}\n\nObjetivo\n\nResultados\n\nConclusiones",
        3 => "Resumen\n\nIntroducción\n\nMétodos\n\nResultados\n\nDiscusión\n\nReferencias",
        4 => $"{title}\n\nProblema y objetivos\n\nDiseño de la solución\n\nValidación y resultados\n\nConclusiones",
        _ => "",
    };

    private void OnShowExample(object sender, RoutedEventArgs args)
    {
        _ = RunFileOperation(() =>
        {
            SetExample();
            return Task.CompletedTask;
        });
    }

    private void OnOpenOffice(object sender, RoutedEventArgs args)
    {
        _ = RunFileOperation(async () =>
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            if (sender is FrameworkElement { Tag: string format })
            {
                picker.FileTypeFilter.Add(format);
            }
            else
            {
                picker.FileTypeFilter.Add(".docx");
                picker.FileTypeFilter.Add(".pptx");
            }
            var selected = await picker.PickSingleFileAsync();
            if (closed || selected is null || !await ConfirmReplace("¿Reemplazar el documento actual?", "Abrir"))
            {
                return;
            }

            await OpenOfficeDocument(selected.Path);
        });
    }

    private async Task ShowWorkingDocument(string title, string text, string? path = null)
    {
        HideLauncher();
        showExample = false;
        ClearExternalCompilation();
        latexDraft = null;
        ResetCodeHistory();
        syncCoordinator.Reset();
        foreach (var pane in panes) ClearWordSelection(pane);
        foreach (var pane in panes) pane.HighlightRevision = 0;
        foreach (var pane in panes)
        {
            pane.WordStoryRevision = null;
            pane.AppliedRevision = 0;
            pane.PendingCodeProjection = pane.PendingEditorProjection = null;
            pane.PendingCodeChange = pane.PendingEditorChange = null;
            pane.LastColoredSource = null;
            pane.CodeTargetPath = null;
        }
        projectPath = path;
        ReloadSettings();
        if (path is not null)
        {
            RememberWorkspace(path, title, text);
        }
        workingTitle = title;
        SetTitle(title);
        projectChanged = false;
        FileStatus.Text = "";
        activeEditor = null;
        wordEditField = null;
        previewEditingPane = null;
        previewInsertPoint = null;
        presentation = null;
        foreach (var pane in panes)
        {
            pane.RequestedPage = 0;
            ClearPdfPreview(pane);
            pane.ScrollToRequestedPage = true;
            pane.SelectedSlide = 0;
        }
        UpdateEditors(text);
        await RefreshAcademicList();
        if (!closed)
        {
            RefreshWorkspace();
        }
    }

    private void OnReturnToDocument(object sender, RoutedEventArgs args)
    {
        _ = RunFileOperation(async () =>
        {
            showExample = false;
            SetTitle(workingTitle);
            SetViews(DocumentView.Visual, DocumentView.Pdf);
            ApplyLayout(LayoutMode.Split);
            FileStatus.Text = "";
            await RefreshAcademicList();
            if (!closed)
            {
                RefreshWorkspace();
            }
        });
    }

    private void OnExportOffice(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: string extension })
        {
            return;
        }
        if (showExample)
        {
            FileStatus.Text = "Abre o crea un documento para exportarlo.";
            return;
        }
        if (externalLatex && extension == ".pdf")
        {
            _ = RunFileOperation(ExportCompiledLatex);
            return;
        }
        if (latexDraft is not null)
        {
            FileStatus.Text = "Aplica o descarta el borrador LaTeX antes de exportar.";
            return;
        }
        _ = RunFileOperation(async () =>
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = SuggestedName(extension) };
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
        if (!ProjectHasUnsavedChanges)
        {
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
            Title = title,
            Content = "Los cambios pendientes del documento actual se perderán si continúas.",
            PrimaryButtonText = action,
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !closed;
    }

    private Task RunFileOperation(Func<Task> operation) => RunWindowAction(async () =>
    {
        if (fileOperation)
        {
            return;
        }
        FinishTitleEdit(commit: true);
        finishPreviewEdit?.Invoke(true);
        if (closed || fileOperation)
        {
            return;
        }

        fileOperation = true;
        try
        {
            foreach (var pane in panes)
            {
                RequestPdfPreview(pane);
            }
            UpdateActions();
            await operation();
        }
        finally
        {
            fileOperation = false;
            if (!closed)
            {
                pdfPreviewVersion++;
                UpdateActions();
                foreach (var pane in panes)
                {
                    RequestPdfPreview(pane);
                }
            }
        }
    });

    private async Task RunWindowAction(Func<Task> action)
    {
        if (closed)
        {
            return;
        }
        try
        {
            await action();
        }
        catch (Exception error)
        {
            ReportWindowError(error);
        }
    }

    private void ReportWindowError(Exception error)
    {
        Trace.TraceError($"Error en la ventana de TeXSync: {error}");
        if (!closed)
        {
            FileStatus.Text = error.Message;
            if (launcherStatus is not null)
            {
                launcherStatus.Text = error.Message;
            }
        }
    }

    private bool CanExportFormat(string extension) => extension switch
    {
        ".docx" => true,
        ".pptx" => academicElements.All(element => element is AcademicElement.Figure or AcademicElement.Table),
        ".pdf" => true,
        ".zip" => true,
        _ => false,
    };

    private void UpdateActions()
    {
        FileMenu.IsEnabled = !fileOperation;
        SaveButton.IsEnabled = SaveProjectAsItem.IsEnabled = !fileOperation && !showExample;
        ReturnToProject.Visibility = VisibilityFor(showExample);
        ExportOffice.IsEnabled = !fileOperation;
        ExportWord.IsEnabled = showExample || CanExportFormat(".docx");
        ExportPresentation.IsEnabled = showExample || CanExportFormat(".pptx");
        ExportPdf.IsEnabled = showExample || CanExportFormat(".pdf");
        DocumentTitle.IsReadOnly = fileOperation;
        RenameTitle.IsEnabled = RenameProjectItem.IsEnabled = !fileOperation && !showExample;
        foreach (var pane in panes)
        {
            pane.InsertButton.IsEnabled = !fileOperation;
            pane.Editor.IsReadOnly = fileOperation;
            pane.EditorBlocks.IsHitTestVisible = !fileOperation;
            pane.EditSlideButton.IsEnabled = !fileOperation && !showExample && directPreviewEditing;
            UpdateCodeActions(pane);
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closed = true;
        systemAppearance.ColorValuesChanged -= OnSystemColorsChanged;
        CloseSettings();
        var renderingPdf = panes.Any(pane => pane.PdfPreviewCancellation is not null);
        try
        {
            try
            {
                foreach (var pane in panes)
                {
                    CancelPdfPreview(pane);
                }
                reviewTimer?.Stop();
                adviceTimer?.Stop();
                autoSaveTimer?.Stop();
                latexSyncTimer?.Stop();
                ClearExternalCompilation();
                foreach (var pane in panes)
                {
                    pane.CodeView.Overlay.RemoveFromVisualTree();
                    pane.CompiledPdfView.ReleaseCanvas();
                    pane.PdfCanvas.RemoveFromVisualTree();
                    pane.PreviousCanvas.RemoveFromVisualTree();
                    pane.NextCanvas.RemoveFromVisualTree();
                }
            }
            finally
            {
                textFormat.Dispose();
                assetStaging.Dispose();
            }
        }
        catch (Exception error)
        {
            ReportWindowError(error);
        }
        finally
        {
            _ = DisposeDocumentAsync(document, renderingPdf);
        }
    }

    private static async Task DisposeDocumentAsync(DocumentSession session, bool renderingPdf)
    {
        try
        {
            if (renderingPdf)
            {
                await Task.Run(session.Dispose).ConfigureAwait(false);
            }
            else
            {
                session.Dispose();
            }
        }
        catch (Exception error)
        {
            Trace.TraceError($"No se pudo liberar el documento al cerrar TeXSync: {error}");
        }
    }
}
