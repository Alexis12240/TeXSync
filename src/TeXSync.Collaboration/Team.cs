using System.Collections.Immutable;

namespace TeXSync.Collaboration;

/// <summary>Alguien que edita el documento.</summary>
/// <param name="Id">0 es quien invitó; los demás, en el orden en que llegaron. También decide su color.</param>
/// <param name="Connected">Si ahora mismo se sabe de esa persona.</param>
/// <param name="ByWeb">Si llega por la web, porque su red no la deja llegar directo.</param>
internal sealed record Person(byte Id, string Name, bool Connected, bool ByWeb = false);

/// <summary>Dónde tiene alguien la flechita.</summary>
internal enum Side : byte
{
    None,
    Code,
    Pages,
}

/// <summary>
/// Dónde está alguien: su flechita, su cursor y lo que tiene elegido. Los sitios del código van por el nombre de un carácter, así
/// que no se mueven cuando otro escribe antes; los de las páginas, por la página y qué parte de ella.
/// </summary>
/// <param name="Near">En el código, el carácter más cercano a la flechita.</param>
/// <param name="X">En el código, cuántas letras a la derecha de <paramref name="Near"/>; en las páginas, de 0 a 1.</param>
/// <param name="Y">En el código, cuántas líneas debajo; en las páginas, de 0 a 1.</param>
/// <param name="Caret">Dónde escribe; <c>null</c> si no está en el código.</param>
/// <param name="Anchor">Dónde empezó a elegir; igual que <paramref name="Caret"/> si no hay nada elegido.</param>
internal readonly record struct Glance(Side Side, int Page, CharId Near, float X, float Y, CharId? Caret, CharId? Anchor);

/// <summary>
/// Un documento de LaTeX que varias personas editan a la vez, conectadas a quien invitó. Todo pasa en un solo hilo, el de quien lo
/// crea: lo que llega de la red se le entrega con la función que da.
/// </summary>
internal sealed class Team : IAsyncDisposable
{
    private const int LongestName = 60;
    private const int LongestTitle = 200;

    private enum Message : byte
    {
        /// <summary>Quien entra dice su nombre y qué tiene ya.</summary>
        Hello,
        Changes,

        /// <summary>Quien invitó dice cómo se llama el documento y quién está.</summary>
        People,
    }

    private readonly Meeting _meeting;
    private readonly Action<Action> _post;
    private readonly string _name;
    private readonly Dictionary<Peer, byte> _guests = [];
    private Peer? _host;
    private byte _next = 1;
    private bool _closed;
    private bool _ended;

    /// <param name="post">Hace algo en el hilo de quien crea el equipo.</param>
    /// <param name="text">El texto de quien invita; <c>null</c> para entrar al de otra persona.</param>
    public Team(string name, string title, string? text, Action<Action> post)
    {
        (_post, Title, IsHost) = (post, Cut(title, LongestTitle), text is not null);
        _name = Cut(name, LongestName);
        Text = new SharedText(text ?? string.Empty);
        People = IsHost ? [new Person(0, _name, true)] : [];
        _meeting = new Meeting(open: IsHost);
        _meeting.Changed += peer => Later(() => Moved(peer));
        _meeting.Received += (peer, message) => Later(() => Take(peer, message));
        _meeting.Glimpsed += (peer, message) => Later(() => Look(peer, message));
    }

    /// <summary>Alguien entró, se fue o perdió la conexión.</summary>
    public event Action? PeopleChanged;

    /// <summary>Está por juntarse lo de otra persona: lo escrito aquí que falte por compartir se comparte antes, sobre el mismo texto.</summary>
    public event Action? Changing;

    /// <summary>Otra persona cambió el texto: cada cambio, sobre el resultado del anterior.</summary>
    public event Action<IReadOnlyList<Splice>>? Changed;

    /// <summary>Alguien movió su flechita o su cursor.</summary>
    public event Action<Person, Glance>? Glanced;

    /// <summary>Quien entraba ya tiene el documento.</summary>
    public event Action? Entered;

    /// <summary>Quien invitó cerró, no dejó entrar o sacó a quien usa este equipo, que se queda con su copia.</summary>
    public event Action<Farewell>? Ended;

    public SharedText Text { get; }

    public string Title { get; private set; }

    public bool IsHost { get; }

    /// <summary>Cuál de <see cref="People"/> es quien usa este equipo.</summary>
    public byte Me { get; private set; }

    public ImmutableArray<Person> People { get; private set; }

    /// <summary>Si ahora no puede hablar con nadie. Lo que escriba se manda al volver.</summary>
    public bool Offline => IsHost ? People.Length > 1 && People.All(p => p.Id == Me || !p.Connected) : _host is { Connected: false } && HasEntered;

    public bool HasEntered { get; private set; }

    /// <summary>Lo que hay que mandarle a otra persona para que llegue aquí: al invitar, el código; al entrar, la respuesta.</summary>
    public string Code { get; private set; } = string.Empty;

    /// <summary>Si se puede llegar por la web desde fuera, porque el módem abrió un puerto.</summary>
    public bool Reachable => _meeting.Reachable;

    /// <summary>Si quien invita deja entrar a más personas con el código. Quien ya estaba vuelve siempre tras un corte.</summary>
    public bool Admits { get => _meeting.Admits; set => _meeting.Admits = value; }

    /// <summary>Solo para probar: como si la red de este equipo no dejara pasar nada directo.</summary>
    internal bool OnlyWeb { get => _meeting.OnlyWeb; set => _meeting.OnlyWeb = value; }

    /// <param name="door">Si quien invita deja entrar también por la web.</param>
    public async Task StartAsync(bool door = false) => Code = await _meeting.StartAsync(door).ConfigureAwait(true);

    /// <summary>Usa el código que mandó otra persona: el de quien invita, para entrar, o el de quien no consigue entrar, para ayudarle.</summary>
    /// <returns>Falso si no es un código, o es del otro tipo.</returns>
    public bool Use(string code) => Invitation.Read(code) is { } invitation && invitation.Reply == IsHost && _meeting.Meet(invitation);

    /// <summary>Quien invita saca a alguien. También cierra la entrada, porque esa persona tiene el código.</summary>
    public void Remove(byte id)
    {
        if (IsHost && _guests.FirstOrDefault(g => g.Value == id).Key is { } peer)
        {
            Admits = false;
            _meeting.Dismiss(peer, Farewell.Removed);
        }
    }

    /// <summary>Quien usa este equipo escribió.</summary>
    public void Edit(Splice change, bool joined) => Tell(Text.Edit(change, joined));

    /// <returns>Lo que hay que cambiar en lo que se ve.</returns>
    public IReadOnlyList<Splice> Undo() => Replayed(Text.Undo());

    /// <inheritdoc cref="Undo"/>
    public IReadOnlyList<Splice> Redo() => Replayed(Text.Redo());

    /// <summary>Cuenta a los demás dónde se está.</summary>
    public void Show(Glance glance)
    {
        var message = Glances.Write(Me, glance);
        foreach (var peer in Others(null))
        {
            _meeting.Glimpse(peer, message);
        }
    }

    public ValueTask DisposeAsync()
    {
        _closed = true;
        return _meeting.DisposeAsync();
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..most];

    /// <summary>Los avisos que estaban por llegar al cerrar ya no cuentan.</summary>
    private void Later(Action action) => _post(() =>
    {
        if (!_closed)
        {
            action();
        }
    });

    private List<Splice> Replayed((List<Splice> Changes, byte[] Update) replay)
    {
        if (replay.Changes.Count > 0)
        {
            Tell(replay.Update);
        }

        return replay.Changes;
    }

    /// <summary>Con quién se habla: quien invita, con todos; los demás, solo con esa persona, que lo pasa.</summary>
    private IEnumerable<Peer> Others(Peer? except) => IsHost ? _guests.Keys.Where(p => p != except) : _host is { } host ? [host] : [];

    private void Tell(ReadOnlySpan<byte> update, Peer? except = null)
    {
        byte[] message = [(byte)Message.Changes, .. update];
        foreach (var peer in Others(except))
        {
            _meeting.Send(peer, message);
        }
    }

    private void Moved(Peer peer)
    {
        if (IsHost)
        {
            if (_guests.TryGetValue(peer, out var id))
            {
                if (peer.Left)
                {
                    _guests.Remove(peer);
                    People = People.RemoveAll(p => p.Id == id);
                }
                else
                {
                    People = [.. People.Select(p => p.Id == id ? p with { Connected = peer.Connected, ByWeb = peer.ByWeb } : p)];
                }

                TellPeople();
            }

            return;
        }

        if (peer.Left)
        {
            if (!_ended)
            {
                _ended = true;
                Ended?.Invoke(peer.Why);
            }

            return;
        }

        if (_host is null && peer.Connected)
        {
            _host = peer;
            Write(peer, Message.Hello, writer =>
            {
                writer.Write(_name);
                writer.Write7BitEncodedInt(Text.Seen.Count);
                foreach (var (who, number) in Text.Seen)
                {
                    writer.Write(who);
                    writer.Write(number);
                }
            });
        }

        PeopleChanged?.Invoke();
    }

    private void Take(Peer peer, byte[] bytes)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            switch ((Message)reader.ReadByte())
            {
                case Message.Hello when IsHost && !_guests.ContainsKey(peer):
                    Welcome(peer, reader);
                    break;
                case Message.Changes when IsHost ? _guests.ContainsKey(peer) : peer == _host:
                    Join(peer, bytes.AsSpan(1));
                    break;
                case Message.People when !IsHost:
                    Title = Cut(reader.ReadString(), LongestTitle);
                    Me = reader.ReadByte();
                    var people = ImmutableArray.CreateBuilder<Person>();
                    for (int left = reader.ReadByte(); left > 0; left--)
                    {
                        people.Add(new Person(reader.ReadByte(), Cut(reader.ReadString(), LongestName), reader.ReadBoolean(), reader.ReadBoolean()));
                    }

                    People = people.ToImmutable();
                    PeopleChanged?.Invoke();
                    break;
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or FormatException)
        {
            // Un mensaje que no se entiende no cambia nada: viene de otra versión, porque lo dañado no pasa del cifrado.
        }
    }

    private void Welcome(Peer peer, BinaryReader reader)
    {
        var name = Cut(reader.ReadString(), LongestName);
        var seen = new Dictionary<ulong, uint>();
        for (var left = Math.Min(reader.Read7BitEncodedInt(), 100_000); left > 0; left--)
        {
            seen[reader.ReadUInt64()] = reader.ReadUInt32();
        }

        while (_next == 0 || _guests.ContainsValue(_next))
        {
            _next++; // El 0 es quien invitó, también después de dar la vuelta.
        }

        _guests[peer] = _next;
        People = People.Add(new Person(_next++, name, true, peer.ByWeb));
        TellPeople();
        _meeting.Send(peer, [(byte)Message.Changes, .. Text.Missing(seen)]);
    }

    private void Join(Peer from, ReadOnlySpan<byte> update)
    {
        Changing?.Invoke();
        var length = Text.Length;
        List<Splice> changes;
        try
        {
            changes = Text.Apply(update);
        }
        catch (InvalidDataException)
        {
            // Pudo juntarse una parte: lo que se ve se pone igual que la copia.
            changes = [new Splice(0, length, Text.ToString())];
        }

        if (IsHost)
        {
            Tell(update, from);
        }

        if (!IsHost && !HasEntered)
        {
            HasEntered = true;
            Entered?.Invoke();
        }
        else if (changes.Count > 0)
        {
            Changed?.Invoke(changes);
        }
    }

    private void Look(Peer peer, byte[] message)
    {
        if (Glances.Read(message) is not var (id, glance) || (IsHost ? !_guests.TryGetValue(peer, out var sender) || sender != id : peer != _host || id == Me))
        {
            return;
        }

        if (IsHost)
        {
            foreach (var other in Others(peer))
            {
                _meeting.Glimpse(other, message);
            }
        }

        if (People.FirstOrDefault(p => p.Id == id) is { } person)
        {
            Glanced?.Invoke(person, glance);
        }
    }

    private void TellPeople()
    {
        foreach (var (peer, id) in _guests)
        {
            Write(peer, Message.People, writer =>
            {
                writer.Write(Title);
                writer.Write(id);
                writer.Write((byte)People.Length);
                foreach (var person in People)
                {
                    writer.Write(person.Id);
                    writer.Write(person.Name);
                    writer.Write(person.Connected);
                    writer.Write(person.ByWeb);
                }
            });
        }

        PeopleChanged?.Invoke();
    }

    private void Write(Peer peer, Message kind, Action<BinaryWriter> content)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)kind);
        content(writer);
        writer.Flush();
        _meeting.Send(peer, stream.ToArray());
    }

    /// <summary>Un vistazo como bytes: unos 60.</summary>
    private static class Glances
    {
        public static byte[] Write(byte id, Glance glance)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(id);
            writer.Write((byte)glance.Side);
            writer.Write((ushort)glance.Page);
            writer.Write((Half)glance.X);
            writer.Write((Half)glance.Y);
            Name(glance.Near);
            writer.Write(glance.Caret is not null);
            if (glance.Caret is { } caret)
            {
                Name(caret);
                Name(glance.Anchor ?? caret);
            }

            writer.Flush();
            return stream.ToArray();

            void Name(CharId name)
            {
                writer.Write(name.Peer);
                writer.Write(name.Number);
            }
        }

        public static (byte, Glance)? Read(byte[] message)
        {
            try
            {
                using var reader = new BinaryReader(new MemoryStream(message));
                var id = reader.ReadByte();
                var side = (Side)reader.ReadByte();
                int page = reader.ReadUInt16();
                var (x, y) = ((float)reader.ReadHalf(), (float)reader.ReadHalf());
                var near = Name();
                var writes = reader.ReadBoolean();
                CharId? caret = writes ? Name() : null, anchor = writes ? Name() : null;
                return side <= Side.Pages && float.IsFinite(x) && float.IsFinite(y) ? (id, new Glance(side, page, near, x, y, caret, anchor)) : null;

                CharId Name() => new(reader.ReadUInt64(), reader.ReadUInt32());
            }
            catch (EndOfStreamException)
            {
                return null;
            }
        }
    }
}
