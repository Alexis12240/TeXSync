using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// La pantalla de inicio y Proyecto nuevo, dentro de la ventana. Con un documento abierto se puede volver a él; lo que se
/// abra desde ahí va a esta ventana si está libre o, si no, a otra, como siempre.
/// </summary>
public sealed partial class MainWindow
{
    private static string ProjectFolderFile => Path.Combine(SettingsFolder, "carpeta.txt");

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
        Home.KeyDown += (_, e) =>
        {
            if (HasContent && (e.Key == Key.Escape || KeyBindings.Any(b => b.Gesture?.Matches(e) == true)))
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
            LeaveHome(() => _ = OpenFileAsync(path));
        };
    }

    /// <summary>El documento de esta ventana, por su nombre; <c>null</c> si no hay.</summary>
    private string? OpenName => HasContent ? _name : null;

    /// <summary>La animación al abrir la app. Si ya hay un documento a la vista, se va directo a él.</summary>
    /// <param name="resumed">La ventana ya se ve, con la animación en marcha: sigue por donde iba.</param>
    internal void PlayIntro(bool resumed = false)
    {
        if (!Home.IsVisible)
        {
            return;
        }

        Home.PrepareIntro();
        if (resumed)
        {
            UpdateLayout(); // Lo recién armado aún no está en la ventana, y ahí no recibe el foco ni la orden de empezar.
            Start();
        }
        else
        {
            Opened += (_, _) => Start();
        }

        void Start()
        {
            Home.Focus(); // Antes de abrirse la ventana no lo recibe, y las teclas también la saltan.
            Home.Intro.Start(resumed);
            DispatcherTimer.RunOnce(WarmUp, TimeSpan.FromMilliseconds(120));
        }
    }

    /// <summary>
    /// Maqueta una vez la ventana del documento mientras se ve la animación, que va en otro hilo: crear la cinta es lo que más
    /// tarda, y así no se espera por ella al abrir el primero.
    /// </summary>
    private void WarmUp()
    {
        if (Home.IsVisible && !Main.IsVisible)
        {
            Main.IsVisible = true; // Debajo del inicio, que es opaco, y no llega a dibujarse.
            UpdateLayout();
            Main.IsVisible = false;
        }
    }

    /// <summary>Lleva a la pantalla de inicio.</summary>
    public void ShowHome()
    {
        Control? before = Main.IsVisible ? Main : FilePanel.IsVisible ? FilePanel : null;
        var arrives = !Home.IsVisible;
        var crosses = arrives && before is not null && HasContent && Motion.Enabled;
        if (arrives)
        {
            Home.Enter(crosses);
        }

        ShowScreen(Home);
        if (crosses)
        {
            _ = CrossAsync(before!, Home, Motion.EnterLiveAsync(Home, 240));
        }

        if (!HasContent)
        {
            Title = "TeXSync";
        }

        Home.Refresh(RecentPaths(), OpenName);
        Home.Focus();
    }

    /// <summary>Lo que había sigue debajo hasta que la pantalla que llega lo tapa del todo: si no, habría un corte a blanco.</summary>
    private static async Task CrossAsync(Control before, Control screen, Task entering)
    {
        if (entering.IsCompleted)
        {
            return; // Sin animaciones, o con la ventana sin mostrar.
        }

        before.IsVisible = true;
        Motion.Hold(before);
        await entering;
        Motion.Release(before);
        if (screen.IsVisible)
        {
            before.IsVisible = false;
        }
    }

    private void CloseHome()
    {
        ShowScreen(Main);
        FocusText();
    }

    /// <summary>Vuelve al documento, si hay uno, y hace algo: así su resultado se ve donde toca.</summary>
    private void LeaveHome(Action action)
    {
        if (Home.IsVisible && HasContent)
        {
            CloseHome();
        }

        action();
    }

    private void ShowNewProject()
    {
        NewProject.IsVisible = true;
        _ = Motion.EnterAsync(NewProject, 0, 0, Motion.Menu);
        _ = Motion.CarryAsync(NewProject.Dialog, new Vector(0, Motion.Far), 1, Motion.Screen);
        NewProject.Start();
    }

    private void CloseNewProject()
    {
        Motion.Vanish(NewProject);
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
            LeaveHome(() => _ = OpenFileAsync(path));
            return;
        }

        Forget(path);
        Home.Refresh(RecentPaths(), OpenName);
        Home.ShowNotice($"Ya no existe: {path}. Se quitó de los recientes.");
    }
}
