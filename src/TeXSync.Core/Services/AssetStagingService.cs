// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Core.Models;

namespace TeXSync.Core.Services;

public sealed record StagedAsset(string FullPath, string RelativePath, string FileName);

public sealed class AssetStagingService : IDisposable
{
    private DirectoryInfo? draft;

    public Task<StagedAsset> StageDraftAsync(string source, CancellationToken cancellationToken = default)
    {
        draft ??= Directory.CreateTempSubdirectory("texsync-assets-");
        return StageAsync(draft.FullName, source, cancellationToken);
    }

    public void Dispose()
    {
        draft?.Delete(recursive: true);
        draft = null;
    }

    public async Task<StagedAsset> StageAsync(string projectRoot, string source, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(projectRoot) || !Directory.Exists(projectRoot))
        {
            throw new ArgumentException("Se requiere una carpeta de proyecto existente.", nameof(projectRoot));
        }
        var directory = projectRoot;
        foreach (var component in ProjectStorageSettings.StagingDirectory.Split('/'))
        {
            directory = Path.Combine(directory, component);
            var info = Directory.CreateDirectory(directory);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("La carpeta staging debe ser local al proyecto.");
            }
        }

        if (new FileInfo(source).Length > 8 * 1024 * 1024)
        {
            throw new IOException("La imagen supera el límite de 8 MB de TeXSync.");
        }
        var original = Sanitize(Path.GetFileName(source));
        var extension = Path.GetExtension(original);
        var stem = Path.GetFileNameWithoutExtension(original);
        var temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var input = File.OpenRead(source))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }
            var hash = await HashAsync(temporary, cancellationToken).ConfigureAwait(false);
            for (var suffix = 1; ; suffix++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = suffix == 1 ? original : $"{stem}-{suffix}{extension}";
                var target = Path.Combine(directory, name);
                try
                {
                    File.Move(temporary, target);
                }
                catch (IOException) when (File.Exists(target))
                {
                    if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new IOException("El activo existente debe ser local al proyecto.");
                    }
                    var existingHash = await HashAsync(target, cancellationToken).ConfigureAwait(false);
                    if (!hash.AsSpan().SequenceEqual(existingHash))
                    {
                        continue;
                    }
                }
                return new StagedAsset(target, $"{ProjectStorageSettings.StagingDirectory}/{name}", name);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task<byte[]> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static string Sanitize(string name)
    {
        var safe = Regex.Replace(name.Normalize(NormalizationForm.FormC), @"[^\p{L}\p{M}\p{Nd} ._-]+", "_").Trim(' ', '.');
        if (safe.Length == 0)
        {
            throw new ArgumentException("La imagen necesita un nombre de archivo.", nameof(name));
        }
        if (Regex.IsMatch(safe.Split('.')[0].TrimEnd(), @"\A(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            safe = "_" + safe;
        }
        var extension = Path.GetExtension(safe);
        if (safe.Length > 180 && extension.Length < 20)
        {
            var limit = 180 - extension.Length;
            safe = safe[..(char.IsHighSurrogate(safe[limit - 1]) ? limit - 1 : limit)] + extension;
        }
        return safe;
    }
}
