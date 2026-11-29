using TeXSync.Protocol;

namespace TeXSync.Interop;

public readonly record struct ProjectDocument(string Title, string Text)
{
    public string? ExternalSource { get; init; }
}

public sealed partial class DocumentSession
{
    public ProjectDocument OpenProject(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Dispatch(new Payload(new OpenProject { Path = path }), static change =>
            new ProjectDocument(change.ProjectTitle ?? throw UnexpectedPayload(),
                change.DocumentText ?? throw UnexpectedPayload()) { ExternalSource = change.ProjectSource });
    }

    public void SaveProject(string path, string title, bool createWorkspace = false, string? externalSource = null, string? resources = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(title);
        Dispatch(new Payload(new SaveProject { Path = path, Title = title, CreateWorkspace = createWorkspace, Source = externalSource, Resources = resources }), static change => change.Revision);
    }

    public string ReadSourceFile(string path) =>
        Dispatch(new Payload(new ReadSourceFile { Path = path }), static change => change.DocumentText ?? throw UnexpectedPayload());

    public void DownloadFont(string family) =>
        Dispatch(new Payload(new DownloadFont
        {
            Family = family, Cache = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts"),
        }), static change => change.Revision);

    public string ApplyLatex(ulong revision, string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Dispatch(new Payload(new ApplyLatex { Revision = revision, Source = source }), static change =>
            change.Diagnostic is { } diagnostic
                ? throw new InvalidOperationException(diagnostic)
                : change.DocumentText ?? throw UnexpectedPayload());
    }
}
