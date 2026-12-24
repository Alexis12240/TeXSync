using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TeXSync.App;

/// <summary>
/// Barra del título propia: deshacer, nombre del archivo, si está guardado, configuración, exportar y los botones de la
/// ventana. Windows sabe qué es cada parte por su <c>ElementRole</c>, así que arrastrar, el doble clic y los diseños de
/// ajuste sobre Maximizar son los del sistema.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Por debajo de este ancho, la barra deja solo los iconos.</summary>
    private const double NarrowWidth = 1000;

    private void BuildTitleBar()
    {
        TitleBar.SizeChanged += (_, e) => TitleBar.Classes.Set("narrow", e.NewSize.Width < NarrowWidth);
        SaveStateButton.Click += async (_, _) =>
        {
            if (!IsOnDisk)
            {
                await SaveAsync();
            }

            Pages.Focus();
        };
        ExportButton.Click += (_, _) => OpenFilePanel(export: true);

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) => FillSettings(menu);
        SettingsButton.Flyout = menu;

        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        CloseButton.Click += (_, _) => Close();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                var maximized = WindowState == WindowState.Maximized;
                MaximizeIcon.Text = maximized ? "\ue3e0" : "\ue3c6";
                AutomationProperties.SetName(MaximizeButton, maximized ? "Restaurar" : "Maximizar");
            }
        };
    }

    /// <summary>El documento es exactamente lo que hay en su archivo. Uno nuevo o recién sacado de un PDF aún no tiene archivo.</summary>
    private bool IsOnDisk => _hasFile && !Edited;

    private void SyncTitleBar()
    {
        var extension = Path.GetExtension(_name);
        DocumentTitleName.Text = _name[..^extension.Length];
        DocumentTitleExtension.Text = extension;
        ToolTip.SetTip(DocumentTitle, _path ?? _name);

        var state = IsOnDisk ? "Guardado" : "Sin guardar";
        SaveStateIcon.Text = IsOnDisk ? "\uf0be" : "\ue161";
        SaveStateText.Text = state;
        AutomationProperties.SetName(SaveStateButton, IsOnDisk ? state : $"{state}. Guardar ahora");
        ToolTip.SetTip(SaveStateButton, IsOnDisk ? "Todos los cambios están en el archivo" : _hasFile ? "Hay cambios sin guardar. Pulsa para guardarlos (Ctrl+S)" : "Todavía no tiene archivo. Pulsa para guardarlo (Ctrl+S)");

        var format = DocumentFile.FormatOf(_name, Pages.Document);
        Ribbon.Classes.Set("latex", format == DocumentFile.Latex);
        Ribbon.Classes.Set("slides", format == DocumentFile.PowerPoint);
        if (FilePanel.IsVisible)
        {
            ShowFileCard();
        }
    }

    /// <summary>Lo que ya se puede configurar: el tema y el autoguardado.</summary>
    private void FillSettings(MenuFlyout menu)
    {
        menu.Items.Clear();
        menu.Items.Add(Heading("Tema"));
        foreach (var theme in AppTheme.All)
        {
            var item = new MenuItem { Header = theme.Name, ToggleType = MenuItemToggleType.Radio, IsChecked = theme == AppTheme.Current };
            item.Click += (_, _) => theme.Choose(Application.Current!);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var save = new MenuItem { Header = "Autoguardado", ToggleType = MenuItemToggleType.CheckBox, IsChecked = AutoSaveButton.IsChecked == true };
        save.Click += (_, _) => AutoSaveButton.IsChecked = AutoSaveButton.IsChecked != true;
        menu.Items.Add(save);
    }
}
