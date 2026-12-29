using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Threading;
using TeXSync.Distribution;

namespace TeXSync.App;

/// <summary>Si los fallos se cuentan a quien hace TeXSync.</summary>
internal enum ReportChoice
{
    /// <summary>Aún no se ha contestado: no sale nada.</summary>
    Ask,
    Always,
    Never,
}

/// <summary>
/// Los reportes anónimos de este equipo: los que esperan y los que ya salieron. Van a un buzón (<c>tools/buzon</c>), que los junta y los
/// pone en GitHub con una llave que solo tiene él. El mismo fallo sale una vez por versión, y no más de <see cref="MaxPerDay"/> al día.
/// Los que cierran TeXSync o no encuentran Internet esperan al siguiente arranque.
/// </summary>
internal static class FaultReports
{
    internal const int MaxPerDay = 10;

    private const int MaxKept = 100;

    private static readonly Lock Turn = new();
    private static readonly SemaphoreSlim Sending = new(1, 1);

    private static readonly Lazy<HttpClient> Http = new(() => new(Connection.NewHandler()) { Timeout = TimeSpan.FromSeconds(30), DefaultRequestHeaders = { { "User-Agent", "TeXSync" } } });

    private static List<KeptReport>? _kept;

    /// <summary>El buzón. Sin él, como en las pruebas, no se guarda, no se pregunta ni se manda nada.</summary>
    internal static Uri? Mailbox { get; set; } = new("https://texsync-buzon.texsync.workers.dev/");

    internal static string Folder { get; set; } = UserFolder.Local;

    /// <summary>Se produce al cambiar lo que hay, en el hilo de la interfaz.</summary>
    public static event Action? Changed;

    public static bool AreSetUp => Mailbox is not null;

    /// <summary>Hay un fallo por el que aún no se ha preguntado, y nadie ha dicho si se cuentan.</summary>
    public static bool MustAsk => AreSetUp && Settings.Reports == ReportChoice.Ask && Next is not null;

    /// <summary>El fallo por el que preguntar, el más nuevo.</summary>
    public static FaultReport? Next => All.LastOrDefault(k => !k.Sent && !k.Asked && !k.Report.IsWritten)?.Report;

    public static FaultReport? LastSent => All.LastOrDefault(k => k.Sent)?.Report;

    private static string KeptFile => Path.Combine(Folder, "reportes.json");

    private static KeptReport[] All
    {
        get
        {
            lock (Turn)
            {
                return [.. _kept ??= Read()];
            }
        }
    }

    /// <summary>Anota un fallo y, si se dijo que sí, lo manda.</summary>
    /// <param name="quiet">Sale si ya se dijo que sí, pero no es motivo para preguntar.</param>
    /// <returns>Verdadero si se manda.</returns>
    public static bool Add(Exception fault, string format, bool closed, bool quiet = false)
    {
        if (!AreSetUp || Settings.Reports == ReportChoice.Never)
        {
            return false;
        }

        var report = FaultReport.Of(fault, format, closed);
        lock (Turn)
        {
            _kept ??= Read();
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            if (_kept.Any(k => k.Report.Id == report.Id && k.Report.Version == report.Version) || _kept.Count(k => k.Day == today && !k.Report.IsWritten) >= MaxPerDay)
            {
                return false;
            }

            Keep(new(report, today, Sent: false, Asked: quiet || _kept.Any(k => k.Asked && k.Report.Id == report.Id)));
        }

        if (Settings.Reports != ReportChoice.Always)
        {
            return false;
        }

        if (!closed)
        {
            _ = SendAsync();
        }

        return true;
    }

    /// <summary>Manda lo que escribió una persona; falso si no se pudo ahora y saldrá en otro arranque.</summary>
    public static async Task<bool> SendAsync(FaultReport written)
    {
        lock (Turn)
        {
            _kept ??= Read();
            Keep(new(written, DateOnly.FromDateTime(DateTime.UtcNow), Sent: false, Asked: false));
        }

        await SendAsync().ConfigureAwait(false);
        return All.All(k => !ReferenceEquals(k.Report, written)) || All.Any(k => ReferenceEquals(k.Report, written) && k.Sent);
    }

    /// <summary>«Ahora no»: por los fallos que hay no se vuelve a preguntar. Esperan, por si se dice que sí en Configuración.</summary>
    public static void Postpone()
    {
        lock (Turn)
        {
            _kept = [.. (_kept ?? Read()).Select(k => k with { Asked = true })];
            Write();
        }
    }

    /// <summary>La respuesta de la persona: sale lo que esperaba o se borra.</summary>
    public static void Answer(ReportChoice choice)
    {
        Settings.Reports = choice;
        if (choice == ReportChoice.Always)
        {
            _ = SendAsync();
        }
        else if (choice == ReportChoice.Never)
        {
            lock (Turn)
            {
                _kept ??= Read();
                _kept.RemoveAll(k => !k.Sent && !k.Report.IsWritten);
                Write();
            }

            Say();
        }
    }

    /// <summary>Manda lo que espera. Los fallos, solo si se dijo que sí; lo que escribió una persona ya lo mandó ella.</summary>
    public static async Task SendAsync()
    {
        if (Mailbox is not { } mailbox)
        {
            return;
        }

        await Sending.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var kept in All.Where(k => !k.Sent))
            {
                // Se mira en cada uno: pudo decirse que no entretanto.
                if (!kept.Report.IsWritten && Settings.Reports != ReportChoice.Always)
                {
                    continue;
                }

                using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(kept.Report, ReportJson.Default.FaultReport)) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };
                using var answer = await Http.Value.PostAsync(mailbox, content).ConfigureAwait(false);

                // Lo que el buzón no entiende no lo entenderá otro día; si está lleno o caído, sí.
                if (!answer.IsSuccessStatusCode && answer.StatusCode != HttpStatusCode.BadRequest)
                {
                    return;
                }

                lock (Turn)
                {
                    if (_kept!.FindIndex(k => ReferenceEquals(k.Report, kept.Report)) is >= 0 and var at)
                    {
                        _kept[at] = kept with { Sent = true };
                        Write();
                    }
                }

                Say();
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            // Sin Internet, espera a otro arranque.
        }
        finally
        {
            Sending.Release();
        }
    }

    /// <summary>Olvida lo leído, para que las pruebas empiecen de nuevo.</summary>
    internal static void Forget()
    {
        lock (Turn)
        {
            _kept = null;
        }
    }

    private static void Say() => Dispatcher.UIThread.Post(() => Changed?.Invoke());

    private static void Keep(KeptReport report)
    {
        _kept!.Add(report);
        _kept.RemoveRange(0, Math.Max(0, _kept.Count - MaxKept));
        Write();
    }

    private static List<KeptReport> Read()
    {
        try
        {
            return File.Exists(KeptFile) ? JsonSerializer.Deserialize(File.ReadAllBytes(KeptFile), ReportJson.Default.ListKeptReport) ?? [] : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static void Write()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(KeptFile + ".tmp", JsonSerializer.SerializeToUtf8Bytes(_kept!, ReportJson.Default.ListKeptReport));
            File.Move(KeptFile + ".tmp", KeptFile, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Sin poder anotarlo se sigue igual.
        }
    }
}

/// <param name="Day">El día en que pasó. Se queda en este equipo.</param>
/// <param name="Asked">Por este fallo no se pregunta, o no se pregunta más.</param>
internal sealed record KeptReport(FaultReport Report, DateOnly Day, bool Sent, bool Asked);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(FaultReport))]
[JsonSerializable(typeof(List<KeptReport>))]
internal sealed partial class ReportJson : JsonSerializerContext;
