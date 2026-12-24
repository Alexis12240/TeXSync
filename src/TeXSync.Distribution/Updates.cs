using System.Net;

namespace TeXSync.Distribution;

/// <summary>Busca versiones nuevas en el canal elegido y descarga su instalador.</summary>
public static class Updates
{
    /// <summary>Falso mientras TeXSync no tenga su clave: aún no se publica nada.</summary>
    public static bool AreSetUp => ChannelFile.PublicKeys.Length > 0;

    /// <summary>
    /// La versión más nueva del canal; <c>null</c> si aún no hay ninguna. En el preliminar cuentan también las estables, para
    /// que nadie se quede en una prueba cuando sale la definitiva.
    /// </summary>
    public static async Task<Release?> LatestAsync(UpdateChannel channel, CancellationToken token = default)
    {
        var stable = await ReadAsync(UpdateChannel.Stable, token).ConfigureAwait(false);
        var preview = channel == UpdateChannel.Preview ? await ReadAsync(UpdateChannel.Preview, token).ConfigureAwait(false) : null;
        return stable is null || (preview is not null && preview.Number > stable.Number) ? preview ?? stable : stable;
    }

    /// <summary>Descarga el instalador y devuelve dónde quedó, ya comprobado.</summary>
    public static async Task<string> FetchAsync(Release release, string folder, IProgress<double>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        var path = Path.Combine(folder, $"TeXSync-{release.Number}.exe");
        if (Directory.Exists(folder))
        {
            // Los instaladores de versiones anteriores ya no sirven.
            foreach (var old in Directory.EnumerateFiles(folder, "TeXSync-*").Where(f => !f.StartsWith(path, StringComparison.OrdinalIgnoreCase)))
            {
                File.Delete(old);
            }
        }

        await Download.ToFileAsync(release.Installer, path, release.Size, release.Sha256, progress, token).ConfigureAwait(false);
        return path;
    }

    private static async Task<Release?> ReadAsync(UpdateChannel channel, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var response = await Download.Http.GetAsync(ChannelFile.Address(channel), HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(64 * 1024, limit.Token).ConfigureAwait(false);
            return ChannelFile.Read(await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false), channel, ChannelFile.PublicKeys);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("GitHub no respondió.");
        }
    }
}
