using Avalonia.Controls;
using Avalonia.Input;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// El lado derecho, con los comentarios o el historial, y una versión vista sobre el documento, con lo que cambió marcado. La
/// versión solo se mira: restaurarla es un cambio más, que se deshace como los demás y deja en el historial lo que había.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Lo que ocupan los botones de los paneles con su nombre.</summary>
    private const double WideSideButtons = 300;

    private readonly HistoryPanel _history = new();

    /// <summary>La versión que se está viendo.</summary>
    private SavedVersion? _version;
    private Document? _versionDocument;
    private Document? _versionChanges;
    private DocumentView? _versionPages;

    /// <summary>En LaTeX se compara el código, como en un control de versiones.</summary>
    private CodeEditor? _versionCode;
    private (string Before, string Now) _versionTexts;

    /// <summary>Con el panel abierto a la derecha, esto es lo que enseña.</summary>
    internal Control? SideContent => SideBar.IsVisible ? SideBar.Child : null;

    private void BuildSidePanel()
    {
        CommentsButton.Click += (_, _) => ToggleSidePanel(_commentsPanel);
        HistoryButton.Click += (_, _) => ToggleSidePanel(_history);
        FileHistoryButton.Click += (_, _) => FromFilePanel(() => OpenSidePanel(_history));
        _history.Close = CloseSidePanel;
        _history.Chosen = ShowVersion;
        _history.Named = NameVersion;
        CloseVersionButton.Click += (_, _) => LeaveVersion();
        VersionChangesButton.Click += (_, _) => ShowVersionChanges(VersionChangesButton.IsChecked == true);
        RestoreVersionButton.Click += (_, _) => RestoreVersion();
        VersionPane.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                LeaveVersion();
                e.Handled = true;
            }
        };
        Pages.DocumentChanged += (_, _) => SyncSidePanel();

        // Si las pestañas llegan hasta los botones, estos se quedan en su icono.
        Ribbon.LayoutUpdated += (_, _) =>
        {
            var tabs = Ribbon.Items.OfType<TabItem>().Where(t => t.IsVisible).Select(t => t.Bounds.Right).DefaultIfEmpty().Max();
            SideButtons.Classes.Set("narrow", tabs + 84 + WideSideButtons > Ribbon.Bounds.Width);
        };
        SyncSidePanel();
    }

    private void ToggleSidePanel(Control panel)
    {
        if (SideContent == panel)
        {
            CloseSidePanel();
        }
        else
        {
            OpenSidePanel(panel);
        }
    }

    internal void OpenSidePanel(Control panel) => Rearrange(() =>
    {
        if (panel != _history)
        {
            CloseVersion();
        }

        // Un panel a la vez: dos juntos dejarían la página muy estrecha.
        CloseNavigation();
        Settings.Files = false;
        SideBar.Child = panel;
        if (SideBar.IsVisible)
        {
            _ = Motion.EnterAsync(panel, Motion.Near, 0, Motion.Menu);
        }

        SideBar.IsVisible = true;
        SyncSidePanel();
    });

    private void CloseSidePanel() => Rearrange(() =>
    {
        CloseVersion();
        SideBar.IsVisible = false;
        SideBar.Child = null;
        SyncSidePanel();
        FocusText();
    });

    /// <summary>Pone al día los botones y el panel que esté abierto.</summary>
    private void SyncSidePanel()
    {
        var open = Comments().Count(c => !c.Done);
        CommentCount.Text = open.ToString(System.Globalization.CultureInfo.CurrentCulture);
        CommentBadge.IsVisible = open > 0;
        CommentsButton.InvalidateMeasure();
        SideButtons.InvalidateMeasure();
        CommentsButton.Classes.Set("on", SideContent == _commentsPanel);
        HistoryButton.Classes.Set("on", SideContent == _history);
        MarkComments();
        if (SideContent == _commentsPanel)
        {
            _commentsPanel.Show(Comments());
        }
        else if (SideContent == _history)
        {
            _history.Show(_file?.Index.Versions ?? [], _version?.Id, _path is not null && ProjectFile.IsProject(_path), _file is not null);
        }
    }

    /// <summary>Enseña una versión sobre el documento.</summary>
    private async void ShowVersion(SavedVersion version)
    {
        if (_file is not { } file)
        {
            return;
        }

        // Sin la que se veía: Restaurar volvería a ella mientras se lee esta.
        (_version, _versionDocument, _versionChanges) = (version, null, null);
        CloseSideFile();
        SyncSidePanel();
        var versions = file.Index.Versions;
        var before = versions.SkipWhile(v => v.Id != version.Id).Skip(1).FirstOrDefault();
        try
        {
            var latex = IsLatex;
            var (document, changes, texts) = await Task.Run(() =>
            {
                var shown = file.Load(version);
                if (latex)
                {
                    var now = LatexFile.Export(shown).Tex;
                    return (shown, null, (before is null ? now : LatexFile.Export(file.Load(before)).Tex, now));
                }

                return (shown, before is null || shown.Kind == DocumentKind.Presentation ? null : Comparison.Changes(file.Load(before), shown, version.Author), default((string, string)));
            });
            if (_version != version || _file != file)
            {
                return; // Mientras tanto se eligió otra, o se cerró.
            }

            (_versionDocument, _versionChanges, _versionTexts) = (document, changes, texts);
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            CloseVersion();
            SyncSidePanel();
            Status.Text = $"No se pudo abrir esa versión: {FileErrors.ExplainOpening(exception)}";
            return;
        }

        VersionFace.Child = SidePieces.Avatar(version.Name == SavedVersion.Opened ? null : version.Author);
        VersionName.Text = version.Name;
        VersionDate.Text = $"{SidePieces.Day(version.Date, DateTimeOffset.Now)}, {SidePieces.Time(version.Date)}";
        if (IsLatex)
        {
            ShowVersionCode();
            return;
        }

        if (_versionChanges is null && before is not null && _versionDocument.Kind != DocumentKind.Presentation)
        {
            VersionDate.Text += ". El texto es el mismo que en la anterior.";
        }

        VersionChangesButton.IsVisible = _versionChanges is not null;
        VersionChangesButton.IsChecked = true;
        if (_versionPages is null)
        {
            _versionPages = new DocumentView { ReadOnly = true, Background = null };
        }

        VersionHost.Child = _versionPages;
        VersionPane.IsVisible = true;
        _versionPages.Zoom = Math.Min(Pages.Zoom, 1);
        ShowVersionChanges(true);
        if (_versionChanges?.Blocks.ToList().FindIndex(IsChanged) is > 0 and var first)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _versionPages.ShowBlock(first), Avalonia.Threading.DispatcherPriority.Loaded);
        }

        static bool IsChanged(Block block) => block switch
        {
            Paragraph paragraph => paragraph.MarkRevision is not null || paragraph.Inlines.Any(i => i.Wrapper is { } w && (w.Is(Wrapper.Insertion) || w.Is(Wrapper.Deletion))),
            Table table => table.Rows.Any(r => r.Cells.Any(c => c.Blocks.Any(IsChanged))),
            _ => false,
        };
    }

    private void ShowVersionCode()
    {
        var changes = Comparison.Lines(_versionTexts.Before, _versionTexts.Now);
        var (added, removed) = (changes.Count(l => l.Kind > 0), changes.Count(l => l.Kind < 0));
        VersionDate.Text += added + removed > 0 ? $"   +{added}  −{removed}" : ". El código es el mismo que en la anterior.";
        VersionChangesButton.IsVisible = added + removed > 0;
        VersionChangesButton.IsChecked = true;
        _versionCode ??= new CodeEditor { ReadOnly = true };
        VersionHost.Child = _versionCode;
        VersionPane.IsVisible = true;
        ShowVersionChanges(true);
    }

    private void ShowVersionChanges(bool changes)
    {
        if (_versionDocument is null)
        {
            return; // Aún se está leyendo.
        }

        VersionChangesText.Text = changes ? "Ocultar cambios" : "Mostrar cambios";
        if (IsLatex)
        {
            _versionCode!.ShowChanges(changes ? _versionTexts.Before : _versionTexts.Now, _versionTexts.Now);
            return;
        }

        _versionPages?.Update(changes ? _versionChanges ?? _versionDocument : _versionDocument);
    }

    private void LeaveVersion()
    {
        CloseVersion();
        SyncSidePanel();
        FocusText();
    }

    private void CloseVersion()
    {
        (_version, _versionDocument, _versionChanges) = (null, null, null);
        VersionPane.IsVisible = false;
        _versionPages?.Document = null;
    }

    /// <summary>Vuelve a una versión. Lo que hay ahora se guarda antes, así que sigue en el historial.</summary>
    internal async void RestoreVersion()
    {
        if (_version is not { } version || _versionDocument is not { } document || _file is null || (Edited && !await SaveAsync()))
        {
            return;
        }

        if (IsLatex)
        {
            _code.Rewrite(LatexFile.Export(document).Tex);
            FlushCode();
        }
        else
        {
            Pages.Update(document);
        }

        CloseVersion();
        await SaveVersionAsync($"Restauraste «{version.Name}»", marked: false, "Versión restaurada. La anterior sigue en el historial.");
        FocusText();
    }

    private async void NameVersion(string name)
    {
        FlushCode();
        await SaveVersionAsync(name, marked: true, $"Se guardó la versión «{name}».");
    }

    private async Task SaveVersionAsync(string name, bool marked, string done)
    {
        if (_file is not { } file || Pages.Document is not { } document)
        {
            return;
        }

        try
        {
            await WaitForAutoSaveAsync();
            MarkSaved(document, file.Save(document, _comments, Author, name, marked));
            Status.Text = done;
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo guardar: {FileErrors.Explain(exception, file.Path)}";
        }
    }
}
