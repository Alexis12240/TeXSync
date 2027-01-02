using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TeXSync.Collaboration;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Editar en equipo un documento de LaTeX: invitar o entrar con un código, y ver a los demás. Lo que se comparte es el código; lo que
/// se cambia en las páginas se escribe en él, como siempre. Cada quien tiene su copia y la guarda donde quiera.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Cada cuánto se cuenta, como mucho, dónde está la flechita, y cuánto después de pararse se repite, por si se perdió.</summary>
    private const int GlanceEvery = 40;
    private const int GlanceAgain = 400;

    private readonly DispatcherTimer _glanceTimer = new();
    private readonly StackPanel _teamCard = new() { Width = 330, Spacing = 12, Margin = new Thickness(4) };

    private readonly StackPanel _joinCard = new() { Width = 330, Margin = new Thickness(4) };

    /// <summary>El equipo del documento de esta ventana.</summary>
    private Team? _team;

    /// <summary>El equipo al que se está entrando.</summary>
    private Team? _joining;

    /// <summary>Lo último que cambió en el código lo escribió otra persona.</summary>
    private bool _byOthers;

    private Point? _pointer;
    private Glance _told;
    private bool _wasOffline;
    private string? _teamNotice;

    /// <summary>Por qué no se pudo entrar la última vez.</summary>
    internal string? NotEntered { get; private set; }

    /// <summary>Si al invitar se deja entrar también por la web, desde redes que no dejan pasar nada directo.</summary>
    private bool _webDoor = true;

    internal Team? OpenTeam => _team;

    internal TeamLayer OtherPeople => Others;

    private void BuildTeam()
    {
        InviteButton.Flyout = new LiveFlyout { Fill = () => Filled(_teamCard), Placement = PlacementMode.BottomEdgeAlignedRight };
        Home.JoinButton.Flyout = new LiveFlyout { Fill = () => Filled(_joinCard), Placement = PlacementMode.BottomEdgeAlignedRight };
        Desk.AddHandler(PointerMovedEvent, (_, e) => PointAt(e.GetPosition(Desk)), RoutingStrategies.Tunnel, handledEventsToo: true);
        Desk.PointerExited += (_, _) => PointAt(null);
        Desk.AddHandler(KeyDownEvent, (_, e) =>
        {
            // Deshacer es solo lo propio, se escriba en el código o en las páginas.
            if (_team is null || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Key is not (Key.Z or Key.Y))
            {
                return;
            }

            e.Handled = true;
            ReplayTeam(redo: e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }, RoutingStrategies.Tunnel);
        _glanceTimer.Tick += (_, _) => TellGlance();
        _code.CaretMoved += (_, _) => GlanceSoon();
        _code.Scrolled += (_, _) => Others.Refresh();
        _code.TextShown += (_, _) => Others.Refresh();
        _code.SizeChanged += (_, _) => Others.Refresh();
        Pages.Scrolled += (_, _) => Others.Refresh();
        Pages.ZoomChanged += (_, _) => Others.Refresh();
        Pages.SizeChanged += (_, _) => Others.Refresh();
        Others.GoTo = GoToPerson;
        Closed += (_, _) =>
        {
            // Que el módem cierre lo que abrió, aunque TeXSync se vaya a cerrar.
            var asked = _team is { IsHost: true } && _webDoor;
            var leaving = LeaveTeam();
            if (asked)
            {
                leaving.Wait(TimeSpan.FromSeconds(3));
            }

            StopJoining();
        };
    }

    /// <summary>Deshace o rehace lo propio.</summary>
    private void ReplayTeam(bool redo)
    {
        ShareNow();
        if (redo)
        {
            _code.Redo();
        }
        else
        {
            _code.Undo();
        }

        FlushCode();
    }

    /// <summary>Abre el documento de esta ventana a otras personas.</summary>
    internal async Task InviteAsync()
    {
        FlushCode();
        ShowCode();
        var team = new Team(Author, _name, _code.Text, action => Dispatcher.UIThread.Post(action));
        Adopt(team);
        await team.StartAsync(_webDoor);
        FillTeamCard();
    }

    /// <summary>Entra al documento de otra persona con su código. Se abre cuando llega.</summary>
    /// <returns>Falso si no es un código.</returns>
    internal async Task<bool> JoinAsync(string code)
    {
        if (Invitation.Read(code) is not { Reply: false })
        {
            return false;
        }

        StopJoining();
        NotEntered = null;
        var team = new Team(Author, string.Empty, null, action => Dispatcher.UIThread.Post(action));
        _joining = team;
        team.Entered += () =>
        {
            if (_joining == team)
            {
                _joining = null;
                OpenShared(team);
            }
        };
        team.Ended += why =>
        {
            if (_joining == team)
            {
                StopJoining();
                NotEntered = why switch
                {
                    Farewell.Locked => "Quien te invitó ya no deja entrar a más personas. Pídele que abra la entrada.",
                    Farewell.Full => "Ese documento ya tiene a todas las personas que caben.",
                    _ => "Quien te invitó cerró la edición en equipo. Pídele otro código.",
                };
                FillTeamCard();
            }
        };
        FillTeamCard();
        var starting = team.StartAsync();
        team.Use(code);
        await starting;
        if (_joining == team)
        {
            FillTeamCard();
        }

        return true;
    }

    /// <summary>Enseña el documento que llegó, como uno nuevo de quien entra: se guarda solo en sus proyectos.</summary>
    private void OpenShared(Team team)
    {
        InviteButton.Flyout?.Hide();
        Home.JoinButton.Flyout?.Hide();
        var name = string.Concat(Path.GetFileNameWithoutExtension(team.Title.Split('/', '\\')[^1]).Where(c => !char.IsControl(c) && !":*?\"<>|".Contains(c, StringComparison.Ordinal))).Trim('.', ' ');
        name = (name.Length > 0 ? name : "Documento en equipo") + DocumentFile.Latex;
        var window = FreeWindow();
        window.Show(DocumentFile.Load(Encoding.UTF8.GetBytes(team.Text.ToString()), name, null), null, name);
        window._isBlank = true;
        window._saved = null; // Aún no está en ningún archivo.
        window.Adopt(team);
        window.ScheduleAutoSave();
        window.Activate();
    }

    /// <summary>Esta ventana pasa a editarse con ese equipo.</summary>
    private void Adopt(Team team)
    {
        _team = team;
        _code.Share(team);
        _code.Agree(_code.Text);
        Others.Start(_code, Pages, team.Text.Find);
        team.Changing += ShareNow;
        team.Changed += TakeOthers;
        team.Glanced += Others.Look;
        team.PeopleChanged += SyncTeam;
        team.Ended += why =>
        {
            var host = team.People.FirstOrDefault(p => p.Id == 0)?.Name ?? "Quien invitó";
            _ = LeaveTeam();
            ShowBanner("\ue88e", why == Farewell.Removed ? $"{host} te sacó de la edición en equipo. " : $"{host} cerró la edición en equipo. ", "Tienes todo lo que escribieron, y esta copia es tuya.", "Entendido", () => Banner.IsVisible = false);
        };
        SyncTeam();
        GlanceSoon();
    }

    private Task LeaveTeam()
    {
        if (_team is not { } team)
        {
            return Task.CompletedTask;
        }

        ShareNow();
        _team = null;
        _byOthers = _wasOffline = false;
        _glanceTimer.Stop();
        _code.Share(null);
        Others.Stop();
        SyncTeam();
        return team.DisposeAsync().AsTask();
    }

    private void StopJoining()
    {
        var joining = _joining;
        _joining = null;
        _ = joining?.DisposeAsync().AsTask();
    }

    private void TakeOthers(IReadOnlyList<Splice> changes)
    {
        _byOthers = true;
        _code.Receive(changes);
        CodeChanged();
    }

    /// <summary>Lo que cambió en las páginas y el código aún no tiene pasa a él, y de ahí a los demás.</summary>
    private void ShareNow()
    {
        if (_team is null || !IsLatex || Pages.Document is not { } document || ReferenceEquals(document, _coded))
        {
            return;
        }

        if (_codePending)
        {
            SharePages();
        }
        else
        {
            ShowCode();
        }
    }

    /// <summary>
    /// Lo mismo cuando, además, el código trae algo que las páginas no tienen: se escribe en él solo lo que cambió en ellas y se vuelve
    /// a leer, para que las dos cosas queden.
    /// </summary>
    private void SharePages()
    {
        if (_team is null || !_codePending || !IsLatex || Pages.Document is not { } document || ReferenceEquals(document, _coded))
        {
            return;
        }

        (var text, _newFigures, _) = LatexCode.With(document, _file?.DocumentPath, DocumentFile.Painter);
        _code.Merge(Pages.EndsInSpace ? _code.WithoutLastSpace(text) : text);
        _coded = document;
        ReadCode();
    }

    /// <summary>Cuántos bloques puso otra persona antes de donde se escribe en las páginas.</summary>
    private int MovedBlocks(Document read)
    {
        if (Pages.CaretBlock is not { } block || OffsetOf(block) is not { } offset || BlockAt(offset) is not { } before || BlockAt(LatexCode.BlockStarts(read), _code.Since(offset)) is not { } after)
        {
            return 0;
        }

        return after - before;
    }

    // ---- Las flechitas ----

    private void PointAt(Point? point)
    {
        _pointer = point;
        GlanceSoon();
    }

    private void GlanceSoon()
    {
        if (_team is not null && _glanceTimer.Interval != TimeSpan.FromMilliseconds(GlanceEvery))
        {
            _glanceTimer.Stop();
            _glanceTimer.Interval = TimeSpan.FromMilliseconds(GlanceEvery);
        }

        _glanceTimer.IsEnabled = _team is not null;
    }

    private void TellGlance()
    {
        _glanceTimer.Stop();
        if (_team is not { } team)
        {
            return;
        }

        var glance = Glimpse(team);
        var again = _glanceTimer.Interval != TimeSpan.FromMilliseconds(GlanceEvery);
        if (glance != _told || again)
        {
            team.Show(_told = glance);
        }

        if (!again)
        {
            _glanceTimer.Interval = TimeSpan.FromMilliseconds(GlanceAgain);
            _glanceTimer.Start();
        }
    }

    private Glance Glimpse(Team team)
    {
        CharId? caret = OnScreen(_code) && _inCode ? team.Text.Mark(_code.Caret) : null;
        CharId? anchor = caret is null ? null : team.Text.Mark(_code.Anchor);
        if (_pointer is { } point)
        {
            if (OnScreen(_code) && Desk.TranslatePoint(point, _code) is { } inCode && _code.SpotAt(inCode) is { } spot)
            {
                return new Glance(Side.Code, 0, team.Text.Mark(spot.Offset), (float)spot.Away.X, (float)spot.Away.Y, caret, anchor);
            }

            if (OnScreen(Pages) && Desk.TranslatePoint(point, Pages) is { } inPages && new Rect(Pages.Bounds.Size).Contains(inPages) && Pages.SpotAt(inPages) is { } place)
            {
                return new Glance(Side.Pages, place.Page, CharId.None, (float)place.Spot.X, (float)place.Spot.Y, caret, anchor);
            }
        }

        return new Glance(Side.None, 0, CharId.None, 0, 0, caret, anchor);
    }

    private void GoToPerson(byte id)
    {
        if (_team is not { } team || Others.LastOf(id) is not { } glance)
        {
            return;
        }

        if (glance.Side == Side.Pages && OnScreen(Pages))
        {
            Pages.ShowSpot(glance.Page, new Point(glance.X, glance.Y));
        }
        else if (team.Text.Find(glance.Side == Side.Code ? glance.Near : glance.Caret ?? CharId.None) is { } offset)
        {
            _code.Reveal(offset);
        }
    }

    // ---- La barra y su cuadro ----

    /// <summary>Quién está, en la barra del título, y si se perdió o volvió la conexión.</summary>
    private void SyncTeam()
    {
        var team = _team;
        Others.Keep(team?.People ?? []);
        var offline = team?.Offline == true;
        if (offline != _wasOffline)
        {
            _teamNotice = offline ? null : "Todo se juntó";
            if (!offline)
            {
                DispatcherTimer.RunOnce(() =>
                {
                    _teamNotice = null;
                    SyncTeam();
                }, TimeSpan.FromSeconds(4));
            }

            _wasOffline = offline;
        }

        TeamFaces.Children.Clear();
        foreach (var person in (team?.People ?? []).Where(p => p.Id != team!.Me).Take(4))
        {
            TeamFaces.Children.Add(FaceOf(person, 24, dim: offline || !person.Connected));
        }

        TeamFaces.IsVisible = TeamFaces.Children.Count > 0;
        InviteIcon.IsVisible = !TeamFaces.IsVisible || offline || _teamNotice is not null;
        InviteIcon.Text = offline ? "\ue2c1" : _teamNotice is not null ? "\ue86c" : "\uea4d";
        InviteText.Text = offline ? "Sin conexión" : _teamNotice ?? (team is null ? "Invitar" : "En equipo");
        var tip = offline ? "Sin conexión. Sigue escribiendo: al volver se junta todo" : team is null ? "Editar en equipo" : "Quién está editando";
        ToolTip.SetTip(InviteButton, tip);
        AutomationProperties.SetName(InviteButton, tip);
        FillTeamCard();
    }

    private static Avalonia.Controls.Border FaceOf(Person person, double size, bool dim) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = new SolidColorBrush(TeamLayer.ColorOf(person.Id)),
        BorderBrush = Brushes.White,
        BorderThickness = new Thickness(1.5),
        Opacity = dim ? 0.45 : 1,
        Child = new TextBlock { Text = person.Name.Length > 0 ? person.Name[..1].ToUpperInvariant() : "?", Foreground = Brushes.White, FontSize = size * 0.46, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    private StackPanel Filled(StackPanel card)
    {
        FillTeamCard();
        return card;
    }

    private void FillTeamCard()
    {
        _joinCard.Children.Clear();
        _joinCard.Children.Add(JoinBox());
        _teamCard.Children.Clear();
        if (_team is { } team)
        {
            FillPeople(team);
            return;
        }

        Say("Editar en equipo", IsLatex && _pdf is null
            ? "Escriban los dos a la vez y vean la flechita del otro. Va directo entre los equipos, sin pasar por ningún servicio."
            : "Por ahora solo se edita en equipo un documento de LaTeX. Aquí puedes entrar al de otra persona.");
        if (IsLatex && _pdf is null)
        {
            _teamCard.Children.Add(SettingsControls.Row("Entrar también por la web", "Para quien esté en una red que solo deja navegar, como en algunas escuelas. Tu módem recibe conexiones mientras compartes.", SettingsControls.Switch(_webDoor, v => _webDoor = v, "Entrar también por la web")));
            _teamCard.Children.Add(TeamAction("Invitar a este documento", () => _ = InviteAsync()));
        }

        _teamCard.Children.Add(JoinBox());
    }

    /// <summary>Donde se pega el código de otra persona; también sale en el inicio.</summary>
    private StackPanel JoinBox()
    {
        if (_joining is { } joining)
        {
            var waiting = new StackPanel { Spacing = 10 };
            waiting.Children.Add(Small("Buscando a quien te invitó..."));
            if (joining.Code.Length > 0)
            {
                waiting.Children.Add(Small("Si en unos segundos no abre, mándale esta respuesta para que la pegue en su cuadro de equipo:"));
                waiting.Children.Add(CodeToSend(joining.Code, "Copiar la respuesta"));
                waiting.Children.Add(Small("Si así tampoco, esta red no deja conectarse. Prueba con los datos del celular."));
            }

            waiting.Children.Add(TeamAction("Dejar de buscar", () =>
            {
                StopJoining();
                FillTeamCard();
                Home.JoinButton.Flyout?.Hide();
            }, accent: false));
            return waiting;
        }

        var box = CodeBox("Entrar con un código", "Pega el código que te mandaron", "Entrar", JoinAsync);
        if (NotEntered is { } refused)
        {
            box.Children.Add(Small(refused));
        }

        return box;
    }

    private void FillPeople(Team team)
    {
        Say(team.IsHost ? "Tu documento, en equipo" : "En equipo", team.Offline
            ? "Se perdió la conexión. Sigue escribiendo: se intenta volver sola y al volver se junta todo."
            : !team.Admits ? "La entrada está cerrada: nadie más puede entrar con el código."
            : team.People.Length < 2 ? "Manda este código a quien quieras que entre. Quien lo tenga puede entrar mientras esto siga abierto." : string.Empty);
        foreach (var person in team.People)
        {
            var row = new DockPanel();
            if (person.Id != team.Me)
            {
                if (team.IsHost)
                {
                    var remove = new Button { Classes = { "side" }, Content = "Sacar" };
                    ToolTip.SetTip(remove, "Deja de recibir y de mandar cambios, y se queda con su copia");
                    AutomationProperties.SetName(remove, $"Sacar a {person.Name}");
                    remove.Click += (_, _) => team.Remove(person.Id);
                    DockPanel.SetDock(remove, Dock.Right);
                    row.Children.Add(remove);
                }

                var go = new Button { Classes = { "side" }, Content = "Ir ahí", IsEnabled = person.Connected && !team.Offline };
                go.Click += (_, _) =>
                {
                    InviteButton.Flyout!.Hide();
                    GoToPerson(person.Id);
                };
                DockPanel.SetDock(go, Dock.Right);
                row.Children.Add(go);
            }

            row.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { FaceOf(person, 28, !person.Connected), new TextBlock { Text = person.Name + About(person, team), VerticalAlignment = VerticalAlignment.Center, MaxWidth = team.IsHost ? 150 : 210, TextTrimming = TextTrimming.CharacterEllipsis } },
            });
            _teamCard.Children.Add(row);
        }

        if (team.IsHost)
        {
            _teamCard.Children.Add(SettingsControls.Row("Dejar entrar a más personas", "Quien ya está sigue, aunque lo apagues.", SettingsControls.Switch(team.Admits, v =>
            {
                team.Admits = v;
                FillTeamCard();
            }, "Dejar entrar a más personas")));
        }

        if (team is { IsHost: true, Admits: true })
        {
            _teamCard.Children.Add(team.Code.Length > 0 ? CodeToSend(team.Code, "Copiar el código") : Small("Preparando el código..."));
            if (team.Code.Length > 0 && _webDoor)
            {
                _teamCard.Children.Add(Small(team.Reachable
                    ? "Tu módem deja entrar por la web, también desde redes que solo dejan navegar."
                    : "Tu módem no dejó recibir conexiones: desde una red que solo deja navegar quizá no puedan entrar."));
            }

            _teamCard.Children.Add(CodeBox("¿No consigue entrar?", "Pega aquí la respuesta que te mande", "Conectar", code => Task.FromResult(team.Use(code))));
        }

        _teamCard.Children.Add(SettingsControls.Row("Ver las flechitas", null, SettingsControls.Switch(Others.ShowsArrows, v => Others.ShowsArrows = v, "Ver las flechitas")));
        _teamCard.Children.Add(TeamAction(team.IsHost ? "Dejar de compartir" : "Salir", () => _ = LeaveTeam(), accent: false));
    }

    /// <summary>Quién es y por dónde llega; todos llegan a quien invitó.</summary>
    private static string About(Person person, Team team) =>
        (person.Id == team.Me ? " (tú)" : string.Empty) + (!person.Connected ? ", sin conexión" : person.Id == 0 ? string.Empty : person.ByWeb ? ", por la web" : ", directo");

    private void Say(string title, string text)
    {
        _teamCard.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 15 });
        if (text.Length > 0)
        {
            _teamCard.Children.Add(Small(text));
        }
    }

    private static TextBlock Small(string text) => new() { Classes = { "detail" }, Text = text, TextWrapping = TextWrapping.Wrap };

    private static Button TeamAction(string name, Action act, bool accent = true)
    {
        var button = new Button { Content = name, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Classes.Add(accent ? "primary" : "side");
        button.Classes.Add("short");
        button.Click += (_, _) => act();
        return button;
    }

    private Grid CodeToSend(string code, string copy)
    {
        var text = new TextBox { Text = code, IsReadOnly = true, FontSize = 12, CornerRadius = new CornerRadius(8), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(text, "Código");
        var button = TeamAction(copy, () => { });
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard && await TryCopyAsync(clipboard, () => clipboard.SetTextAsync(code)))
            {
                button.Content = "Copiado";
            }
        };
        Grid.SetColumn(button, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { text, button } };
    }

    private static StackPanel CodeBox(string title, string hint, string accept, Func<string, Task<bool>> use)
    {
        var box = new TextBox { PlaceholderText = hint, FontSize = 13, MaxLength = 1000, CornerRadius = new CornerRadius(8) };
        AutomationProperties.SetName(box, hint);
        var wrong = Small("No es un código completo. Cópialo otra vez.");
        wrong.IsVisible = false;
        var button = TeamAction(accept, () => _ = UseAsync(), accent: false);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = UseAsync();
            }
        };
        Grid.SetColumn(button, 1);
        return new StackPanel { Spacing = 6, Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 13 }, new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { box, button } }, wrong } };

        async Task UseAsync() => wrong.IsVisible = !await use(box.Text ?? string.Empty);
    }
}
