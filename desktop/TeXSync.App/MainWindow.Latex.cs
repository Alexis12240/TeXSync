using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private const string EditorHost = "texsync-editor.invalid";
    private const string EditorPage = "https://" + EditorHost + "/index.html";
    private string? latexDraft;
    private ulong sourceRevision;
    private string codeBase = "";

    private async Task InitializeCodeAsync(DocumentPane pane)
    {
        pane.CodeStarted = true;
        try
        {
            await pane.Code.EnsureCoreWebView2Async();
            if (closed)
            {
                return;
            }

            var web = pane.Code.CoreWebView2;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreBrowserAcceleratorKeysEnabled = false;
            web.Settings.IsZoomControlEnabled = false;
            web.SetVirtualHostNameToFolderMapping(EditorHost, AppContext.BaseDirectory + @"Assets\Editor",
                CoreWebView2HostResourceAccessKind.Deny);
            web.NavigationStarting += (_, args) => args.Cancel = args.Uri != EditorPage;
            web.NewWindowRequested += (_, args) => args.Handled = true;
            web.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess)
                {
                    CodeFailed(pane, "No se pudo cargar el editor LaTeX.");
                }
            };
            web.WebMessageReceived += (_, args) => OnCodeMessage(pane, args);
            web.Navigate(EditorPage);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or
                                      InvalidOperationException)
        {
            if (!closed)
            {
                CodeFailed(pane, "No se pudo iniciar el editor LaTeX con WebView2.");
            }
        }
    }

    private void CodeFailed(DocumentPane pane, string message)
    {
        pane.CodeError = message;
        UpdateCodeActions(pane);
    }

    private void OnCodeMessage(DocumentPane pane, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (closed || args.Source != EditorPage)
        {
            return;
        }

        using var message = JsonDocument.Parse(args.WebMessageAsJson);
        var data = message.RootElement;
        var kind = data.GetProperty("kind").GetString();
        if (kind == "ready")
        {
            pane.CodeReady = true;
            RefreshCode(pane);
            return;
        }
        if (data.GetProperty("generation").GetInt32() != pane.CodeGeneration)
        {
            return;
        }

        switch (kind)
        {
            case "edit" when !showExample && !fileOperation:
                var text = WithLf(data.GetProperty("source").GetString() ?? "");
                pane.CodeProjection = text;
                latexDraft = text == codeBase ? null : text;
                foreach (var other in panes)
                {
                    if (other != pane && other.CodeReady)
                    {
                        ProjectCode(other, text);
                    }
                    UpdateCodeActions(other);
                }
                UpdateProjectStatus();
                break;
            case "position":
                pane.CodePosition.Text =
                    $"Línea {data.GetProperty("lineNumber").GetInt32()}, columna {data.GetProperty("column").GetInt32()}";
                break;
            case "save":
                OnSaveProject(pane, new RoutedEventArgs());
                break;
        }
    }

    private void RefreshCode(DocumentPane pane)
    {
        if (!pane.CodeStarted)
        {
            _ = InitializeCodeAsync(pane);
        }

        string source;
        if (showExample)
        {
            source = ExampleLatex();
        }
        else if (latexDraft is not null)
        {
            source = latexDraft;
        }
        else
        {
            (sourceRevision, codeBase) = document.ReadLatexSource();
            source = codeBase;
        }
        ProjectCode(pane, WithLf(source));
        UpdateCodeActions(pane);
        RevealCodeLocation(pane);
    }

    private static void ProjectCode(DocumentPane pane, string source)
    {
        if (!pane.CodeReady || pane.CodeProjection == source)
        {
            return;
        }
        pane.CodeProjection = source;
        PostCode(pane, new { kind = "source", generation = ++pane.CodeGeneration, source });
    }

    private static void PostCode(DocumentPane pane, object message)
    {
        if (pane.CodeReady)
        {
            pane.Code.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
        }
    }

    private void UpdateCodeActions(DocumentPane pane)
    {
        pane.CodeActions.Visibility = VisibilityFor(!showExample);
        pane.ApplyCode.IsEnabled = pane.DiscardCode.IsEnabled = !showExample && !fileOperation && latexDraft is not null;
        pane.CodeStatus.Text = pane.CodeError ?? (!pane.CodeReady ? "Cargando editor LaTeX…"
            : showExample ? "Ejemplo · Solo lectura"
            : latexDraft is null ? "documento.tex"
            : "documento.tex · Borrador sin aplicar");
        var options = (Dark: darkTheme, Font: CodeFonts[codeFontIndex], Size: 13.5 * zoom / 100,
            ReadOnly: showExample || fileOperation);
        if (pane.CodeReady && pane.CodeOptions != options)
        {
            pane.CodeOptions = options;
            PostCode(pane, new
            {
                kind = "options", dark = options.Dark, font = options.Font, size = options.Size, readOnly = options.ReadOnly,
            });
        }
    }

    private async void OnApplyCode(object sender, RoutedEventArgs args) =>
        await RunFileOperation(ApplyPendingLatexAsync);

    private async Task ApplyPendingLatexAsync()
    {
        if (latexDraft is not { } draft)
        {
            return;
        }
        var revision = sourceRevision;
        var text = await Task.Run(() => document.ApplyLatex(revision, draft));
        if (!closed)
        {
            latexDraft = null;
            UpdateEditors(text);
            await AcademicChanged("Cambios LaTeX aplicados.");
        }
    }

    private async void OnDiscardCode(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                Title = "¿Descartar el borrador LaTeX?",
                Content = "Se volverá a mostrar el código de la versión actual del documento.",
                PrimaryButtonText = "Descartar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                latexDraft = null;
                RefreshWorkspace();
                FileStatus.Text = "Borrador descartado.";
            }
        });
    }

    private static void RevealCodeLocation(DocumentPane pane)
    {
        if (pane.CodeReady && pane.CodeTargetPath is { } path)
        {
            PostCode(pane, new { kind = "reveal", path });
            pane.CodeTargetPath = null;
        }
    }
}
