using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Agent;

/// <summary>Un cambio propuesto, contado sobre el documento de la persona, no sobre lo ya propuesto.</summary>
/// <param name="Before">Lo que hay justo antes, para volver a encontrar el sitio si el documento cambió.</param>
/// <param name="After">Lo que hay justo después.</param>
public sealed record Change(int Proposal, int Start, string Old, string New, string Before, string After);

/// <summary>Un grupo de cambios con su motivo; se aceptan o se rechazan juntos.</summary>
/// <param name="Risks">Lo que la persona debe mirar dos veces.</param>
public sealed record Proposal(int Number, string Reason, ImmutableArray<string> Risks);

/// <summary>
/// El documento de la persona y, aparte, lo que el agente propone. El documento nunca se escribe desde aquí: solo
/// <see cref="Accept"/>, que llama la persona.
/// </summary>
public sealed class Draft
{
    private const int Around = 48;

    private readonly string _path;
    private readonly string _store;
    private readonly Encoding _encoding;
    private readonly Document _document;

    private Draft(string path, string store, string original, Encoding encoding, Document document)
    {
        (_path, _store, Original, _encoding, _document) = (path, store, original, encoding, document);
        NewLine = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    }

    public string Original { get; }

    public string NewLine { get; }

    public List<Proposal> Proposals { get; } = [];

    /// <summary>Sin solaparse y en el orden del documento.</summary>
    public List<Change> Changes { get; private set; } = [];

    /// <summary>Cambios que ya no encajan porque la persona tocó ese trozo.</summary>
    public int Lost { get; private set; }

    /// <summary>El documento con todo lo propuesto.</summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>Lo que guarda las propuestas: una carpeta de TeXSync, nunca la del documento.</summary>
    public static string Folder => Environment.GetEnvironmentVariable("TEXSYNC_PROPUESTAS") is { Length: > 0 } own
        ? own
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "TeXSync", "Propuestas");

    public static Draft Open(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        string text;
        Encoding encoding = new UTF8Encoding(bom);
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        }
        catch (DecoderFallbackException)
        {
            (text, encoding) = (Encoding.Latin1.GetString(bytes), Encoding.Latin1);
        }

        var store = Path.Combine(Folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16] + ".json");
        // El revisor solo le pide al documento su carpeta: con uno vacío basta, y así no hay que interpretar el grande.
        var draft = new Draft(path, store, text, encoding, LatexFile.Load([], Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path)));
        try
        {
            draft.Read();
        }
        catch (Exception exception) when (exception is JsonException or NullReferenceException or InvalidOperationException or FormatException)
        {
            // Sin esto, un archivo estropeado tiraba el servidor entero en cada llamada. No se borra: puede tener trabajo.
            throw new AgentException($"No se pueden leer las propuestas guardadas de este documento. Para empezar de nuevo, la persona puede quitar «{store}».");
        }

        return draft;
    }

    public ImmutableArray<LatexProblem> Problems(bool suggestions) => LatexCheck.Of(Text, _document, suggestions);

    /// <summary>Agrega una propuesta: <paramref name="edits"/> son trozos de <see cref="Text"/>, sin solaparse y en orden.</summary>
    public Proposal Add(IReadOnlyList<(int Start, int Length, string Text)> edits, string reason)
    {
        var number = Proposals.Count == 0 ? 1 : Proposals.Max(p => p.Number) + 1;
        var added = new List<Change>();
        foreach (var (start, length, text) in edits)
        {
            var from = ToOriginal(start, length);
            var old = Original.Substring(from, length);
            // Solo lo que cambia: así dos propuestas en la misma línea no se estorban.
            var fixedText = text.ReplaceLineEndings(NewLine);
            var head = old.AsSpan().CommonPrefixLength(fixedText);
            var tail = 0;
            while (tail < Math.Min(old.Length, fixedText.Length) - head && old[^(tail + 1)] == fixedText[^(tail + 1)])
            {
                tail++;
            }

            if (head == old.Length && head == fixedText.Length)
            {
                continue;
            }

            added.Add(new Change(number, from + head, old[head..^tail], fixedText[head..^tail],
                Original[Math.Max(0, from + head - Around)..(from + head)], Original[(from + length - tail)..Math.Min(Original.Length, from + length - tail + Around)]));
        }

        if (added.Count == 0)
        {
            throw new AgentException("Esos cambios dejan el documento igual: no hay nada que proponer.");
        }

        var proposal = new Proposal(number, reason, Risks.Of(added, Original.Length));
        Proposals.Add(proposal);
        Changes = [.. Changes.Concat(added).OrderBy(c => c.Start)];
        Text = Apply(Changes);
        Write();
        return proposal;
    }

    public void Withdraw(int number)
    {
        if (Proposals.RemoveAll(p => p.Number == number) == 0)
        {
            throw new AgentException($"No hay ninguna propuesta {number} pendiente.");
        }

        Changes.RemoveAll(c => c.Proposal == number);
        Text = Apply(Changes);
        Write();
    }

    /// <summary>La persona acepta: se escribe el documento, con una copia de cómo estaba.</summary>
    /// <returns>Dónde quedó la copia.</returns>
    public string Accept(IReadOnlySet<int> numbers)
    {
        if (Open(_path).Original != Original)
        {
            throw new AgentException("El documento cambió mientras decidías: vuelve a revisar las propuestas.");
        }

        var accepted = Apply(Changes.Where(c => numbers.Contains(c.Proposal)));
        var copy = Path.Combine(Folder, $"{Path.GetFileNameWithoutExtension(_path)}-antes-{DateTime.Now:yyyyMMdd-HHmmss-fff}{Path.GetExtension(_path)}");
        File.Copy(_path, copy);
        var encoding = _encoding.CodePage == Encoding.Latin1.CodePage && accepted.Any(c => c > '\u00FF') ? new UTF8Encoding(false) : _encoding;
        Replace(_path, accepted, encoding);
        Proposals.RemoveAll(p => numbers.Contains(p.Number));
        Changes.RemoveAll(c => numbers.Contains(c.Proposal));
        Write();
        return copy;
    }

    private string Apply(IEnumerable<Change> changes)
    {
        var (text, at) = (new StringBuilder(Original.Length + 256), 0);
        foreach (var change in changes)
        {
            text.Append(Original, at, change.Start - at).Append(change.New);
            at = change.Start + change.Old.Length;
        }

        return text.Append(Original, at, Original.Length - at).ToString();
    }

    /// <summary>Dónde está en el documento de la persona un trozo de <see cref="Text"/>.</summary>
    private int ToOriginal(int start, int length)
    {
        var shift = 0;
        foreach (var change in Changes)
        {
            var from = change.Start + shift;
            if (from >= start + length && (length > 0 || from > start))
            {
                break;
            }

            if (from + change.New.Length > start || (from == start && length == 0))
            {
                throw new AgentException($"Ese trozo ya lo cambia la propuesta {change.Proposal}, que está pendiente. Retírala con «retirar» y propón el cambio completo.");
            }

            shift += change.New.Length - change.Old.Length;
        }

        return start - shift;
    }

    // ---- En el disco ----

    private void Read()
    {
        if (File.Exists(_store) && JsonNode.Parse(File.ReadAllText(_store)) is JsonObject saved)
        {
            foreach (var node in saved["propuestas"]!.AsArray())
            {
                Proposals.Add(new Proposal((int)node!["numero"]!, (string)node["motivo"]!, [.. node["riesgos"]!.AsArray().Select(r => (string)r!)]));
            }

            var end = 0;
            foreach (var node in saved["cambios"]!.AsArray())
            {
                var change = new Change((int)node!["propuesta"]!, (int)node["inicio"]!, (string)node["quita"]!, (string)node["pone"]!, (string)node["antes"]!, (string)node["despues"]!);
                if (Place(change) is { } placed && placed.Start >= end)
                {
                    Changes.Add(placed);
                    end = placed.Start + placed.Old.Length;
                }
                else
                {
                    Lost++;
                }
            }

            Proposals.RemoveAll(p => !Changes.Exists(c => c.Proposal == p.Number));
        }

        Text = Apply(Changes);
    }

    /// <summary>El cambio en su sitio de ahora; <c>null</c> si la persona cambió ese trozo o ya no se sabe cuál es.</summary>
    private Change? Place(Change change)
    {
        var whole = change.Before + change.Old + change.After;
        var from = change.Start - change.Before.Length;
        if (from >= 0 && string.CompareOrdinal(Original, from, whole, 0, whole.Length) == 0)
        {
            return change;
        }

        // Con menos contexto si hace falta: la persona pudo tocar algo cercano. Siempre que solo haya un sitio posible.
        foreach (var around in new[] { Around, Around / 2, Around / 4 })
        {
            var before = change.Before[^Math.Min(around, change.Before.Length)..];
            var near = before + change.Old + change.After[..Math.Min(around, change.After.Length)];
            var found = Original.IndexOf(near, StringComparison.Ordinal);
            if (found >= 0)
            {
                return Original.IndexOf(near, found + 1, StringComparison.Ordinal) < 0 ? change with { Start = found + before.Length } : null;
            }
        }

        return null;
    }

    private void Write()
    {
        Directory.CreateDirectory(Folder);
        var saved = new JsonObject
        {
            ["documento"] = _path,
            ["propuestas"] = new JsonArray([.. Proposals.Select(p => (JsonNode)new JsonObject { ["numero"] = p.Number, ["motivo"] = p.Reason, ["riesgos"] = new JsonArray([.. p.Risks.Select(r => (JsonNode)r)]) })]),
            ["cambios"] = new JsonArray([.. Changes.Select(c => (JsonNode)new JsonObject
            {
                ["propuesta"] = c.Proposal,
                ["inicio"] = c.Start,
                ["quita"] = c.Old,
                ["pone"] = c.New,
                ["antes"] = c.Before,
                ["despues"] = c.After,
            })]),
        };
        Replace(_store, saved.ToJsonString(), new UTF8Encoding(false));
    }

    /// <summary>Escribe aparte y lo mueve al final: si algo se corta, queda lo de antes entero.</summary>
    private static void Replace(string path, string text, Encoding encoding)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, text, encoding);
        File.Move(temporary, path, overwrite: true);
    }
}
