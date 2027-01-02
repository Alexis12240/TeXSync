using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>La configuración en la ventana: su menú rápido, la completa y lo que cada ajuste cambia aquí.</summary>
public sealed partial class MainWindow
{
    /// <summary>Tamaño de la cinta con los botones compactos.</summary>
    private const double CompactScale = 0.88;

    private readonly Popup _selectionBar = new() { Placement = PlacementMode.Pointer, VerticalOffset = -54, HorizontalOffset = 8, IsLightDismissEnabled = false, WindowManagerAddShadowHint = false };

    private void BuildSettings()
    {
        SettingsButton.Flyout = QuickSettings();
        Home.SettingsButton.Flyout = QuickSettings();
        SettingsPane.Closed = () =>
        {
            if (Main.IsVisible)
            {
                FocusText();
            }
            else if (Home.IsVisible)
            {
                Home.SettingsButton.Focus();
            }
        };
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Control), Command = new Command(() => OpenSettings()) });
        BuildSelectionBar();
        Settings.Changed += ApplySetting;
        AppTheme.Follow(this, () => ApplySetting(nameof(Settings.DarkPage)));
        Closed += (_, _) => Settings.Changed -= ApplySetting;
        foreach (var key in new[] { nameof(Settings.DarkPage), nameof(Settings.Compact), nameof(Settings.MovingCurve), nameof(Settings.Ribbon), nameof(Settings.LinkSides), nameof(Settings.SpeakerNotes), nameof(Settings.CodeFont), nameof(Settings.CodeSize), nameof(Settings.Spelling), nameof(Settings.AutoCorrect), nameof(Settings.Compile) })
        {
            ApplySetting(key);
        }

        ThemeButton.Flyout = new LiveFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft, Fill = () => new StackPanel { Width = 336, Spacing = 14, Margin = new Thickness(4), Children = { SettingsControls.Themes(large: false), SettingsControls.Accents() } } };
    }

    /// <summary>Lo que más se cambia, a un clic; el resto está en la configuración completa.</summary>
    private LiveFlyout QuickSettings()
    {
        var flyout = new LiveFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Fill = () => new StackPanel
            {
                Width = 336,
                Spacing = 14,
                Margin = new Thickness(4),
                Children =
                {
                    Labelled("Tema", SettingsControls.Themes(large: false)),
                    Labelled("Color de la app", SettingsControls.Accents()),
                    SettingsControls.Row("Oscurecer también la hoja", "Solo con los temas oscuros", SettingsControls.Switch(Settings.DarkPage, v => Settings.DarkPage = v, "Oscurecer también la hoja")),
                    Labelled("Cinta", SettingsControls.RibbonShape()),
                    Labelled("Tamaño de los botones", SettingsControls.Density()),
                    new Avalonia.Controls.Shapes.Rectangle { Classes = { "rule" } },
                    new StackPanel
                    {
                        Children = { SettingsControls.Command("\ue429", "Toda la configuración", "Ctrl+,", () => OpenSettings()), SettingsControls.Command("\ue312", "Atajos del teclado", null, () => OpenSettings("Atajos")), new ContentControl { IsVisible = FaultReports.AreSetUp, HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = SettingsControls.Command("\ue868", "Reportar un problema", null, ReportProblem) } },
                    },
                },
            },
        };
        return flyout;

        static StackPanel Labelled(string text, Control control) => new() { Spacing = 7, Children = { new TextBlock { Classes = { "detail" }, Text = text }, control } };
    }

    internal void OpenSettings(string section = "Apariencia")
    {
        SettingsButton.Flyout!.Hide();
        Home.SettingsButton.Flyout!.Hide();
        SettingsPane.Open(section);
    }

    private void ApplySetting(string key)
    {
        switch (key)
        {
            case nameof(Settings.DarkPage):
                Pages.Paper = _side.Paper = Settings.DarkPage && AppTheme.Current.IsDark ? AppTheme.Current.Paper : null;
                break;
            case nameof(Settings.Compact):
                RibbonScale.LayoutTransform = Settings.Compact ? new ScaleTransform(CompactScale, CompactScale) : null;
                break;
            case nameof(Settings.MovingCurve):
                Home.Dome.Moves = Curtain.Moves = Tide.Moves = Settings.MovingCurve;
                break;
            case nameof(Settings.Ribbon):
                SetRibbon(Settings.Ribbon);
                break;
            case nameof(Settings.LinkSides):
                LinkSidesButton.IsChecked = Settings.LinkSides;
                break;
            case nameof(Settings.SpeakerNotes):
                NotesButton.IsChecked = Settings.SpeakerNotes;
                ShowNotes();
                break;
            case nameof(Settings.CodeFont) or nameof(Settings.CodeSize):
                _code.LetterFamily = CodeLetter;
                _code.LetterSize = Settings.CodeSize;
                break;
            case nameof(Settings.CodeLevels) or nameof(Settings.CodeGuides) or nameof(Settings.CodePalette) or nameof(Settings.CodeOwnColors):
                _code.Recolor();
                _versionCode?.Recolor();
                break;
            case nameof(Settings.Check) or nameof(Settings.CheckSuggestions) or nameof(Settings.CheckWithTex):
                CheckCode();
                break;
            case nameof(Settings.Files):
                ShowFiles();
                break;
            case nameof(Settings.Spelling):
                Pages.LanguageOf = Spelling.LanguageOf;
                Pages.FindMisspellings = Settings.Spelling ? Spelling.Find : null;
                break;
            case var rule when Corrections.Keys.Contains(rule):
                Pages.Corrections = Corrections.Rules;
                break;
            case nameof(Settings.Compile):
                AutoCompileButton.IsChecked = Settings.Compile;
                break;
            case nameof(Settings.AutoSave):
                AutoSaveButton.IsChecked = Settings.AutoSave;
                ScheduleAutoSave();
                SyncTitleBar();
                break;
        }
    }

    /// <summary>La letra elegida para el código; <c>null</c>, la de TeXSync.</summary>
    private static Avalonia.Media.FontFamily? CodeLetter => Settings.CodeFont == "OpenMono" ? null : OfficeFonts.Family(Settings.CodeFont);

    // La barra que aparece junto al texto seleccionado, como la de Word.

    private void BuildSelectionBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        AddButton("\ue238", "Negrita (Ctrl+B)", () => Pages.ToggleFormat(Model.FormatToggle.Bold));
        AddButton("\ue23f", "Cursiva (Ctrl+I)", () => Pages.ToggleFormat(Model.FormatToggle.Italic));
        AddButton("\ue249", "Subrayado (Ctrl+U)", () => Pages.ToggleFormat(Model.FormatToggle.Underline));
        AddButton("\uf82b", "Resaltar", () => Pages.SetHighlight(_highlight));
        AddButton("\ue0b9", "Comentar (Ctrl+Alt+M)", NewComment);
        _selectionBar.Child = new Border { Classes = { "selectionBar" }, Child = row };
        Desk.Children.Add(_selectionBar);

        Pages.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            // La selección se cierra al soltar: se mira después.
            if (Settings.SelectionBar && e.InitialPressMouseButton == MouseButton.Left)
            {
                Dispatcher.UIThread.Post(() => _selectionBar.IsOpen = Pages.SelectedText() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text), DispatcherPriority.Input);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Pages.AddHandler(PointerPressedEvent, (_, _) => _selectionBar.IsOpen = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        Pages.AddHandler(KeyDownEvent, (_, _) => _selectionBar.IsOpen = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        Pages.Scrolled += (_, _) => _selectionBar.IsOpen = false;
        Deactivated += (_, _) => _selectionBar.IsOpen = false;

        void AddButton(string icon, string tip, Action action)
        {
            var button = new Button { Classes = { "ribbon" }, Focusable = false, Content = new TextBlock { Classes = { "icon" }, Text = icon } };
            ToolTip.SetTip(button, tip);
            Avalonia.Automation.AutomationProperties.SetName(button, tip);
            button.Click += (_, _) =>
            {
                _selectionBar.IsOpen = false;
                Act(action);
            };
            row.Children.Add(button);
        }
    }

    /// <summary>En una pantalla pequeña o muy ampliada, la ventana se abre más pequeña: centrada, su barra quedaría fuera por arriba.</summary>
    private void FitScreen()
    {
        const double Air = 16;
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is { Scaling: > 0 and var scale, WorkingArea: { Width: > 0, Height: > 0 } area })
        {
            Width = Math.Max(MinWidth, Math.Min(Width, (area.Width / scale) - Air));
            Height = Math.Max(MinHeight, Math.Min(Height, (area.Height / scale) - Air));
        }
    }

    // El nombre del documento, que se cambia en la barra.

    private void BuildName()
    {
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F2), Command = new Command(EditName) });
        DocumentTitleName.GotFocus += (_, _) => Dispatcher.UIThread.Post(DocumentTitleName.SelectAll);
        DocumentTitleName.LostFocus += (_, _) => Rename(DocumentTitleName.Text);
        DocumentTitleName.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                SyncTitleBar();
            }

            if (e.Key is Key.Enter or Key.Escape)
            {
                FocusText();
                e.Handled = true;
            }
        };
        DocumentTitleName.TextChanged += (_, _) =>
        {
            if (DocumentTitleName.IsFocused && DocumentTitleName.Text is { } text && string.Concat(text.Where(c => !"\\/:*?\"<>|".Contains(c, StringComparison.Ordinal))) is var clean && clean != text)
            {
                DocumentTitleName.Text = clean;
                Status.Text = "Un nombre no puede llevar \\ / : * ? \" < > |";
            }
        };
    }

    private void EditName()
    {
        if (Main.IsVisible && HasContent)
        {
            DocumentTitleName.Focus();
        }
    }

    /// <summary>Cambia el nombre del documento y, si tiene archivo, también el del archivo, en su misma carpeta.</summary>
    internal void Rename(string? text)
    {
        var name = text?.Trim().TrimEnd('.') ?? string.Empty;
        var extension = Path.GetExtension(_name);
        if (name.Length == 0 || name + extension == _name || !HasContent)
        {
            SyncTitleBar();
            return;
        }

        if (_path is { } path)
        {
            var target = Path.Combine(Path.GetDirectoryName(path)!, name + extension);
            try
            {
                // Solo cambian las mayúsculas: es el mismo archivo.
                if (File.Exists(target) && !string.Equals(target, path, StringComparison.OrdinalIgnoreCase))
                {
                    Status.Text = $"No se cambió el nombre: ya hay un archivo {name}{extension} en esa carpeta.";
                    SyncTitleBar();
                    return;
                }

                _saving?.Wait();
                if (_file is { } file)
                {
                    file.Move(target);
                }
                else
                {
                    File.Move(path, target);
                }

                Forget(path);
                Remember(target);
                _path = target;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Status.Text = $"No se cambió el nombre: {FileErrors.Explain(exception, path)}";
                SyncTitleBar();
                return;
            }
        }

        _name = name + extension;
        ShowStatus();
        Status.Text = $"Ahora se llama {_name}";
    }
}
