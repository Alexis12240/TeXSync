using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;

namespace TeXSync.App;

/// <summary>
/// El buscador de órdenes en la ventana (Ctrl+Mayús+P, o Alt+Q como en Word). Las órdenes salen de los propios botones de la cinta, de Archivo y de la
/// Configuración: un botón nuevo se encuentra sin apuntarlo en ninguna lista.
/// </summary>
public sealed partial class MainWindow
{
    internal CommandFinder CommandSearch => Finder;

    private void BuildCommands()
    {
        foreach (var gesture in new[] { new KeyGesture(Key.P, KeyModifiers.Control | KeyModifiers.Shift), new KeyGesture(Key.Q, KeyModifiers.Alt) })
        {
            KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = new Command(FindCommand) });
        }

        FindCommandButton.Click += (_, _) => FindCommand();
        Finder.Left += FocusText;
        Finder.Refused += command => Status.Text = $"«{command.Name}» ahora no se puede usar: depende de dónde esté el cursor o de lo que esté seleccionado.";
    }

    internal void FindCommand()
    {
        if (Home.IsVisible || FilePanel.IsVisible || NewProject.IsVisible || SettingsPane.IsVisible)
        {
            return;
        }

        SyncRibbon();
        Finder.Open(Commands());
    }

    private IEnumerable<FoundCommand> Commands()
    {
        foreach (var tab in Ribbon.Items.OfType<TabItem>().Where(t => t.IsVisible))
        {
            foreach (var command in In(tab.Content as Control, tab, tab.Header as string ?? string.Empty, folded: null))
            {
                yield return command;
            }
        }

        foreach (var button in new[] { UndoButton, RedoButton, NewButton, OpenButton, SaveButton, SaveAsButton, FileHistoryButton, PrintButton, ExportButton })
        {
            yield return From(button, button == UndoButton || button == RedoButton ? "Barra del título" : "Archivo", () => Press(button));
        }

        foreach (var section in SettingsPane.SectionNames)
        {
            yield return new FoundCommand(section, "Configuración", null, null, true, () => OpenSettings(section));
        }
    }

    /// <summary>Los botones y las listas que se ven en un trozo de la cinta, también los de un grupo recogido.</summary>
    private IEnumerable<FoundCommand> In(ILogical? part, TabItem tab, string place, Button? folded)
    {
        if (part is not Control { IsVisible: true } control)
        {
            yield break;
        }

        switch (control)
        {
            case Button { Tag: DockPanel group } holder:
                foreach (var command in In(group, tab, place, holder))
                {
                    yield return command;
                }

                yield break;
            case RepeatButton:
                yield break;
            case Button or ComboBox:
                if (NameOf(control) is { Length: > 0 })
                {
                    yield return From(control, place, () => Use(control, tab, folded));
                }

                yield break;
            case DockPanel when control.Classes.Contains("group") && control.GetLogicalChildren().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("groupName"))?.Text is { } name:
                place = $"{place} › {name}";
                break;
        }

        foreach (var command in control.GetLogicalChildren().SelectMany(child => In(child, tab, place, folded)))
        {
            yield return command;
        }
    }

    private static FoundCommand From(Control control, string place, Action run)
    {
        var tip = ToolTip.GetTip(control) as string;
        return new FoundCommand(NameOf(control), place, tip, tip is not null && Shortcut().Match(tip) is { Success: true } keys ? keys.Groups[1].Value : null, control.IsEnabled, run);
    }

    /// <summary>El nombre que dice su ayuda, que es el más completo («Aumentar sangría»); si no, lo que tiene escrito.</summary>
    private static string NameOf(Control control)
    {
        var written = AutomationProperties.GetName(control) is { Length: > 0 } own ? own
            : string.Join(' ', control.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("label") || t.Classes.Contains("text")).Select(t => t.Text));
        if (written.Length == 0 && control is ContentControl { Content: string text })
        {
            written = text;
        }

        if (written.Length == 0 && ToolTip.GetTip(control) is string tip)
        {
            written = tip.Split([":", " (", ". "], StringSplitOptions.None)[0];
        }

        return Blanks().Replace(written, " ").Trim();
    }

    /// <summary>Pulsa un botón de la cinta. Si abre un menú o es una lista, primero lleva a su pestaña, para que salga de su sitio.</summary>
    private void Use(Control control, TabItem tab, Button? folded)
    {
        if (control is Button { Flyout: null } button)
        {
            Press(button);
            return;
        }

        Ribbon.SelectedItem = tab;
        OpenRibbon(true);
        UpdateLayout();
        folded?.Flyout?.ShowAt(folded);
        Dispatcher.UIThread.Post(() =>
        {
            control.BringIntoView();
            switch (control)
            {
                case Button opens:
                    Press(opens);
                    break;
                case ComboBox list:
                    list.Focus();
                    list.IsDropDownOpen = true;
                    break;
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Lo mismo que un clic: también enciende o apaga el que se queda pulsado.</summary>
    private static void Press(Button button)
    {
        switch (ControlAutomationPeer.CreatePeerForElement(button))
        {
            case IToggleProvider toggle:
                toggle.Toggle();
                break;
            case IInvokeProvider invoke:
                invoke.Invoke();
                break;
        }
    }

    [GeneratedRegex(@"\(((?:Ctrl|Alt|Mayús|F\d)[^)]*)\)")]
    private static partial Regex Shortcut();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Blanks();
}
