using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace TeXSync.Collaboration;

/// <summary>Un cambio en el texto: dónde, cuántos caracteres quita y qué pone.</summary>
internal readonly record struct Splice(int Offset, int Removed, string Inserted);

/// <summary>El nombre de un carácter: quién lo escribió y su número entre lo que ha hecho esa copia. No cambia nunca.</summary>
internal readonly record struct CharId(ulong Peer, uint Number)
{
    /// <summary>El principio o el final del texto, según el lado.</summary>
    public static CharId None => default;

    public CharId Plus(int count) => new(Peer, Number + (uint)count);
}

/// <summary>
/// La copia propia de un texto que editan varias personas. Dos copias con los mismos cambios son iguales, lleguen en el orden que
/// lleguen y aunque alguno llegue dos veces. Cada carácter tiene un nombre y sabe entre cuáles nació; lo borrado se queda, sin
/// verse, para que lo demás conserve su sitio. No es para usarla desde varios hilos.
/// </summary>
internal sealed class SharedText
{
    private readonly ulong _me;

    /// <summary>Los trozos en el orden del texto, también los borrados.</summary>
    private readonly List<Piece> _pieces = [];

    /// <summary>Los trozos de cada copia, por número.</summary>
    private readonly Dictionary<ulong, List<Piece>> _byPeer = [];

    /// <summary>Todo lo que ha pasado, en el orden en que se supo aquí: siempre después de aquello de lo que depende.</summary>
    private readonly List<Change> _log = [];

    /// <summary>El siguiente número de cada copia: hasta ahí se tiene todo.</summary>
    private readonly Dictionary<ulong, uint> _seen = [];

    /// <summary>Lo que llegó antes que algo de lo que depende.</summary>
    private readonly List<Change> _early = [];

    private readonly History _undo = new();
    private readonly History _redo = new();

    /// <param name="initial">El texto con el que empieza quien invita; quien entra empieza sin nada y lo recibe.</param>
    /// <param name="me">Distingue los cambios de esta copia. Dos copias nunca pueden usar el mismo.</param>
    public SharedText(string initial = "", ulong? me = null)
    {
        _me = me ?? BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) | 1;
        if (initial.Length > 0)
        {
            Insert(0, initial);
        }
    }

    /// <summary>Lo largo que es el texto que se ve.</summary>
    public int Length { get; private set; }

    /// <summary>Con más cambios esperando a otros, el mensaje no es de una copia de verdad.</summary>
    private const int MostEarly = 100_000;

    /// <summary>Lo tecleado se junta en trozos de hasta este largo: menos trozos que recorrer sin copiar mucho cada vez.</summary>
    private const int MostJoined = 64;

    public bool CanUndo => _undo.Any;

    public bool CanRedo => _redo.Any;

    public override string ToString() => string.Create(Length, _pieces, static (span, pieces) =>
    {
        foreach (var piece in pieces)
        {
            if (!piece.Gone)
            {
                piece.Text.Span.CopyTo(span);
                span = span[piece.Length..];
            }
        }
    });

    /// <summary>Lo que esta copia ya tiene, para que otra sepa qué le falta.</summary>
    public IReadOnlyDictionary<ulong, uint> Seen => _seen;

    /// <summary>Lo que le falta a una copia que tiene <paramref name="seen"/>.</summary>
    public byte[] Missing(IReadOnlyDictionary<ulong, uint> seen)
    {
        var missing = new List<Change>();
        foreach (var change in _log)
        {
            var known = seen.GetValueOrDefault(change.Id.Peer);
            if (change.End > known)
            {
                missing.Add(change.Id.Number >= known ? change : change.From((int)(known - change.Id.Number)));
            }
        }

        return ChangeCode.Write(missing);
    }

    /// <summary>Un cambio de quien usa esta copia.</summary>
    /// <param name="joined">Se deshace junto con el anterior, como lo tecleado seguido.</param>
    /// <returns>Lo que hay que mandar a los demás.</returns>
    public byte[] Edit(Splice change, bool joined = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(change.Offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(change.Offset + change.Removed, Length);
        _redo.Clear();
        return Record(_undo, joined, steps =>
        {
            Remove(change.Offset, change.Removed, steps);
            if (change.Inserted.Length > 0)
            {
                steps.Add(new Step(Insert(change.Offset, change.Inserted), change.Inserted.Length, null));
            }
        });
    }

    /// <summary>Junta lo que mandó otra copia.</summary>
    /// <returns>Lo que cambió aquí, para aplicarlo en ese orden; vacío si ya se tenía.</returns>
    /// <exception cref="InvalidDataException">Lo recibido no es de una copia de verdad. Lo bueno que venía antes sí se juntó.</exception>
    public List<Splice> Apply(ReadOnlySpan<byte> update)
    {
        var splices = new List<Splice>();
        _early.AddRange(ChangeCode.Read(update));
        for (var moved = true; moved && _early.Count > 0;)
        {
            moved = false;
            var waiting = 0;
            foreach (var arrived in _early)
            {
                var known = _seen.GetValueOrDefault(arrived.Id.Peer);
                if (arrived.End <= known)
                {
                    continue;
                }

                var change = arrived.Id.Number >= known ? arrived : arrived.From((int)(known - arrived.Id.Number));
                if (change.Id.Number == known && Ready(change))
                {
                    Integrate(change, splices);
                    moved = true;
                }
                else
                {
                    CollectionsMarshal.AsSpan(_early)[waiting++] = arrived;
                }
            }

            _early.RemoveRange(waiting, _early.Count - waiting);
        }

        if (_early.Count > MostEarly)
        {
            _early.Clear();
            throw new InvalidDataException("llegaron cambios de un documento distinto.");
        }

        return splices;
    }

    /// <summary>Deshace lo último de quien usa esta copia, sin tocar lo de los demás.</summary>
    /// <returns>Lo que cambió aquí y lo que hay que mandar.</returns>
    public (List<Splice> Changes, byte[] Update) Undo() => Replay(_undo, _redo);

    /// <inheritdoc cref="Undo"/>
    public (List<Splice> Changes, byte[] Update) Redo() => Replay(_redo, _undo);

    /// <summary>El carácter que hay antes de <paramref name="offset"/>: sirve para señalar ese sitio en cualquier copia.</summary>
    public CharId Mark(int offset)
    {
        var left = Math.Clamp(offset, 0, Length);
        if (left == 0)
        {
            return CharId.None;
        }

        foreach (var piece in _pieces)
        {
            if (piece.Gone)
            {
                continue;
            }

            if (left <= piece.Length)
            {
                return piece.Id.Plus(left - 1);
            }

            left -= piece.Length;
        }

        return CharId.None;
    }

    /// <summary>Dónde está ahora una marca; <c>null</c> si es de algo que aún no ha llegado.</summary>
    public int? Find(CharId mark)
    {
        if (mark == CharId.None)
        {
            return 0;
        }

        if (PieceOf(mark) is not { } wanted)
        {
            return null;
        }

        var offset = 0;
        foreach (var piece in _pieces)
        {
            if (ReferenceEquals(piece, wanted))
            {
                return piece.Gone ? offset : offset + (int)(mark.Number - piece.Id.Number) + 1;
            }

            offset += piece.Gone ? 0 : piece.Length;
        }

        return null;
    }

    private byte[] Record(History history, bool joined, Action<List<Step>> change)
    {
        var from = _seen.GetValueOrDefault(_me);
        change(history.Open(joined));
        return Since(from);
    }

    private byte[] Since(uint number)
    {
        // Lo recién hecho está al final del registro, pero puede haberse unido a un cambio anterior.
        var first = _log.Count;
        while (first > 0 && _log[first - 1] is var change && change.Id.Peer == _me && change.End > number)
        {
            first--;
        }

        return ChangeCode.Write(_log[first..].ConvertAll(c => c.Id.Number >= number ? c : c.From((int)(number - c.Id.Number))));
    }

    private (List<Splice>, byte[]) Replay(History from, History to)
    {
        var splices = new List<Splice>();
        var number = _seen.GetValueOrDefault(_me);
        if (from.Take() is { } steps)
        {
            var inverse = to.Open(joined: false);
            while (steps.Count > 0)
            {
                var step = steps[^1];
                steps.RemoveAt(steps.Count - 1);
                if (step.Text is null)
                {
                    // Lo que se escribió se quita, si alguien no lo quitó antes. De atrás hacia delante.
                    foreach (var (offset, length) in Visible(step.Id, step.Length))
                    {
                        splices.Add(new Splice(offset, length, string.Empty));
                        Remove(offset, length, inverse);
                    }
                }
                else
                {
                    // Lo que se borró vuelve justo a su sitio, con nombres nuevos que lo de antes en la lista debe conocer.
                    var at = After(step.Id.Plus(step.Length - 1));
                    splices.Add(new Splice(OffsetOf(at), 0, step.Text));
                    var id = InsertAt(at, step.Text);
                    var renamed = new Renamed(step.Id, step.Length, id);
                    renamed.In(steps);
                    from.Rename(renamed);
                    to.Rename(renamed);
                    inverse.Add(new Step(id, step.Length, null));
                }
            }

            to.DropEmpty();
        }

        return (splices, Since(number));
    }

    /// <summary>Dónde se ve ahora lo que se escribió con esos nombres, de atrás hacia delante.</summary>
    private List<(int Offset, int Length)> Visible(CharId id, int length)
    {
        var found = new List<(int, int)>();
        var offset = 0;
        foreach (var piece in _pieces)
        {
            if (piece.Gone)
            {
                continue;
            }

            if (piece.Id.Peer == id.Peer)
            {
                var start = Math.Max(piece.Id.Number, id.Number);
                var end = Math.Min(piece.Id.Number + (uint)piece.Length, id.Number + (uint)length);
                if (start < end)
                {
                    found.Add((offset + (int)(start - piece.Id.Number), (int)(end - start)));
                }
            }

            offset += piece.Length;
        }

        found.Reverse();
        return found;
    }

    private CharId Insert(int offset, string text)
    {
        // Entre qué dos caracteres nace, contando los borrados: así todas las copias lo ponen en el mismo hueco.
        var at = 0;
        for (var left = offset; left > 0; at++)
        {
            var piece = _pieces[at];
            if (piece.Gone)
            {
                continue;
            }

            if (piece.Length > left)
            {
                Split(at, left);
            }

            left -= _pieces[at].Length;
        }

        return InsertAt(at, text);
    }

    private CharId InsertAt(int at, string text)
    {
        var left = at > 0 ? _pieces[at - 1].Last : CharId.None;
        var right = at < _pieces.Count ? _pieces[at].Id : CharId.None;
        var id = new CharId(_me, _seen.GetValueOrDefault(_me));
        Add(new Change(id, left, right, text.AsMemory(), 0));
        Place(at, new Piece(id, left, right, text.AsMemory()));
        return id;
    }

    private void Remove(int offset, int length, List<Step> steps)
    {
        var at = 0;
        var skip = offset;
        while (length > 0)
        {
            var piece = _pieces[at];
            if (piece.Gone)
            {
                at++;
                continue;
            }

            if (skip >= piece.Length)
            {
                skip -= piece.Length;
                at++;
                continue;
            }

            if (skip > 0)
            {
                Split(at++, skip);
                skip = 0;
                piece = _pieces[at];
            }

            if (piece.Length > length)
            {
                Split(at, length);
            }

            Hide(piece);
            Add(new Change(new CharId(_me, _seen.GetValueOrDefault(_me)), piece.Id, CharId.None, default, piece.Length));
            steps.Add(new Step(piece.Id, piece.Length, piece.Text.ToString()));
            length -= piece.Length;
            at++;
        }
    }

    private void Hide(Piece piece)
    {
        piece.Gone = true;
        Length -= piece.Length;
    }

    private bool Ready(Change change) => change.Erased > 0
        ? _seen.GetValueOrDefault(change.Left.Peer) >= (ulong)change.Left.Number + (uint)change.Erased
        : Has(change.Left) && Has(change.Right);

    private bool Has(CharId id) => id == CharId.None || _seen.GetValueOrDefault(id.Peer) > id.Number;

    private void Integrate(Change change, List<Splice> splices)
    {
        if (change.Erased > 0)
        {
            for (var (id, left) = (change.Left, change.Erased); left > 0;)
            {
                var piece = Need(id);
                var at = IndexOf(piece);
                if (id.Number > piece.Id.Number)
                {
                    Split(at, (int)(id.Number - piece.Id.Number));
                    piece = _pieces[++at];
                }

                if (piece.Length > left)
                {
                    Split(at, left);
                }

                if (!piece.Gone)
                {
                    splices.Add(new Splice(OffsetOf(at), piece.Length, string.Empty));
                    Hide(piece);
                }

                left -= piece.Length;
                id = id.Plus(piece.Length);
            }

            Add(change);
            return;
        }

        var place = Where(change);
        splices.Add(new Splice(OffsetOf(place), 0, change.Text.ToString()));
        Add(change);
        Place(place, new Piece(change.Id, change.Left, change.Right, change.Text));
    }

    /// <summary>
    /// Dónde va un texto cuando otros nacieron en el mismo hueco. El orden sale igual en todas las copias y no mezcla lo que cada
    /// quien escribió seguido (la regla de YATA, con el arreglo de Yjs para el lado derecho).
    /// </summary>
    private int Where(Change change)
    {
        var place = change.Left == CharId.None ? 0 : After(change.Left);
        var right = change.Right == CharId.None ? _pieces.Count : Before(change.Right);
        if (right < place)
        {
            throw new InvalidDataException("un cambio nace en un sitio imposible.");
        }

        var (left, end) = (Position(change.Left, before: true), Position(change.Right, before: false));
        var skipping = false;
        for (var i = place; ; i++)
        {
            if (!skipping)
            {
                place = i;
            }

            if (i >= right)
            {
                return place;
            }

            var other = _pieces[i];
            var otherLeft = Position(other.Left, before: true);
            if (otherLeft < left)
            {
                return place;
            }

            if (otherLeft == left)
            {
                var otherEnd = Position(other.Right, before: false);
                if (otherEnd == end && change.Id.Peer < other.Id.Peer)
                {
                    return place;
                }

                skipping = otherEnd < end;
            }
        }
    }

    /// <summary>El lugar de un carácter entre todos, también los borrados.</summary>
    private long Position(CharId id, bool before)
    {
        if (id == CharId.None)
        {
            return before ? -1 : long.MaxValue;
        }

        var piece = Need(id);
        return ((long)IndexOf(piece) << 32) + (id.Number - piece.Id.Number);
    }

    /// <summary>El índice que queda justo después de un carácter, partiendo su trozo si hace falta.</summary>
    private int After(CharId id)
    {
        var piece = Need(id);
        var at = IndexOf(piece);
        if (id != piece.Last)
        {
            Split(at, (int)(id.Number - piece.Id.Number) + 1);
        }

        return at + 1;
    }

    /// <summary>El índice donde empieza un carácter, partiendo su trozo si hace falta.</summary>
    private int Before(CharId id)
    {
        var piece = Need(id);
        var at = IndexOf(piece);
        if (id == piece.Id)
        {
            return at;
        }

        Split(at, (int)(id.Number - piece.Id.Number));
        return at + 1;
    }

    private void Split(int at, int length)
    {
        var piece = _pieces[at];
        var rest = new Piece(piece.Id.Plus(length), piece.Id.Plus(length - 1), piece.Right, piece.Text[length..]) { Gone = piece.Gone };
        piece.Text = piece.Text[..length];
        _pieces.Insert(at + 1, rest);
        var own = _byPeer[piece.Id.Peer];
        own.Insert(Search(own, piece.Id.Number) + 1, rest);
    }

    private void Place(int at, Piece piece)
    {
        Length += piece.Length;
        if (at > 0 && _pieces[at - 1] is var before && before.Joins(piece))
        {
            before.Text = string.Concat(before.Text.Span, piece.Text.Span).AsMemory();
            return;
        }

        _pieces.Insert(at, piece);
        if (!_byPeer.TryGetValue(piece.Id.Peer, out var own))
        {
            _byPeer[piece.Id.Peer] = own = [];
        }

        own.Add(piece);
    }

    /// <summary>Apunta un cambio; lo tecleado seguido se une al anterior.</summary>
    private void Add(Change change)
    {
        if (_log.Count > 0 && _log[^1] is var last && last.Id.Peer == change.Id.Peer && last.End == change.Id.Number && last.Erased == 0 && change.Erased == 0
            && change.Left == last.Id.Plus(last.Text.Length - 1) && change.Right == last.Right && last.Text.Length + change.Text.Length <= MostJoined)
        {
            _log[^1] = last with { Text = string.Concat(last.Text.Span, change.Text.Span).AsMemory() };
        }
        else
        {
            _log.Add(change);
        }

        _seen[change.Id.Peer] = change.End;
    }

    private Piece Need(CharId id) => PieceOf(id) ?? throw new InvalidDataException("un cambio señala un texto que no existe.");

    private Piece? PieceOf(CharId id)
    {
        if (!_byPeer.TryGetValue(id.Peer, out var own))
        {
            return null;
        }

        var at = Search(own, id.Number);
        return at >= 0 && id.Number < own[at].Id.Number + (uint)own[at].Length ? own[at] : null;
    }

    /// <summary>El último trozo que empieza en ese número o antes.</summary>
    private static int Search(List<Piece> own, uint number)
    {
        var (low, high) = (0, own.Count - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (own[middle].Id.Number <= number)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return high;
    }

    private int IndexOf(Piece piece)
    {
        var pieces = CollectionsMarshal.AsSpan(_pieces);
        for (var i = 0; i < pieces.Length; i++)
        {
            if (ReferenceEquals(pieces[i], piece))
            {
                return i;
            }
        }

        return -1;
    }

    private int OffsetOf(int at)
    {
        var offset = 0;
        foreach (var piece in CollectionsMarshal.AsSpan(_pieces)[..at])
        {
            offset += piece.Gone ? 0 : piece.Length;
        }

        return offset;
    }

    /// <summary>Un trozo de texto que nació seguido.</summary>
    private sealed class Piece(CharId id, CharId left, CharId right, ReadOnlyMemory<char> text)
    {
        public readonly CharId Id = id;
        public readonly CharId Left = left;
        public readonly CharId Right = right;
        public ReadOnlyMemory<char> Text = text;
        public bool Gone;

        public int Length => Text.Length;

        public CharId Last => Id.Plus(Text.Length - 1);

        /// <summary>Si <paramref name="next"/> es lo que se tecleó enseguida: cabe en el mismo trozo.</summary>
        public bool Joins(Piece next) => !Gone && next.Left == Last && next.Id == Id.Plus(Length) && next.Right == Right && Length + next.Length <= MostJoined;
    }

    /// <summary>Algo que se puede deshacer: lo escrito con esos nombres o, con <paramref name="Text"/>, lo borrado que los tenía.</summary>
    private readonly record struct Step(CharId Id, int Length, string? Text);

    /// <summary>Lo borrado que volvió tiene nombres nuevos: lo que decía «lo que escribí» debe encontrarlo.</summary>
    private readonly record struct Renamed(CharId Old, int Length, CharId New)
    {
        public void In(List<Step> steps)
        {
            for (var i = steps.Count - 1; i >= 0; i--)
            {
                var step = steps[i];
                if (step.Text is not null || step.Id.Peer != Old.Peer)
                {
                    continue;
                }

                var start = Math.Max(step.Id.Number, Old.Number);
                var end = Math.Min(step.Id.Number + (uint)step.Length, Old.Number + (uint)Length);
                if (start >= end)
                {
                    continue;
                }

                var before = (int)(start - step.Id.Number);
                var after = step.Length - before - (int)(end - start);
                steps[i] = new Step(New.Plus((int)(start - Old.Number)), (int)(end - start), null);
                if (after > 0)
                {
                    steps.Insert(i + 1, new Step(new CharId(Old.Peer, end), after, null));
                }

                if (before > 0)
                {
                    steps.Insert(i, new Step(step.Id, before, null));
                }
            }
        }
    }

    private sealed class History
    {
        private const int Most = 1000;
        private readonly List<List<Step>> _groups = [];

        public bool Any => _groups.Count > 0;

        public void Clear() => _groups.Clear();

        public List<Step> Open(bool joined)
        {
            if (!joined || _groups.Count == 0)
            {
                _groups.Add([]);
                if (_groups.Count > Most)
                {
                    _groups.RemoveAt(0);
                }
            }

            return _groups[^1];
        }

        public List<Step>? Take()
        {
            if (_groups.Count == 0)
            {
                return null;
            }

            var last = _groups[^1];
            _groups.RemoveAt(_groups.Count - 1);
            return last;
        }

        public void Rename(Renamed renamed)
        {
            foreach (var group in _groups)
            {
                renamed.In(group);
            }
        }

        public void DropEmpty()
        {
            if (_groups.Count > 0 && _groups[^1].Count == 0)
            {
                _groups.RemoveAt(_groups.Count - 1);
            }
        }
    }
}
