using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>Las versiones nuevas en la ventana: el aviso de la esquina y el reinicio para ponerlas.</summary>
public sealed partial class MainWindow
{
    private readonly UpdateNotice _updateNotice = new();

    private void BuildUpdates()
    {
        var root = (Panel)SettingsPane.Parent!;
        root.Children.Insert(root.Children.IndexOf(SettingsPane), _updateNotice);
        _updateNotice.Accepted += () =>
        {
            if (Updater.State == UpdateState.Ready)
            {
                RestartToUpdate();
            }
            else
            {
                _ = Updater.DownloadAsync();
                OpenSettings(SettingsView.UpdatesName);
            }
        };
        _updateNotice.Details += () => OpenSettings(SettingsView.UpdatesName);
        SettingsPane.Restart = RestartToUpdate;
        SettingsPane.Browse = Browse;
        SettingsPane.Report = ReportProblem;
        SettingsPane.OpenDocument = () => IsLatex ? new(_file?.Path, _name, _code.Text, _file?.Home) : null;
        SettingsPane.OpenFolder = folder => Browse(new Uri(folder));
        Updater.Changed += _updateNotice.Sync;
        Closed += (_, _) => Updater.Changed -= _updateNotice.Sync;
        _updateNotice.Sync();
    }

    private void RestartToUpdate() => Updater.Restart([.. OpenWindows()]);
}
