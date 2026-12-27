using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace TeXSync.Distribution;

/// <summary>Descargas de las que se sabe de antemano el tamaño y la huella.</summary>
public static class Download
{
    internal static readonly HttpClient Http = new(Connection.NewHandler()) { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "TeXSync" } } };

    /// <summary>Lo que puede pasar al descargar, y no es un fallo de TeXSync.</summary>
    public static bool IsExpected(Exception exception) => exception is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException;

    /// <summary>
    /// Deja el archivo en <paramref name="path"/> solo cuando está entero y su huella coincide. Si se corta, la siguiente vez
    /// sigue desde donde iba.
    /// </summary>
    /// <param name="progress">De 0 a 1.</param>
    /// <exception cref="InvalidDataException">Lo descargado no es lo que se esperaba.</exception>
    public static async Task ToFileAsync(Uri address, string path, long size, string sha256, IProgress<double>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (File.Exists(path) && await IsGoodAsync(path, size, sha256, token).ConfigureAwait(false))
        {
            progress?.Report(1);
            return;
        }

        var part = $"{path}.{sha256[..8]}.parte";
        await FetchAsync(address, part, size, progress, token).ConfigureAwait(false);
        if (!await IsGoodAsync(part, size, sha256, token).ConfigureAwait(false))
        {
            File.Delete(part);
            throw new InvalidDataException("Lo descargado no coincide con lo publicado y se descartó. Vuelve a intentarlo.");
        }

        File.Move(part, path, overwrite: true);
    }

    private static async Task FetchAsync(Uri address, string part, long size, IProgress<double>? progress, CancellationToken token)
    {
        await using var file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        await FetchAsync(Http, Connection.Route, new Pace(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), 400_000), address, file, size, progress, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Descarga lo que falte. Si se detiene o va lento y el sitio tiene otra clase de direcciones, sigue por esas; si tampoco van
    /// mejor, vuelve a las primeras.
    /// </summary>
    internal static async Task FetchAsync(HttpClient http, Route route, Pace pace, Uri address, Stream file, long size, IProgress<double>? progress, CancellationToken token)
    {
        if (file.Length > size)
        {
            file.SetLength(0);
        }

        double? before = null;
        var place = new StrongBox<Uri?>(address);
        for (var turn = 0; file.Length < size; turn++)
        {
            var from = file.Length;
            double? slow = null;
            try
            {
                slow = await PartAsync(http, route, pace, address, place, file, size, turn, before, progress, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is HttpRequestException { StatusCode: null } or IOException or TimeoutException && !token.IsCancellationRequested)
            {
                // Se cortó: otra vuelta solo si se puede ir por otro lado, o si por el primero al menos llegaba algo.
                if (turn == 2 || (turn == 1 && before is not > 0) || !route.CanSwitch(place.Value))
                {
                    throw;
                }

                slow = file.Length > from ? 1 : 0;
            }

            if (slow is not { } speed)
            {
                return;
            }

            before = speed;
            route.Switch();
        }
    }

    /// <summary>Sigue la descarga desde donde iba.</summary>
    /// <returns><c>null</c> si terminó; si conviene seguir por otro lado, a cuántos bytes por segundo iba.</returns>
    private static async Task<double?> PartAsync(HttpClient http, Route route, Pace pace, Uri address, StrongBox<Uri?> place, Stream file, long size, int turn, double? before, IProgress<double>? progress, CancellationToken token)
    {
        file.Seek(0, SeekOrigin.End);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (file.Length > 0)
        {
            request.Headers.Range = new(file.Length, null);
        }

        // Sin límite para todo el archivo, pero sí para cada trozo: una conexión muerta no deja esperando para siempre.
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            patience.CancelAfter(pace.Dead);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, patience.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                file.SetLength(0);
            }

            // El archivo puede venir de otro sitio que el de la dirección: ese es el que cuenta.
            place.Value = response.RequestMessage?.RequestUri;
            var canLeave = turn < 2 && route.CanSwitch(place.Value);
            await using var body = await response.Content.ReadAsStreamAsync(patience.Token).ConfigureAwait(false);
            var buffer = new byte[128 * 1024];
            var clock = Stopwatch.StartNew();
            var start = file.Length;
            while (true)
            {
                patience.CancelAfter(canLeave ? pace.Stopped : pace.Dead);
                var read = await body.ReadAsync(buffer, patience.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    return file.Length < size ? throw new IOException("La descarga se cortó antes de terminar.") : null;
                }

                if (file.Length + read > size)
                {
                    throw new InvalidDataException("La descarga es más grande que lo publicado.");
                }

                await file.WriteAsync(buffer.AsMemory(0, read), patience.Token).ConfigureAwait(false);
                progress?.Report((double)file.Length / size);
                if (canLeave && clock.Elapsed >= pace.Trial)
                {
                    // Se mide una vez por lado; para lo poco que quede no vale la pena cambiar.
                    canLeave = false;
                    var speed = (file.Length - start) / clock.Elapsed.TotalSeconds;
                    if (before is { } other ? speed < other : speed < pace.Slow && size - file.Length > speed * pace.Trial.TotalSeconds)
                    {
                        return speed;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("La conexión dejó de responder.");
        }
    }

    /// <summary>Cuándo se deja un lado por el otro.</summary>
    /// <param name="Dead">Sin recibir nada, lo que se espera cuando no hay otro lado.</param>
    /// <param name="Stopped">Lo mismo, si lo hay.</param>
    /// <param name="Trial">Lo que se mide antes de juzgar la velocidad.</param>
    /// <param name="Slow">Bytes por segundo: por debajo se prueba el otro lado.</param>
    internal sealed record Pace(TimeSpan Dead, TimeSpan Stopped, TimeSpan Trial, double Slow);

    private static async Task<bool> IsGoodAsync(string path, long size, string sha256, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        return file.Length == size && Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }
}
