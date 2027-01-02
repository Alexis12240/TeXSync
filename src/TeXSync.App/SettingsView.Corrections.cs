using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace TeXSync.App;

/// <summary>Configuración › Escritura › Autocorrección: cada regla con su interruptor y la lista de palabras propias.</summary>
internal sealed partial class SettingsView
{
    private static void FillCorrections(StackPanel group)
    {
        group.Children.Clear();
        Toggle(group, "Corregir mientras escribes", "Ctrl+Z justo después deshace solo la corrección", Settings.AutoCorrect, v =>
        {
            Settings.AutoCorrect = v;
            FillCorrections(group);
            ((group.Children[0] as Border)?.Child as Grid)?.Children.OfType<ToggleSwitch>().FirstOrDefault()?.Focus();
        });
        if (!Settings.AutoCorrect)
        {
            return;
        }

        Toggle(group, "Mayúscula al empezar una frase", null, Settings.CorrectCapitals, v => Settings.CorrectCapitals = v);
        Toggle(group, "Comillas tipográficas", "\"así\" pasa a “así”", Settings.CorrectQuotes, v => Settings.CorrectQuotes = v);
        Toggle(group, "Rayas y guiones largos", "«uno--dos» pasa a «uno—dos», y «10 - 20» a «10 – 20»", Settings.CorrectDashes, v => Settings.CorrectDashes = v);
        Toggle(group, "Símbolos y flechas", "(c) pasa a ©, (tm) a ™, y un guion con > a una flecha", Settings.CorrectSymbols, v => Settings.CorrectSymbols = v);
        Toggle(group, "Listas automáticas", "«1. » o «- » al empezar un párrafo", Settings.CorrectLists, v => Settings.CorrectLists = v);
        Add(group, Words());
    }

    /// <summary>Las palabras propias: una fila para añadir y, debajo, las que ya hay.</summary>
    private static StackPanel Words()
    {
        var from = Field("Al escribir", "qeu");
        var to = Field("Se cambia por", "que");
        var add = new Button { Classes = { "quiet" }, Content = "Añadir", IsEnabled = false };
        var list = new StackPanel { Spacing = 2 };
        from.TextChanged += (_, _) => add.IsEnabled = Corrections.IsWord(from.Text) && !string.IsNullOrWhiteSpace(to.Text);
        to.TextChanged += (_, _) => add.IsEnabled = Corrections.IsWord(from.Text) && !string.IsNullOrWhiteSpace(to.Text);
        add.Click += (_, _) => Save();
        foreach (var box in new[] { from, to })
        {
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && add.IsEnabled)
                {
                    Save();
                    e.Handled = true;
                }
            };
        }

        Show();
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel { Spacing = 2, Children = { new TextBlock { Text = "Tus palabras", FontSize = 14.5 }, new TextBlock { Classes = { "detail" }, Text = "Erratas que repites o abreviaturas tuyas. Se cambian al terminar la palabra", TextWrapping = Avalonia.Media.TextWrapping.Wrap } } },
                new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { from, to, add } },
                list,
            },
        };

        void Save()
        {
            Corrections.Add(from.Text!, to.Text!);
            (from.Text, to.Text) = (string.Empty, string.Empty);
            Show();
            from.Focus();
        }

        void Show()
        {
            list.Children.Clear();
            foreach (var (word, by) in Corrections.Words)
            {
                var remove = new Button { Classes = { "line" }, Padding = new Thickness(6), Content = new TextBlock { Classes = { "icon" }, Text = "\ue5cd" } };
                AutomationProperties.SetName(remove, $"Quitar {word}");
                ToolTip.SetTip(remove, "Quitar");
                remove.Click += (_, _) =>
                {
                    Corrections.Remove(word);
                    Show();
                };
                list.Children.Add(SettingsControls.Row($"{word}  →  {by}", null, remove));
            }
        }

        static TextBox Field(string name, string sample)
        {
            var box = new TextBox { PlaceholderText = $"{name}: {sample}", Width = 210, MaxLength = 120, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(box, name);
            return box;
        }
    }
}
