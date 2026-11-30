// SPDX-License-Identifier: Apache-2.0
using TeXSync.Core.Models;
using TeXSync.Core.Services;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class SharedFoundationsTests
{
    [Fact]
    public void RejectsOwnEchoesStaleChangesAndChangesFromPreviousDocuments()
    {
        var service = new DocumentSyncCoordinator();
        var left = Guid.NewGuid();
        var right = Guid.NewGuid();
        var change = service.Publish(left);

        Assert.True(service.ShouldApply(change, right, 0));
        Assert.True(service.IsEcho(change, left, change.Revision));
        Assert.False(service.ShouldApply(change, left, change.Revision));
        Assert.False(service.IsEcho(change, right, change.Revision));
        Assert.False(service.ShouldApply(change, right, change.Revision + 1));

        service.Reset();
        Assert.False(service.ShouldApply(change, right, 0));
        Assert.True(service.ShouldApply(service.Publish(right), left, 0));
    }

    [Fact]
    public void SettingsMergeIndividualPropertiesAndIgnoreProjectLuaConsent()
    {
        var root = Directory.CreateTempSubdirectory("texsync-settings-");
        try
        {
            var service = new SettingsService(Path.Combine(root.FullName, "global.json"));
            var defaults = service.Load();
            var global = defaults with
            {
                Theme = AppTheme.WarmCoal,
                Typography = defaults.Typography with { CodeFont = "Consolas" },
            };
            service.Save(defaults, global);
            service.Save(global, global with
            {
                KeepWhitePaperInDarkThemes = false,
                Typography = global.Typography with { EditorSize = 19 },
            }, root.FullName);
            var projectPath = Path.Combine(root.FullName, ".texsync", "project.json");
            var json = File.ReadAllText(projectPath);
            File.WriteAllText(projectPath, json.TrimEnd()[..^1] + ",\"latex\":{\"luaLatexConsentGranted\":true}}");

            var loaded = service.Load(root.FullName);
            Assert.Equal(AppTheme.WarmCoal, loaded.Theme);
            Assert.False(loaded.KeepWhitePaperInDarkThemes);
            Assert.Equal("Consolas", loaded.Typography.CodeFont);
            Assert.Equal(19, loaded.Typography.EditorSize);
            Assert.False(loaded.Latex.LuaLatexConsentGranted);
            Assert.Equal(@"0.65\textwidth", loaded.Figures.LatexWidth);
            Assert.True(service.Load().KeepWhitePaperInDarkThemes);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void LegacyFolderOpensAndMigratesWithoutChangingTheSnapshotFormat()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-migration-");
        try
        {
            var root = Path.Combine(directory.FullName, "project");
            using var session = new DocumentSession();
            session.SetText("Documento de prueba");
            session.SaveProject(root, "Legado", createWorkspace: true);
            var marker = Path.Combine(root, ".texsync-workspace");
            File.Move(marker, Path.Combine(root, ".texsync"));

            Assert.Equal("Documento de prueba", session.OpenProject(root).Text);
            session.SaveProject(root, "Legado");
            Assert.True(File.Exists(marker));
            Assert.False(File.Exists(Path.Combine(root, ".texsync")));
            Assert.Equal("Documento de prueba", session.OpenProject(Path.Combine(root, "proyecto.tsync")).Text);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void FigureFormattingSurvivesASnapshotRoundTripAndSourceEdits()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-figure-");
        try
        {
            var image = Path.Combine(directory.FullName, "Esquema real.png");
            File.WriteAllBytes(image, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGNgAAIAAAUAAXpeqz8AAAAASUVORK5CYII="));
            using var session = new DocumentSession();
            session.SetText("Título");
            var format = new FigureDefaultsSettings { Alignment = FigureAlignment.Right, Placement = "tb" };
            session.InsertFigure("Título", image, "Esquema real.png", "", format);
            var snapshot = Path.Combine(directory.FullName, "documento.tsync");
            session.SaveProject(snapshot, "Figura");
            session.OpenProject(snapshot);

            var (revision, source) = session.ReadLatexSource();
            Assert.Contains(@"\begin{figure}[tb]", source);
            Assert.Contains(@"\includegraphics[width=0.65\textwidth]{figuras/1-Esquema real.png}", source);
            Assert.DoesNotContain(@"\caption", source);
            Assert.Equal("Tesis", session.ApplyLatex(revision, source.Replace("Título", "Tesis", StringComparison.Ordinal)));

            const string external = "\\documentclass{article}\n\\begin{document}\n% una nota\nTexto\n\\end{document}";
            var updated = session.InsertLatexFigure(external, uint.MaxValue, image, "Esquema real.png", "Pie", format);
            Assert.Contains(@"\usepackage{graphicx}", updated);
            Assert.Contains("% una nota\nTexto\n", updated);
            Assert.Contains("{.texsync/staging/assets/Esquema real.png}", updated);
            Assert.Contains(@"\caption{Pie}", updated);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StagingKeepsTheRealNameAndDeduplicatesContentAcrossConcurrentCopies()
    {
        var root = Directory.CreateTempSubdirectory("texsync-stage-");
        try
        {
            foreach (var (folder, content) in new[] { ("original", "A"), ("copy", "A"), ("different", "B") })
            {
                var input = root.CreateSubdirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(input.FullName, "Cámara & señal.png"), content);
            }
            using var staging = new AssetStagingService();
            Task<StagedAsset> StageAsync(string source) => staging.StageAsync(root.FullName,
                Path.Combine(root.FullName, source, "Cámara & señal.png"));

            var same = await Task.WhenAll(StageAsync("original"), StageAsync("copy"));
            Assert.Equal(".texsync/staging/assets/Cámara _ señal.png", same[0].RelativePath);
            Assert.Equal(same[0], same[1]);
            var different = await StageAsync("different");
            Assert.Equal("Cámara _ señal-2.png", different.FileName);
            Assert.Equal(different, await StageAsync("different"));
            Assert.Equal("A", await File.ReadAllTextAsync(same[0].FullPath));
            Assert.Equal("B", await File.ReadAllTextAsync(different.FullPath));
            Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(different.FullPath)!).Length);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
