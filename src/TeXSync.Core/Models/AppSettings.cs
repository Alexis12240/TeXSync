// SPDX-License-Identifier: Apache-2.0
using System.Text.RegularExpressions;

namespace TeXSync.Core.Models;

public enum AppTheme { Light, Sepia, WarmCoal, MatteSlate, WarmNight }
public enum LatexEngine { PdfLatex, XeLatex, LuaLatex }
public enum ChktexSeverity { Warning, Error }
public enum FigureAlignment { Left, Center, Right }

public sealed record TypographySettings
{
    public string InterfaceFont { get; init; } = "Segoe UI";
    public string EditorFont { get; init; } = "Georgia";
    public string CodeFont { get; init; } = "Cascadia Mono";
    public double EditorSize { get; init; } = 16;
    public double CodeSize { get; init; } = 12.5;
}

public sealed record LatexEngineSettings
{
    public LatexEngine DefaultEngine { get; init; }
    public bool LuaLatexConsentGranted { get; init; }
    public bool ChktexEnabled { get; init; } = true;
    public ChktexSeverity ChktexSeverity { get; init; }
}

public sealed record FigureDefaultsSettings
{
    public double WidthFraction { get; init; } = 0.65;
    public FigureAlignment Alignment { get; init; } = FigureAlignment.Center;
    public bool IncludeCaptionByDefault { get; init; }
    public string Placement { get; init; } = "htbp";

    public string LatexWidth => FormattableString.Invariant($@"{WidthFraction:0.##}\textwidth");

    public static bool IsValidPlacement(string? placement) =>
        placement is not null && Regex.IsMatch(placement, @"\A!?[htbp]{1,4}\z") &&
        placement.TrimStart('!').Distinct().Count() == placement.TrimStart('!').Length;
}

public sealed record ProjectStorageSettings
{
    public const string StagingDirectory = ".texsync/staging/assets";
    public bool AutoSaveEnabled { get; init; }
    public int AutoSaveSeconds { get; init; } = 2;
}

public sealed record EditorSettings
{
    public bool AutoCompile { get; init; } = true;
    public int AutoCompileDelayMs { get; init; } = 450;
    public bool ShowWordRuler { get; init; } = true;
    public bool SyncTexEnabled { get; init; } = true;
    public bool DirectPreviewEditing { get; init; } = true;
    public bool LiveReview { get; init; } = true;
    public int ReviewLanguage { get; init; }
    public int DefaultViewPair { get; init; }
    public bool ShowExamplePointers { get; init; } = true;
}

public sealed record AppSettings
{
    public AppTheme Theme { get; init; }
    public int? AccentIndex { get; init; }
    public bool KeepWhitePaperInDarkThemes { get; init; } = true;
    public TypographySettings Typography { get; init; } = new();
    public LatexEngineSettings Latex { get; init; } = new();
    public FigureDefaultsSettings Figures { get; init; } = new();
    public ProjectStorageSettings Storage { get; init; } = new();
    public EditorSettings Editor { get; init; } = new();
}
