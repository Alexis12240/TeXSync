using System.Net;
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
        if (file.Length > size)
        {
            file.SetLength(0);
        }

        file.Seek(0, SeekOrigin.End);
        if (file.Length == size)
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (file.Length > 0)
        {
            request.Headers.Range = new(file.Length, null);
        }

        // Sin límite para todo el archivo, pero sí para cada trozo: una conexión muerta no deja esperando para siempre.
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            patience.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, patience.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                file.SetLength(0);
            }

            await using var body = await response.Content.ReadAsStreamAsync(patience.Token).ConfigureAwait(false);
            var buffer = new byte[128 * 1024];
            while (true)
            {
                patience.CancelAfter(TimeSpan.FromSeconds(30));
                var read = await body.ReadAsync(buffer, patience.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }

                if (file.Length + read > size)
                {
                    throw new InvalidDataException("La descarga es más grande que lo publicado.");
                }

                await file.WriteAsync(buffer.AsMemory(0, read), patience.Token).ConfigureAwait(false);
                progress?.Report((double)file.Length / size);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("La conexión dejó de responder.");
        }
    }

    private static async Task<bool> IsGoodAsync(string path, long size, string sha256, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        return file.Length == size && Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }
}
