using Avalonia.Controls;
using Avalonia.Input;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// La pantalla de inicio y Proyecto nuevo, dentro de la ventana. Con un documento abierto se puede volver a él; lo que se
/// abra desde ahí va a esta ventana si está libre o, si no, a otra, como siempre.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly string ProjectFolderFile = Path.Combine(SettingsFolder, "carpeta.txt");

    private void BuildHome()
    {
        HomeButton.Click += (_, _) => ShowHome();
        Home.Start = StartBlank;
        Home.Browse = pdf => LeaveHome(() => _ = OpenAsync(pdf));
        Home.Open = OpenRecent;
        Home.Return = CloseHome;
        Home.WithTemplate = ShowNewProject;
        Home.Forget = path =>
        {
            Forget(path);
            Home.Refresh(RecentPaths(), OpenName);
        };
        Home.ClearRecent = () =>
        {
            WriteSetting(RecentFile, string.Empty);
            Home.Refresh(RecentPaths(), OpenName);
        };
        Home.SettingsButton.Flyout = new LiveMenu { Fill = FillSettings, Placement = PlacementMode.BottomEdgeAlignedRight };
        Home.KeyDown += (_, e) =>
        {
            if (Pages.Document is not null && (e.Key == Key.Escape || KeyBindings.Any(b => b.Gesture?.Matches(e) == true)))
            {
                CloseHome();
                e.Handled = e.Key == Key.Escape;
            }
        };

        // Sin documento, lo que diría la barra de estado se dice aquí: no se abrió un archivo, por ejemplo.
        Status.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty && Home.IsVisible)
            {
                Home.ShowNotice(Status.Text);
            }
        };

        if (ReadSetting(ProjectFolderFile) is { Length: > 0 } folder && Directory.Exists(folder))
        {
            NewProject.Folder = folder;
        }

        NewProject.FolderChosen = folder => WriteSetting(ProjectFolderFile, folder);
        NewProject.Closed = CloseNewProject;
        NewProject.Created = path =>
        {
            CloseNewProject();
            LeaveHome(() => OpenFile(path));
        };
    }

    /// <summary>El documento de esta ventana, por su nombre; <c>null</c> si no hay.</summary>
    private string? OpenName => Pages.Document is null ? null : _name;

    /// <summary>Lleva a la pantalla de inicio.</summary>
    public void ShowHome()
    {
        ShowScreen(Home);
        if (Pages.Document is null)
        {
            Title = "TeXSync";
        }

        Home.Refresh(RecentPaths(), OpenName);
        Home.Focus();
    }

    private void CloseHome()
    {
        ShowScreen(Main);
        FocusText();
    }

    /// <summary>Vuelve al documento, si hay uno, y hace algo: así su resultado se ve donde toca.</summary>
    private void LeaveHome(Action action)
    {
        if (Home.IsVisible && Pages.Document is not null)
        {
            CloseHome();
        }

        action();
    }

    private void ShowNewProject()
    {
        NewProject.IsVisible = true;
        NewProject.Start();
    }

    private void CloseNewProject()
    {
        NewProject.IsVisible = false;
        if (Home.IsVisible)
        {
            Home.Focus();
        }
        else
        {
            FocusText();
        }
    }

    private void StartBlank(string format) => LeaveHome(() =>
    {
        switch (format)
        {
            case DocumentFile.PowerPoint:
                NewPresentation();
                break;
            case DocumentFile.Latex:
                ShowNew(Templates.For(DocumentFile.Latex).First(t => t.IsBlank).Create("Título"), $"Documento{++_newDocuments}{DocumentFile.Latex}");
                break;
            default:
                New();
                break;
        }
    });

    /// <summary>Abre un reciente. Uno que ya no está se quita de la lista.</summary>
    private void OpenRecent(string path)
    {
        if (File.Exists(path))
        {
            LeaveHome(() => OpenFile(path));
            return;
        }

        Forget(path);
        Home.Refresh(RecentPaths(), OpenName);
        Home.ShowNotice($"Ya no existe: {path}. Se quitó de los recientes.");
    }
}
