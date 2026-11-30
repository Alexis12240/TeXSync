// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TeXSync.Core.Models;

namespace TeXSync.Core.Services;

public sealed class SettingsService(string? settingsPath = null)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public string GlobalPath { get; } = settingsPath ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeXSync", "settings.json");

    public static string? FindProjectRoot(string? path)
    {
        if (path is null || !Path.IsPathFullyQualified(path))
        {
            return null;
        }
        var root = Directory.Exists(path) ? path :
            string.Equals(Path.GetFileName(path), "proyecto.tsync", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(path) : null;
        return root is not null && (File.Exists(Path.Combine(root, ".texsync-workspace")) ||
            File.Exists(Path.Combine(root, ".texsync"))) ? root : null;
    }

    public static bool HasMetadataDirectoryAvailable(string? path) =>
        FindProjectRoot(path) is { } root && !File.Exists(Path.Combine(root, ".texsync"));

    public AppSettings Load(string? projectRoot = null)
    {
        var global = Read(GlobalPath) ?? new JsonObject();
        var consent = global["latex"] is JsonObject latex &&
            latex["luaLatexConsentGranted"]?.GetValue<bool>() == true;
        if (projectRoot is not null && Read(ProjectPath(projectRoot)) is { } project)
        {
            if (project["latex"] is JsonObject projectLatex)
            {
                projectLatex.Remove("luaLatexConsentGranted");
            }
            Merge(global, project);
        }
        var settings = global.Deserialize<AppSettings>(Options) ?? new();
        return settings with
        {
            AccentIndex = settings.AccentIndex is >= 0 and < 5 ? settings.AccentIndex : null,
            Latex = settings.Latex with { LuaLatexConsentGranted = consent },
            Typography = settings.Typography with
            {
                EditorSize = Math.Clamp(settings.Typography.EditorSize, 12, 32),
                CodeSize = Math.Clamp(settings.Typography.CodeSize, 10, 26),
            },
            Editor = settings.Editor with
            {
                AutoCompileDelayMs = Math.Clamp(settings.Editor.AutoCompileDelayMs, 100, 10_000),
                DefaultViewPair = Math.Clamp(settings.Editor.DefaultViewPair, 0, 3),
                ReviewLanguage = Math.Clamp(settings.Editor.ReviewLanguage, 0, 1),
            },
            Figures = settings.Figures with
            {
                WidthFraction = Math.Clamp(settings.Figures.WidthFraction, .05, 1),
                Placement = FigureDefaultsSettings.IsValidPlacement(settings.Figures.Placement)
                    ? settings.Figures.Placement : "htbp",
            },
            Storage = settings.Storage with { AutoSaveSeconds = Math.Clamp(settings.Storage.AutoSaveSeconds, 1, 600) },
        };
    }

    public void Save(AppSettings previous, AppSettings updated, string? projectRoot = null)
    {
        var before = JsonSerializer.SerializeToNode(previous, Options)!.AsObject();
        var after = JsonSerializer.SerializeToNode(updated, Options)!.AsObject();
        var changes = Differences(before, after);
        if (changes["latex"] is JsonObject latex && latex.Remove("luaLatexConsentGranted", out var consent))
        {
            WriteChanges(GlobalPath, new JsonObject { ["latex"] = new JsonObject { ["luaLatexConsentGranted"] = consent } });
            if (latex.Count == 0)
            {
                changes.Remove("latex");
            }
        }
        if (changes.Count > 0)
        {
            WriteChanges(projectRoot is null ? GlobalPath : ProjectPath(projectRoot), changes);
        }
    }

    private static string ProjectPath(string root)
    {
        var metadata = new DirectoryInfo(Path.Combine(root, ".texsync"));
        if (metadata.Exists && (metadata.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("La carpeta de preferencias debe ser local al proyecto.");
        }
        return Path.Combine(metadata.FullName, "project.json");
    }

    private static JsonObject? Read(string path) =>
        File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))?.AsObject() : null;

    private static void WriteChanges(string path, JsonObject changes)
    {
        var existing = Read(path) ?? new JsonObject();
        Merge(existing, changes);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, existing.ToJsonString(Options));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void Merge(JsonObject target, JsonObject changes)
    {
        foreach (var (key, value) in changes)
        {
            if (target[key] is JsonObject existing && value is JsonObject nested)
            {
                Merge(existing, nested);
            }
            else
            {
                target[key] = value?.DeepClone();
            }
        }
    }

    private static JsonObject Differences(JsonObject before, JsonObject after)
    {
        var changes = new JsonObject();
        foreach (var (key, value) in after)
        {
            if (before[key] is JsonObject old && value is JsonObject next)
            {
                var nested = Differences(old, next);
                if (nested.Count > 0)
                {
                    changes[key] = nested;
                }
            }
            else if (!JsonNode.DeepEquals(before[key], value))
            {
                changes[key] = value?.DeepClone();
            }
        }
        return changes;
    }
}
