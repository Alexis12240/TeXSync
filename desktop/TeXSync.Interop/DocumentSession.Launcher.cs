using TeXSync.Protocol;

namespace TeXSync.Interop;

public sealed record RecentWorkspace(string Path, string Title, string Preview)
{
    public override string ToString() => Title;
}

public sealed record LatexCompilation(byte[]? Pdf, string Detail);

public sealed partial class DocumentSession
{
    public LatexCompilation CompileLatexSource(string source, string? project, string? output = null) =>
        DispatchPayload(new Payload(new CompileLatex
        {
            Source = source,
            Resources = project is not null && Path.GetExtension(project).Equals(".tsync", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(project) : project,
            Output = output,
        }), static response =>
        {
            if (!response.TryGet(out CompiledLatex? compilation))
            {
                throw UnexpectedPayload();
            }
            return new LatexCompilation(compilation.Pdf?.ToArray(), compilation.Detail);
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
