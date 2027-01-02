using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace TeXSync.App;

/// <summary>
/// Barra del título propia: deshacer, nombre del archivo, que se cambia ahí mismo, si está guardado, configuración, exportar y los botones de la
/// ventana. Windows sabe qué es cada parte por su <c>ElementRole</c>, así que arrastrar, el doble clic y los diseños de
/// ajuste sobre Maximizar son los del sistema.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Por debajo de este ancho, la barra deja solo los iconos.</summary>
    private const double NarrowWidth = 1000;

    /// <summary>Por debajo de este, Invitar deja solo su icono, y de <see cref="TightWidth"/>, nada: lo de la derecha no puede llegar a los botones de la ventana.</summary>
    private const double SnugWidth = 1260;

    private const double TightWidth = 820;

    private void BuildTitleBar()
    {
        TitleBar.SizeChanged += (_, e) =>
        {
            TitleBar.Classes.Set("snug", e.NewSize.Width < SnugWidth);
            TitleBar.Classes.Set("narrow", e.NewSize.Width < NarrowWidth);
            TitleBar.Classes.Set("tight", e.NewSize.Width < TightWidth);
            FitName();
        };
        Views.SizeChanged += (_, _) => FitName();
        SaveStateButton.Flyout = new LiveFlyout { Fill = SaveCard, Placement = PlacementMode.BottomEdgeAlignedLeft };
        ExportButton.Click += (_, _) => OpenFilePanel(export: true);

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

    /// <summary>Si el nombre no cabe entero junto a «Guardado», cede ese texto: el icono y su ayuda ya lo dicen.</summary>
    private void FitName()
    {
        // Los márgenes del nombre, y el icono del estado con los suyos.
        const double around = 24;
        const double icon = 42;
        var room = (TitleBar.Bounds.Width - Views.Width - Views.Margin.Left - Views.Margin.Right) / 2;
        var used = NameRow.Bounds.X + ((Control)NameRow.Parent!).Margin.Left;
        TitleBar.Classes.Set("crowded", TitleBar.Bounds.Width > 0 && Letters(DocumentTitleName.Text, 14) + Letters(DocumentTitleExtension.Text, 14) + Letters(SaveStateText.Text, 13) + around + icon > room - used);

        double Letters(string? text, double size) => new TextLayout(text ?? string.Empty, new Typeface(FontFamily, FontStyle.Normal, size == 14 ? FontWeight.SemiBold : FontWeight.Normal), size, null).Width;
    }

    /// <summary>El documento es exactamente lo que hay en su archivo. Uno nuevo o recién sacado de un PDF aún no tiene archivo.</summary>
    private bool IsOnDisk => _hasFile && !Edited;

    private void SyncTitleBar()
    {
        var extension = Path.GetExtension(_name);
        DocumentTitleName.Text = _name[..^extension.Length];
        DocumentTitleExtension.Text = extension;
        var place = _path is null ? _name : Path.GetFullPath(_path);
        ToolTip.SetTip(DocumentTitleName, place);
        ToolTip.SetTip(DocumentTitleExtension, place);

        // Con el autoguardado puesto no hay que hacer nada: solo se dice en qué va.
        var (icon, state, tip) = _saving is { IsCompleted: false } ? ("\ue627", "Guardando", "Se está guardando en el archivo")
            : IsOnDisk ? ("\uf0be", "Guardado", "Todos los cambios están en el archivo")
            : _hasFile && Settings.AutoSave && _pdf is null ? ("\ue627", "Guardando", "Se guarda solo en cuanto dejas de escribir")
            : ("\ue161", "Sin guardar", _hasFile ? "Hay cambios sin guardar (Ctrl+S)" : "Todavía no tiene archivo (Ctrl+S)");
        SaveStateIcon.Text = icon;
        SaveStateText.Text = state;
        AutomationProperties.SetName(SaveStateButton, state);
        ToolTip.SetTip(SaveStateButton, tip);
        FitName();

        var format = DocumentFile.FormatOf(_name, Pages.Document);
        Ribbon.Classes.Set("latex", format == DocumentFile.Latex);
        Ribbon.Classes.Set("slides", format == DocumentFile.PowerPoint);
        if (FilePanel.IsVisible)
        {
            ShowFileCard();
        }
    }

    /// <summary>Dónde está el archivo y cómo se guarda, bajo el estado de la barra.</summary>
    private StackPanel SaveCard()
    {
        var commands = new StackPanel();
        if (!IsOnDisk)
        {
            commands.Children.Add(SettingsControls.Command("\ue161", _hasFile ? "Guardar ahora" : "Guardar", "Ctrl+S", () => Run(() => _ = SaveAsync())));
        }

        commands.Children.Add(SettingsControls.Command("\ue3c9", "Cambiar el nombre", "F2", () => Run(EditName)));
        if (_pdf is null)
        {
            commands.Children.Add(SettingsControls.Command("\ue889", "Historial de cambios", null, () => Run(() => OpenSidePanel(_history))));
        }

        if (_path is not null)
        {
            commands.Children.Add(new Avalonia.Controls.Shapes.Rectangle { Classes = { "rule" }, Margin = new Thickness(0, 6) });
            foreach (var (icon, name, act) in PlaceCommands(() => _path))
            {
                commands.Children.Add(SettingsControls.Command(icon, name, null, () => Run(act)));
            }
        }

        return new StackPanel
        {
            Width = 296,
            Spacing = 12,
            Margin = new Thickness(4),
            Children =
            {
                new StackPanel
                {
                    Spacing = 2,
                    Children = { new TextBlock { Text = _name, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, new TextBlock { Classes = { "detail" }, Text = _path is null ? "Todavía no tiene archivo" : Path.GetDirectoryName(_path), TextWrapping = Avalonia.Media.TextWrapping.Wrap } },
                },
                new Avalonia.Controls.Shapes.Rectangle { Classes = { "rule" } },
                _pdf is null ? SettingsControls.Row("Guardar solo", "Guarda cada cambio en cuanto dejas de escribir", SettingsControls.Switch(Settings.AutoSave, v => Settings.AutoSave = v, "Guardar solo")) : new TextBlock { Classes = { "detail" }, Text = "Un PDF no se guarda solo: usa Ctrl+S cuando termines.", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                commands,
            },
        };

        void Run(Action action)
        {
            SaveStateButton.Flyout!.Hide();
            action();
        }
    }
}
