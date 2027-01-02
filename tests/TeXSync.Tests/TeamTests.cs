using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.App;
using TeXSync.Collaboration;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Editar en equipo: que todas las copias acaben iguales, que un corte no pierda nada y que en la ventana cada quien siga en su sitio.</summary>
public sealed class TeamTests
{
    private static readonly string[] Pieces = ["a", "ñ", "\\frac", "é", "😀", "\n", "una frase"];

    static TeamTests() => Meeting.AsksMirrors = Meeting.AsksRouter = false;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Copies_end_the_same_in_any_order_and_undo_only_reverts_own_changes(int seed)
    {
        var random = new Random(seed);
        for (var history = 0; history < 150; history++)
        {
            SharedText[] copies = [new("Inicio. Fin 😀."), new(), new()];
            foreach (var copy in copies)
            {
                copy.Apply(copies[0].Missing(copy.Seen));
            }

            var shown = copies.Select(c => c.ToString()).ToArray();
            var sent = new List<byte[]>();
            for (var step = 0; step < 40; step++)
            {
                var who = random.Next(3);
                if (random.Next(5) == 0)
                {
                    var (changes, update) = random.Next(3) > 0 ? copies[who].Undo() : copies[who].Redo();
                    shown[who] = Changed(shown[who], changes);
                    sent.Add(update);
                }
                else
                {
                    var at = Whole(shown[who], random.Next(shown[who].Length + 1));
                    var end = Whole(shown[who], Math.Min(shown[who].Length, at + (random.Next(3) == 0 ? random.Next(8) : 0)));
                    var change = new Splice(at, Math.Max(0, end - at), Pieces[random.Next(Pieces.Length)]);
                    sent.Add(copies[who].Edit(change, joined: random.Next(3) == 0));
                    shown[who] = Changed(shown[who], [change]);
                }

                var other = random.Next(3);
                shown[other] = Changed(shown[other], copies[other].Apply(sent[random.Next(sent.Count)]));
            }

            for (var round = 0; round < 2; round++)
            {
                foreach (var from in copies)
                {
                    for (var i = 0; i < 3; i++)
                    {
                        shown[i] = Changed(shown[i], copies[i].Apply(from.Missing(copies[i].Seen)));
                    }
                }
            }

            var expected = Simple(ChangeCode.Read(copies[2].Missing(new Dictionary<ulong, uint>())));
            Assert.All(copies, c => Assert.Equal(expected, c.ToString()));
            Assert.All(shown, s => Assert.Equal(expected, s));
        }
    }

    [Fact]
    public void Undo_keeps_what_someone_else_wrote_in_between()
    {
        var (mariana, luis) = (new SharedText("La muestra pesa."), new SharedText());
        luis.Apply(mariana.Missing(luis.Seen));
        luis.Apply(mariana.Edit(new Splice(3, 0, "nueva ")));
        mariana.Apply(luis.Edit(new Splice(3, 0, "otra ")));

        luis.Apply(mariana.Undo().Update);

        Assert.Equal("La otra muestra pesa.", mariana.ToString());
        Assert.Equal("La otra muestra pesa.", luis.ToString());

        luis.Apply(mariana.Redo().Update);
        Assert.Equal(luis.ToString(), mariana.ToString());
        Assert.Contains("nueva ", mariana.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Undo_goes_back_to_the_start_through_text_that_was_deleted_and_restored()
    {
        var text = new SharedText("Uno.");
        text.Edit(new Splice(4, 0, " Dos."));
        text.Edit(new Splice(5, 3, string.Empty));
        text.Edit(new Splice(0, 3, "Tres"));

        text.Undo();
        text.Undo();
        Assert.Equal("Uno. Dos.", text.ToString());
        text.Undo();
        Assert.Equal("Uno.", text.ToString());
        while (text.CanRedo)
        {
            text.Redo();
        }

        Assert.Equal("Tres. .", text.ToString());
    }

    [Fact]
    public void Damaged_changes_never_break_the_copy()
    {
        var random = new Random(7);
        var source = new SharedText("Un texto de prueba");
        source.Edit(new Splice(3, 0, "hola 😀 "));
        source.Edit(new Splice(1, 5, string.Empty));
        var good = source.Missing(new Dictionary<ulong, uint>());
        for (var i = 0; i < 20_000; i++)
        {
            var bytes = good.ToArray();
            for (var n = random.Next(1, 5); n > 0; n--)
            {
                bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            }

            var copy = new SharedText();
            try
            {
                copy.Apply(bytes);
            }
            catch (InvalidDataException)
            {
                // Se rechaza y la copia sigue sirviendo.
            }

            copy.Edit(new Splice(copy.Length, 0, "sigue"));
            Assert.EndsWith("sigue", copy.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Messages_arrive_whole_and_in_order_when_packets_are_lost_repeated_and_shuffled()
    {
        var random = new Random(3);
        var (from, to) = (new ReliableStream(), new ReliableStream());
        var sent = Enumerable.Range(0, 200).Select(i => Enumerable.Repeat((byte)i, random.Next(i % 20 == 0 ? 30_000 : 40)).ToArray()).ToList();
        sent.ForEach(m => from.Send(m));
        var road = new List<(long At, bool Ack, byte[] Bytes)>();
        var got = new List<byte[]>();
        long now = 0;
        for (; got.Count < sent.Count && now < 600_000; now += 5)
        {
            foreach (var part in from.Due(now))
            {
                Travel(false, part);
            }

            foreach (var packet in road.Where(p => p.At <= now).ToList())
            {
                road.Remove(packet);
                if (packet.Ack)
                {
                    from.Acked(packet.Bytes, now);
                }
                else
                {
                    got.AddRange(to.Arrived(packet.Bytes));
                }
            }

            if (to.OwesAck)
            {
                Travel(true, to.Ack());
            }
        }

        Assert.Equal(sent, got);

        void Travel(bool ack, byte[] bytes)
        {
            for (var copies = random.Next(100) < 5 ? 2 : 1; copies > 0; copies--)
            {
                if (random.Next(100) >= 15)
                {
                    road.Add((now + random.Next(10, 60), ack, bytes));
                }
            }
        }
    }

    [Fact]
    public void An_invitation_is_read_back_and_a_cut_or_altered_one_is_not()
    {
        var code = new Invitation(false, [.. Enumerable.Range(0, 64).Select(i => (byte)i)], [new IPEndPoint(IPAddress.Parse("192.168.1.20"), 50123), new IPEndPoint(IPAddress.Parse("2001:db8::7"), 4000)]);
        var text = code.ToString();

        var read = Invitation.Read($"  {text[..40]}\r\n{text[40..]} ");

        Assert.NotNull(read);
        Assert.Equal(code.Key, read.Key);
        Assert.Equal(code.Places, read.Places);
        Assert.Null(read.Door);
        var withDoor = code with { Door = new Door(45443, 443, [.. Enumerable.Range(1, Door.PrintLength).Select(i => (byte)i)]) };
        read = Invitation.Read(withDoor.ToString());
        Assert.Equal(code.Places, read!.Places);
        Assert.Equal((45443, 443), (read.Door!.Port, read.Door.Outside));
        Assert.Equal(withDoor.Door.Print, read.Door.Print);
        Assert.Equal(["192.168.1.20:45443", "7.7.7.7:443", "7.7.7.7:45443"], withDoor.Door.At([code.Places[0], new IPEndPoint(IPAddress.Parse("7.7.7.7"), 50123)]).Select(p => p.ToString()));
        Assert.Null(Invitation.Read(text[..^4]));
        Assert.Null(Invitation.Read(text[..50] + (text[50] == 'A' ? 'B' : 'A') + text[51..]));
        Assert.Null(Invitation.Read("hola"));
    }

    [Fact]
    public async Task Three_people_edit_together_and_no_one_enters_with_another_code()
    {
        var post = new Turns();
        await using var host = new Team("Mariana", "Informe.tex", "Hola.", post.Post);
        await using var luis = new Team("Luis", string.Empty, null, post.Post);
        await using var ana = new Team("Ana", string.Empty, null, post.Post);
        await using var stranger = new Team("Nadie", string.Empty, null, post.Post);
        await using var other = new Team("Otro", "Otro.tex", "Otro.", post.Post);
        await Task.WhenAll(host.StartAsync(), luis.StartAsync(), ana.StartAsync(), stranger.StartAsync(), other.StartAsync());

        Assert.True(luis.Use(host.Code));
        Assert.True(ana.Use(host.Code));
        Assert.False(host.Use(other.Code)); // Quien invita solo acepta respuestas.

        // Las direcciones de uno con la clave de otro: nadie contesta.
        var fake = Invitation.Read(host.Code)! with { Key = Invitation.Read(other.Code)!.Key };
        Assert.True(stranger.Use(fake.ToString()));

        await post.Until(() => luis.HasEntered && ana.HasEntered && host.People.Length == 3 && ana.People.Length == 3 && luis.People.Length == 3);
        Assert.Equal("Informe.tex", luis.Title);

        Glance? seen = null;
        ana.Glanced += (person, glance) => seen = person.Name == "Luis" ? glance : seen;
        post.Do(() =>
        {
            luis.Edit(new Splice(5, 0, " Soy Luis."), joined: false);
            ana.Edit(new Splice(0, 0, "Ana: "), joined: false);
            host.Edit(new Splice(4, 1, "!"), joined: false);
        });
        await post.Until(() =>
        {
            luis.Show(new Glance(Side.Pages, 2, CharId.None, 0.25f, 0.5f, null, null));
            return seen is not null && luis.Text.ToString() == host.Text.ToString() && ana.Text.ToString() == host.Text.ToString() && host.Text.Length == 20;
        });
        Assert.Equal("Ana: Hola! Soy Luis.", host.Text.ToString());
        Assert.Equal((Side.Pages, 2, 0.25f, 0.5f), (seen!.Value.Side, seen.Value.Page, seen.Value.X, seen.Value.Y));
        Assert.False(stranger.HasEntered);

        var ended = false;
        luis.Ended += _ => ended = true;
        await ana.DisposeAsync();
        await post.Until(() => host.People.Length == 2);
        await host.DisposeAsync();
        await post.Until(() => ended);
    }

    [Fact]
    public async Task Where_nothing_direct_passes_people_enter_through_the_web_door_and_go_direct_when_they_can()
    {
        var post = new Turns();
        await using var host = new Team("Mariana", "Informe.tex", new string('a', 60_000), post.Post);
        await using var luis = new Team("Luis", string.Empty, null, post.Post) { OnlyWeb = true };
        await using var stranger = new Team("Nadie", string.Empty, null, post.Post) { OnlyWeb = true };
        await Task.WhenAll(host.StartAsync(door: true), luis.StartAsync(), stranger.StartAsync());
        var code = Invitation.Read(host.Code)!;
        code = code with { Places = [new IPEndPoint(IPAddress.Loopback, code.Places[0].Port)] };

        // Lo que llama a la puerta sin ser TeXSync no la rompe.
        foreach (var noise in new[] { "GET / HTTP/1.1\r\n\r\n", "\u0016\u0003\u0001\u0002", string.Empty })
        {
            using var caller = new TcpClient();
            await caller.ConnectAsync(IPAddress.Loopback, code.Door!.Port, TestContext.Current.CancellationToken);
            await caller.GetStream().WriteAsync(Encoding.ASCII.GetBytes(noise), TestContext.Current.CancellationToken);
        }

        // Otro certificado, como el de quien mira lo que pasa por su red: no se sigue.
        Assert.True(stranger.Use((code with { Door = code.Door! with { Print = new byte[Door.PrintLength] } }).ToString()));
        Assert.True(luis.Use(code.ToString()));
        await post.Until(() => luis.HasEntered && luis.People.Length == 2 && host.People.Length == 2);
        Assert.True(host.People[1].ByWeb && luis.People[1].ByWeb);

        post.Do(() => luis.Edit(new Splice(0, 0, "Por la web. "), joined: false));
        await post.Until(() => host.Text.ToString() == luis.Text.ToString());
        Assert.StartsWith("Por la web. a", host.Text.ToString(), StringComparison.Ordinal);

        luis.OnlyWeb = false;
        await post.Until(() => !host.People[1].ByWeb && !luis.People[1].ByWeb);
        for (var i = 0; i < 40; i++)
        {
            post.Do(() => host.Edit(new Splice(host.Text.Length, 0, "z"), joined: false));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        await post.Until(() => host.Text.ToString() == luis.Text.ToString() && luis.Text.ToString().EndsWith(new string('z', 40), StringComparison.Ordinal));
        Assert.True(host.People[1].Connected);
        Assert.False(stranger.HasEntered);
    }

    [Fact]
    public async Task The_code_never_travels_where_someone_watching_the_network_could_copy_it()
    {
        var post = new Turns();
        await using var host = new Team("Mariana", "Informe.tex", "Hola.", post.Post);
        await using var luis = new Team("Luis", string.Empty, null, post.Post);
        await using var ana = new Team("Ana", string.Empty, null, post.Post);
        await Task.WhenAll(host.StartAsync(), luis.StartAsync(), ana.StartAsync());
        var secret = Invitation.Read(host.Code)!.Key;
        var port = Invitation.Read(host.Code)!.Places[0].Port;
        using var road = new Road(port);
        using var back = new Road(Invitation.Read(ana.Code)!.Places[0].Port);

        // Luis entra con el código; a Ana la busca quien invitó, con la respuesta de ella.
        Assert.True(luis.Use((Invitation.Read(host.Code)! with { Places = [road.Entrance] }).ToString()));
        Assert.True(ana.Use((Invitation.Read(host.Code)! with { Places = [new IPEndPoint(IPAddress.Loopback, 9)] }).ToString()));
        Assert.True(host.Use((Invitation.Read(ana.Code)! with { Places = [back.Entrance] }).ToString()));
        await post.Until(() => luis.HasEntered && ana.HasEntered && host.People.Length == 3);

        // Con un corte, las dos partes vuelven a presentarse.
        road.Cut = true;
        await post.Until(() => host.People.Any(p => !p.Connected) && luis.Offline);
        road.Cut = false;
        await post.Until(() => host.People.All(p => p.Connected) && !luis.Offline);

        var seen = road.Seen.Concat(back.Seen).ToList();
        Assert.NotEmpty(seen);
        Assert.DoesNotContain(seen, packet => packet.AsSpan().IndexOf(secret) >= 0);
    }

    [Fact]
    public async Task A_bad_network_loses_nothing_and_the_end_is_known_even_if_the_goodbye_is_lost()
    {
        var post = new Turns();
        var host = new Team("Mariana", "Informe.tex", new string('a', 40_000), post.Post);
        await using var luis = new Team("Luis", string.Empty, null, post.Post);
        await Task.WhenAll(host.StartAsync(), luis.StartAsync());
        using var road = new Road(Invitation.Read(host.Code)!.Places[0].Port) { Lost = 20 };
        Assert.True(luis.Use((Invitation.Read(host.Code)! with { Places = [road.Entrance] }).ToString()));
        await post.Until(() => luis.HasEntered && host.People.Length == 2);
        for (var i = 0; i < 60; i++)
        {
            post.Do(() => host.Edit(new Splice(host.Text.Length, 0, "h"), joined: false));
            post.Do(() => luis.Edit(new Splice(0, 0, "l"), joined: false));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await post.Until(() => host.Text.Length == 40_120 && host.Text.ToString() == luis.Text.ToString());
        var ends = 0;
        luis.Ended += _ => ends++;
        (road.Lost, road.Skip) = (0, 1);
        await host.DisposeAsync();
        await post.Until(() => ends > 0);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(1, ends);
    }

    [Fact]
    public async Task Who_invited_can_take_someone_out_and_close_the_entrance()
    {
        var post = new Turns();
        await using var host = new Team("Mariana", "Informe.tex", "Hola.", post.Post);
        await using var luis = new Team("Luis", string.Empty, null, post.Post);
        await using var ana = new Team("Ana", string.Empty, null, post.Post);
        await using var late = new Team("Tarde", string.Empty, null, post.Post);
        await Task.WhenAll(host.StartAsync(), luis.StartAsync(), ana.StartAsync(), late.StartAsync());
        var code = Invitation.Read(host.Code)!;
        using var road = new Road(code.Places[0].Port);
        luis.Use(host.Code);
        ana.Use((code with { Places = [road.Entrance] }).ToString());
        await post.Until(() => luis.HasEntered && ana.HasEntered && host.People.Length == 3);

        Farewell? toLuis = null, toAna = null, toLate = null;
        luis.Ended += why => toLuis = why;
        ana.Ended += why => toAna = why;
        late.Ended += why => toLate = why;
        host.Remove(host.People.Single(p => p.Name == "Luis").Id);
        await post.Until(() => toLuis is not null && host.People.Length == 2 && ana.People.Length == 2);
        Assert.Equal(Farewell.Removed, toLuis);
        Assert.False(host.Admits); // Con el mismo código volvería a entrar.

        late.Use(host.Code);
        await post.Until(() => toLate is not null);
        Assert.Equal(Farewell.Locked, toLate);
        Assert.False(late.HasEntered);

        // Quien ya estaba vuelve tras un corte aunque la entrada esté cerrada, y a quien se sacó mientras tanto se le dice al volver.
        road.Cut = true;
        await post.Until(() => host.People.Any(p => !p.Connected));
        road.Cut = false;
        await post.Until(() => host.People.All(p => p.Connected));
        road.Cut = true;
        await post.Until(() => host.People.Any(p => !p.Connected));
        host.Remove(host.People.Single(p => p.Name == "Ana").Id);
        road.Cut = false;
        await post.Until(() => toAna is not null);
        Assert.Equal(Farewell.Removed, toAna);
        Assert.Single(host.People);

        // Quien se sacó por error puede volver si se abre la entrada.
        host.Admits = true;
        await using var again = new Team("Luis", string.Empty, null, post.Post);
        await again.StartAsync();
        again.Use(host.Code);
        await post.Until(() => again.HasEntered && host.People.Length == 2);
    }

    [Fact]
    public async Task A_team_closed_while_it_was_starting_leaves_nothing_open()
    {
        for (var wait = 0; wait < 8; wait++)
        {
            var team = new Team("Mariana", "Informe.tex", "Hola.", action => action());
            var starting = team.StartAsync(door: true);
            await Task.Delay(wait * 3, TestContext.Current.CancellationToken);
            await team.DisposeAsync();
            await starting;
            if (Invitation.Read(team.Code)?.Door is { } door)
            {
                using var caller = new TcpClient();
                await Assert.ThrowsAnyAsync<SocketException>(() => caller.ConnectAsync(IPAddress.Loopback, door.Port, TestContext.Current.CancellationToken).AsTask());
            }
        }
    }

    private const string Sample = "\\documentclass{article}\n\\begin{document}\n\\section{Uno}\nPrimer párrafo.\n\n\\section{Dos}\nSegundo párrafo.\n\\end{document}\n";

    [Fact]
    public void Two_windows_write_the_same_document()
    {
        Headless.Run(() =>
        {
            var (host, guest) = Together();

            // Uno escribe en el código y el otro lo ve en su código y en sus páginas.
            host.CodePane.Replace(host.CodePane.Text.IndexOf("Primer", StringComparison.Ordinal), 0, "El ");
            Wait(() => guest.CodePane.Text == host.CodePane.Text && PagesOf(guest).Document!.PlainText.Contains("El Primer párrafo.", StringComparison.Ordinal));

            // Cada quien deshace lo suyo.
            guest.CodePane.Replace(guest.CodePane.Text.IndexOf("Segundo", StringComparison.Ordinal), 0, "Mi ");
            Wait(() => host.CodePane.Text == guest.CodePane.Text);
            host.CodePane.Undo();
            Wait(() => host.CodePane.Text == guest.CodePane.Text && !guest.CodePane.Text.Contains("El Primer", StringComparison.Ordinal));
            Assert.Contains("Mi Segundo", guest.CodePane.Text, StringComparison.Ordinal);

            Leave(host, guest);
        });
    }

    [Fact]
    public void Writing_in_the_pages_and_in_the_code_at_once_keeps_both()
    {
        Headless.Run(() =>
        {
            var (host, guest) = Together();
            var pages = PagesOf(host);
            pages.Focus();
            pages.PlaceCaret(3, "Segundo párrafo.");
            for (var i = 0; i < 12; i++)
            {
                pages.TypeText("x");
                guest.CodePane.Replace(guest.CodePane.Text.IndexOf("Primer", StringComparison.Ordinal), 0, i % 4 == 0 ? "Nuevo.\n\n" : "y ");
                Pump(i * 13 % 90);
            }

            Wait(() => host.CodePane.Text == guest.CodePane.Text && host.CodePane.Text.Contains("Segundo párrafo." + new string('x', 12), StringComparison.Ordinal));
            Assert.Equal(9, host.CodePane.Text.Split("y ").Length - 1);
            Wait(() => PagesOf(host).Document!.PlainText == PagesOf(guest).Document!.PlainText);
            Assert.Contains("Segundo párrafo." + new string('x', 12), PagesOf(guest).Document!.PlainText, StringComparison.Ordinal);

            Leave(host, guest);
        });
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public void Two_windows_that_write_and_undo_at_random_end_the_same(int seed)
    {
        Headless.Run(() =>
        {
            var (host, guest) = Together();
            var random = new Random(seed);
            for (var step = 0; step < 70; step++)
            {
                var window = random.Next(2) == 0 ? host : guest;
                var code = window.CodePane;
                switch (random.Next(7))
                {
                    case 0 or 1:
                        var pages = PagesOf(window);
                        pages.Focus();
                        if (random.Next(3) == 0)
                        {
                            pages.PlaceCaret(random.Next(pages.Document!.Blocks.Length), string.Empty);
                        }

                        pages.TypeText(random.Next(3) == 0 ? " " : $"p{step}");
                        break;
                    case 2 or 3 or 4:
                        var end = code.Text.IndexOf("\\end{document}", StringComparison.Ordinal);
                        var at = code.Text.IndexOfAny([' ', '\n'], random.Next(code.Text.IndexOf("\\section{Uno}", StringComparison.Ordinal), end));
                        code.FocusText();
                        code.Replace(at, 0, random.Next(5) == 0 ? $"\n\nNuevo c{step}.\n\n" : $" c{step} ");
                        break;
                    case 5:
                        code.Undo();
                        break;
                }

                Pump(random.Next(4) == 0 ? random.Next(500) : random.Next(30));
            }

            Wait(() => host.CodePane.Text == guest.CodePane.Text && Words(PagesOf(host).Document!) == Words(PagesOf(guest).Document!)
                && Words(PagesOf(host).Document!) == Words(DocumentFile.Load(Encoding.UTF8.GetBytes(host.CodePane.Text), "x.tex", null)));
            Assert.Equal(host.CodePane.Text, host.OpenTeam!.Text.ToString());

            Leave(host, guest);
        });

        static string Words(Document document) => document.PlainText.Replace(" ", string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Words_typed_in_the_pages_keep_their_spaces_while_someone_writes_the_code()
    {
        Headless.Run(() =>
        {
            var (host, guest) = Together();
            var pages = PagesOf(host);
            pages.Focus();
            pages.PlaceCaret(3, "Segundo párrafo.");
            foreach (var letter in " Va bien y sigue así.")
            {
                pages.TypeText(letter.ToString());
                guest.CodePane.Replace(guest.CodePane.Text.IndexOf("Primer", StringComparison.Ordinal), 0, "z");
                Pump(60);
            }

            Wait(() => host.CodePane.Text == guest.CodePane.Text && host.CodePane.Text.Contains("Segundo párrafo. Va bien y sigue así.\n", StringComparison.Ordinal));
            Wait(() => PagesOf(guest).Document!.PlainText.Contains("Segundo párrafo. Va bien y sigue así.", StringComparison.Ordinal));

            Leave(host, guest);
        });
    }

    [Fact]
    public void What_was_typed_in_a_row_is_undone_together_even_if_someone_else_wrote_meanwhile()
    {
        Headless.Run(() =>
        {
            var editor = new CodeEditor();
            editor.Show("Uno. Dos.", fresh: true);
            var team = new Team("Ana", "x.tex", editor.Text, action => action());
            editor.Share(team);
            var other = new SharedText();
            other.Apply(team.Text.Missing(other.Seen));
            foreach (var letter in "hola")
            {
                editor.Replace(editor.Text.IndexOf(" Dos", StringComparison.Ordinal), 0, letter.ToString());
                editor.Receive(team.Text.Apply(other.Edit(new Splice(0, 0, "."))));
            }

            Assert.Equal("....Uno.hola Dos.", editor.Text);
            editor.Undo();
            Assert.Equal("....Uno. Dos.", editor.Text);
        });
    }

    [Fact]
    public void The_caret_stays_in_its_text_when_someone_writes_before_it()
    {
        Headless.Run(() =>
        {
            var (host, guest) = Together();
            var at = host.CodePane.Text.IndexOf("párrafo.\n\\end", StringComparison.Ordinal);
            host.CodePane.Select(at, 0);
            guest.CodePane.Replace(guest.CodePane.Text.IndexOf("Primer", StringComparison.Ordinal), 0, "Otro más.\n\n");
            Wait(() => host.CodePane.Text == guest.CodePane.Text);
            Assert.StartsWith("párrafo.\n\\end", host.CodePane.Text[host.CodePane.Caret..], StringComparison.Ordinal);

            // Lo que alguien pone justo ahí queda detrás.
            guest.CodePane.Replace(host.CodePane.Caret, 0, "gran ");
            Wait(() => host.CodePane.Text == guest.CodePane.Text);
            Assert.StartsWith("gran párrafo.", host.CodePane.Text[host.CodePane.Caret..], StringComparison.Ordinal);

            Leave(host, guest);
        });
    }

    [Fact]
    public void Tidying_the_code_only_touches_the_lines_that_change()
    {
        Headless.Run(() =>
        {
            var editor = new CodeEditor();
            editor.Show("\\begin{itemize}\n\\item Uno\n  \\item Dos\n\\end{itemize}", fresh: true);
            var team = new Team("Ana", "x.tex", editor.Text, action => action());
            editor.Share(team);
            var dos = team.Text.Mark(editor.Text.IndexOf("Dos", StringComparison.Ordinal) + 1);

            editor.Rewrite("\\begin{itemize}\n  \\item Uno\n  \\item Dos\n\\end{itemize}");

            Assert.Equal(editor.Text, team.Text.ToString());
            Assert.Equal(editor.Text.IndexOf("Dos", StringComparison.Ordinal) + 1, team.Text.Find(dos));
            editor.Undo();
            Assert.Equal("\\begin{itemize}\n\\item Uno\n  \\item Dos\n\\end{itemize}", editor.Text);
        });
    }

    [Fact]
    public void From_the_window_someone_is_taken_out_and_the_entrance_opens_again()
    {
        Headless.Run(() =>
        {
            var (host, guest) = Together();
            var invite = host.FindControl<Button>("InviteButton")!;
            invite.Flyout!.ShowAt(invite);
            Pump(300);
            Press(Named<Button>("Sacar a"));
            Wait(() => guest.OpenTeam is null && host.OpenTeam!.People.Length == 1);
            Assert.Contains("te sacó", guest.BannerStrong.Text, StringComparison.Ordinal);
            Assert.Contains("Primer párrafo.", guest.CodePane.Text, StringComparison.Ordinal);

            // Con la entrada cerrada se dice por qué no se entra; al abrirla, el mismo código sirve.
            var entrance = Named<ToggleSwitch>("Dejar entrar a más personas");
            Assert.False(entrance.IsChecked);
            var late = new MainWindow { Width = 1200, Height = 800 };
            late.Show();
            _ = late.JoinAsync(host.OpenTeam!.Code);
            Wait(() => late.NotEntered?.Contains("ya no deja entrar", StringComparison.Ordinal) == true);
            entrance.IsChecked = true;
            _ = late.JoinAsync(host.OpenTeam!.Code);
            Wait(() => late.OpenTeam is { People.Length: 2 });
            Assert.Null(late.NotEntered);

            guest.CloseWithoutAsking();
            Leave(host, late);

            T Named<T>(string name)
                where T : Control => ((Control)((LiveFlyout)invite.Flyout).Content!).GetVisualDescendants().OfType<T>()
                    .First(c => Avalonia.Automation.AutomationProperties.GetName(c)?.StartsWith(name, StringComparison.Ordinal) == true);
        });

        static void Press(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    private static (MainWindow Host, MainWindow Guest) Together()
    {
        var host = new MainWindow { Width = 1200, Height = 800 };
        host.Show();
        host.Show(DocumentFile.Load(Encoding.UTF8.GetBytes(Sample), "Informe.tex", null), null, "Informe.tex");
        var guest = new MainWindow { Width = 1200, Height = 800 };
        guest.Show();
        Pump(50);
        _ = host.InviteAsync();
        Wait(() => host.OpenTeam is { Code.Length: > 0 });
        _ = guest.JoinAsync(host.OpenTeam!.Code);
        Wait(() => guest.OpenTeam is { People.Length: 2 } && guest.CodePane.Text == host.CodePane.Text);
        return (host, guest);
    }

    private static DocumentView PagesOf(MainWindow window) => window.GetVisualDescendants().OfType<DocumentView>().First(v => v.Name == "Pages");

    private static void Leave(MainWindow host, MainWindow guest)
    {
        host.CloseWithoutAsking();
        Wait(() => guest.OpenTeam is null);
        guest.CloseWithoutAsking();
    }

    private static void Wait(Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.Elapsed.TotalSeconds < 20, "No ocurrió a tiempo.");
            Pump(10);
        }
    }

    /// <summary>Deja pasar el tiempo con la ventana en marcha, también sus relojes.</summary>
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(Math.Max(1, milliseconds)));
        Dispatcher.UIThread.PushFrame(frame);
    }

    private static string Changed(string text, IReadOnlyList<Splice> changes) => changes.Aggregate(text, (t, c) => t.Remove(c.Offset, c.Removed).Insert(c.Offset, c.Inserted));

    /// <summary>Un sitio que no parte un emoji.</summary>
    private static int Whole(string text, int offset) => offset > 0 && offset < text.Length && char.IsLowSurrogate(text[offset]) ? offset - 1 : offset;

    /// <summary>La misma unión hecha letra por letra, lenta y sin nada que ahorrar: con ella se compara la de verdad.</summary>
    private static string Simple(List<Change> changes)
    {
        var letters = new List<(CharId Id, CharId Left, CharId Right, char Letter)>();
        var gone = new HashSet<CharId>();
        foreach (var change in changes)
        {
            for (var i = 0; i < change.Erased; i++)
            {
                gone.Add(change.Left.Plus(i));
            }

            for (var i = 0; i < change.Text.Length; i++)
            {
                var (id, left) = (change.Id.Plus(i), i == 0 ? change.Left : change.Id.Plus(i - 1));
                var (from, to) = (Before(left), After(change.Right));
                var place = from + 1;
                var skipping = false;
                for (var at = place; ; at++)
                {
                    place = skipping ? place : at;
                    if (at >= to)
                    {
                        break;
                    }

                    var (otherLeft, otherRight) = (Before(letters[at].Left), After(letters[at].Right));
                    if (otherLeft < from || (otherLeft == from && otherRight == to && id.Peer < letters[at].Id.Peer))
                    {
                        break;
                    }

                    skipping = otherLeft == from ? otherRight < to : skipping;
                }

                letters.Insert(place, (id, left, change.Right, change.Text.Span[i]));
            }
        }

        return string.Concat(letters.Where(l => !gone.Contains(l.Id)).Select(l => l.Letter));

        int Before(CharId id) => id == CharId.None ? -1 : letters.FindIndex(l => l.Id == id);
        int After(CharId id) => id == CharId.None ? letters.Count : letters.FindIndex(l => l.Id == id);
    }

    /// <summary>Un camino entre dos equipos que se puede mirar, cortar y estropear.</summary>
    private sealed class Road : IDisposable
    {
        private readonly UdpClient _near = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly UdpClient _far = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly Random _random = new(11);
        private readonly List<byte[]> _seen = [];
        private IPEndPoint? _caller;

        public Road(int port)
        {
            Entrance = (IPEndPoint)_near.Client.LocalEndPoint!;
            var end = new IPEndPoint(IPAddress.Loopback, port);
            _ = CarryAsync(_near, _far, from =>
            {
                _caller = from;
                return end;
            });
            _ = CarryAsync(_far, _near, _ => _caller);
        }

        public IPEndPoint Entrance { get; }

        public bool Cut { get; set; }

        /// <summary>Cuántos de cada 100 se pierden.</summary>
        public int Lost { get; set; }

        /// <summary>Cuántas despedidas se pierden: se reconocen por su tamaño.</summary>
        public int Skip { get; set; }

        public List<byte[]> Seen
        {
            get
            {
                lock (_seen)
                {
                    return [.. _seen];
                }
            }
        }

        public void Dispose()
        {
            _near.Dispose();
            _far.Dispose();
        }

        private async Task CarryAsync(UdpClient from, UdpClient to, Func<IPEndPoint, IPEndPoint?> where)
        {
            try
            {
                while (true)
                {
                    var got = await from.ReceiveAsync();
                    bool pass;
                    lock (_seen)
                    {
                        _seen.Add(got.Buffer);
                        var goodbye = got.Buffer.Length == 17 + Peer.BodyHeader + 1 + 16;
                        pass = !Cut && _random.Next(100) >= Lost && !(goodbye && Skip-- > 0);
                    }

                    if (where(got.RemoteEndPoint) is { } place && pass)
                    {
                        await to.SendAsync(got.Buffer, place);
                    }
                }
            }
            catch (Exception exception) when (exception is ObjectDisposedException or SocketException)
            {
                // Se acabó la prueba.
            }
        }
    }

    /// <summary>Los avisos de la red, de uno en uno, como en el hilo de una ventana.</summary>
    private sealed class Turns
    {
        private readonly Lock _turn = new();

        public void Post(Action action) => Do(action);

        public void Do(Action action)
        {
            lock (_turn)
            {
                action();
            }
        }

        public async Task Until(Func<bool> done)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                var ready = false;
                Do(() => ready = done());
                if (ready)
                {
                    return;
                }

                Assert.True(watch.Elapsed.TotalSeconds < 20, "No ocurrió a tiempo.");
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }
    }
}
