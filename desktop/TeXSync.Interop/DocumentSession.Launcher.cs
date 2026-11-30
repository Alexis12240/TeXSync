using TeXSync.Protocol;

namespace TeXSync.Interop;

public sealed record RecentWorkspace(string Path, string Title, string Preview)
{
    public override string ToString() => Title;
}

public readonly record struct LatexSourcePosition(uint Page, uint Line, float X, float Y);
public sealed record LatexCompilation(byte[]? Pdf, string Detail, IReadOnlyList<LatexSourcePosition> Positions, string? PackageFile, bool NeedsLuaConsent)
{
    public byte[]? SyncTex { get; init; }
    public string? SyncInput { get; init; }
    public string? Log { get; init; }
    public uint ErrorLine { get; init; }
    public bool AutoPreparePackage { get; init; }
}
public enum LatexEngineAvailability { Missing, Existing, Managed }
public sealed record LatexEngineInfo(LatexEngineAvailability Kind, string? Error, bool CanInstallPackages);

public sealed partial class DocumentSession
{
    public LatexCompilation CompileLatexSource(string source, string? project, string? output = null, bool allowLua = false, bool fastPreview = false,
        string? defaultEngine = null, bool disableSyncTex = false, bool allowDefaultLua = false, string? sourceFile = null) =>
        DispatchPayload(new Payload(new CompileLatex
        {
            Source = source,
            Resources = project is not null && Path.GetExtension(project).Equals(".tsync", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(project) : project,
            Output = output,
            AllowLua = allowLua,
            FastPreview = fastPreview,
            DefaultEngine = defaultEngine,
            DisableSynctex = disableSyncTex,
            AllowDefaultLua = allowDefaultLua,
            SourceFile = sourceFile,
        }), static response =>
        {
            if (!response.TryGet(out CompiledLatex? compilation))
            {
                throw UnexpectedPayload();
            }
            return new LatexCompilation(compilation.Pdf is { } pdf ? TakeResponseBytes(pdf) : null, compilation.Detail,
                compilation.Positions?.Select(point => new LatexSourcePosition(point.Page, point.Line, point.X, point.Y)).ToArray() ?? [],
                compilation.PackageFile, compilation.NeedsLuaConsent) {
                    ErrorLine = compilation.ErrorLine, AutoPreparePackage = compilation.AutoPreparePackage,
                    SyncTex = compilation.Synctex is { } sync ? TakeResponseBytes(sync) : null,
                    SyncInput = compilation.SyncInput,
                    Log = compilation.Log,
                };
        });

    public LatexEngineInfo CheckLatexEngine() => ManageEngine(LatexEngineOperation.Check);
    public LatexEngineInfo InstallLatexEngine() => ManageEngine(LatexEngineOperation.Install);
    public LatexEngineInfo InstallLatexPackage(string packageFile) => ManageEngine(LatexEngineOperation.AddPackage, packageFile);

    private LatexEngineInfo ManageEngine(LatexEngineOperation operation, string? packageFile = null) =>
        DispatchPayload(new Payload(new ManageLatexEngine { Operation = operation, PackageFile = packageFile }),
            static response =>
            {
                if (!response.TryGet(out LatexEngineResult? engine))
                {
                    throw UnexpectedPayload();
                }
                var kind = engine.Kind switch
                {
                    LatexEngineKind.Missing => LatexEngineAvailability.Missing,
                    LatexEngineKind.Existing => LatexEngineAvailability.Existing,
                    LatexEngineKind.Managed => LatexEngineAvailability.Managed,
                    _ => throw UnexpectedPayload(),
                };
                return new LatexEngineInfo(kind, engine.Error, engine.CanInstallPackages);
            });

    public IReadOnlyList<RecentWorkspace> ProjectHistory(RecentWorkspace? project = null) =>
        DispatchPayload(new Payload(new ProjectRecents
        {
            Index = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "recientes.json"),
            Project = project is null ? null : new RecentProject { Path = project.Path, Title = project.Title, Preview = project.Preview },
        }), static response =>
        {
            if (!response.TryGet(out RecentList? items))
            {
                throw UnexpectedPayload();
            }
            return items.Entries.Select(item => new RecentWorkspace(item.Path, item.Title, item.Preview)).ToArray();
        });
}
