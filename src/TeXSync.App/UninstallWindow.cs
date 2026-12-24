using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Distribution;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>Quitar TeXSync, desde Aplicaciones instaladas de Windows (<c>TeXSync.exe --desinstalar</c>).</summary>
internal sealed class UninstallWindow : Window
{
    public const string Option = "--desinstalar";

    public UninstallWindow()
    {
        (Title, SizeToContent, CanResize, WindowStartupLocation) = ("Quitar TeXSync", SizeToContent.WidthAndHeight, false, WindowStartupLocation.CenterScreen);
        var title = new TextBlock { Text = "¿Quitar TeXSync de este equipo?", FontSize = 18, FontWeight = FontWeight.SemiBold };
        var detail = new TextBlock { Text = "Se quitan la app y el LaTeX que descargó. Tus documentos, su historial y tus ajustes se quedan.", MaxWidth = 400, TextWrapping = TextWrapping.Wrap };
        var remove = new Button { Classes = { "accent" }, Content = "Quitar", MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancelar", MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        cancel.Click += (_, _) => Close();
        remove.Click += async (_, _) =>
        {
            remove.IsEnabled = cancel.IsEnabled = false;
            var problem = await Task.Run(Remove);
            if (problem is null)
            {
                Close();
                return;
            }

            (title.Text, detail.Text) = ("No se quitó", problem);
            (remove.Content, remove.IsEnabled, cancel.IsEnabled) = ("Reintentar", true, true);
        };
        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 14,
            Children = { title, detail, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, remove } } },
        };
    }

    /// <summary>Lo quita todo; la carpeta se borra en cuanto se cierre este programa. Devuelve por qué no se pudo, o <c>null</c>.</summary>
    public static string? Remove()
    {
        var installation = new Installation(AppContext.BaseDirectory);
        if (!OperatingSystem.IsWindows() || installation.Version is null)
        {
            return "Esta copia de TeXSync no la puso el instalador: basta con borrar su carpeta.";
        }

        if (installation.Running().Count > 0)
        {
            return "TeXSync está abierto. Guarda lo que tengas pendiente, ciérralo y vuelve a intentarlo.";
        }

        try
        {
            TexEngine.Remove();
            WindowsIntegration.Unregister();
            installation.RemoveOnExit();
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return FileErrors.Explain(exception);
        }
    }
}
