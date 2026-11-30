// SPDX-License-Identifier: Apache-2.0
using TeXSync.Interop;

namespace TeXSync.Core.Services;

public sealed class LatexCompletionService(LatexDistributionService distributions)
{
    private LatexDistribution? previous;
    private Task<string[]>? installed;

    public void Invalidate() => installed = null;

    public async Task<IReadOnlyList<LatexEditorCompletion>> GetAsync(string source, int caret, string? project,
        string? file, LatexDistribution? distribution)
    {
        var packages = Array.Empty<string>();
        if (distribution is { HasPackageManager: true })
        {
            if (installed is null || previous != distribution)
            {
                installed = ReadInstalledAsync(distribution);
                previous = distribution;
            }
            // Commands and local symbols are available while tlmgr enumerates its packages.
            if (installed.IsCompletedSuccessfully)
            {
                packages = installed.Result;
            }
        }
        var cursor = LatexSourceOffsets.ByteOffset(source, caret);
        return await Task.Run(() =>
        {
            using var session = new DocumentSession();
            return session.CompleteLatexSource(source, cursor, project, file, packages);
        }).ConfigureAwait(false);
    }

    private async Task<string[]> ReadInstalledAsync(LatexDistribution distribution)
    {
        try
        {
            return await distributions.ListPackagesAsync(distribution, installedOnly: true).ConfigureAwait(false);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return [];
        }
    }
}
