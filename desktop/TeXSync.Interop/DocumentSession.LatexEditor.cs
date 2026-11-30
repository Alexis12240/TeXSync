// SPDX-License-Identifier: Apache-2.0
using TeXSync.Core.Models;
using TeXSync.Core.Services;
using TeXSync.Protocol;

namespace TeXSync.Interop;

public readonly record struct LatexSourceChange(uint Start, uint End, string Replacement);
public enum LatexEditorSeverity { Info, Warning, Error }
public sealed record LatexEditorFix(string Title, LatexSourceChange? Edit, string? PackageFile);
public sealed record LatexEditorNotice(uint Start, uint End, string Code, string Message,
    LatexEditorSeverity Severity, LatexEditorFix? Fix);
public sealed record LatexEditorSnapshot(ulong Revision, string? DocumentClass, IReadOnlyList<LatexEditorNotice> Diagnostics,
    string? AppliedText, string? ProjectionError);
public sealed record LatexEditorCompletion(string Label, LatexSourceChange Edit)
{
    public override string ToString() => Label;
}
public sealed record LatexEditorFormat(string Text, IReadOnlyList<LatexSourceChange> Edits);

public sealed partial class DocumentSession
{
    public LatexEditorSnapshot SyncLatexSource(DocumentChange change, string source, string? project = null,
        string? file = null, LatexEngine engine = LatexEngine.PdfLatex, string? missing = null,
        uint errorLine = 0, string? error = null, ulong? nativeRevision = null) =>
        DispatchPayload(new Payload(new SyncLatex
        {
            DocumentId = change.DocumentId.ToString("N"),
            OriginPaneId = change.OriginPaneId.ToString("N"),
            Revision = change.Revision,
            Source = source,
            ProjectRoot = project,
            FileId = file,
            Engine = (LatexTypesettingEngine)engine,
            MissingPackageFile = missing,
            CompilerErrorLine = errorLine,
            CompilerError = error,
            ApplyProjection = nativeRevision.HasValue,
            NativeRevision = nativeRevision.GetValueOrDefault(),
        }), static response =>
        {
            if (!response.TryGet(out SyncedLatex? report))
            {
                throw UnexpectedPayload();
            }
            return new LatexEditorSnapshot(report.Revision, report.DocumentClass,
                report.Diagnostics.Select(notice => new LatexEditorNotice(
                    notice.Start, notice.End, notice.Code, notice.Message, (LatexEditorSeverity)notice.Severity,
                    notice.Fix is { } fix ? new(fix.Title, fix.Edit is { } edit ? ReadLatexEdit(edit) : null, fix.PackageFile) : null))
                    .ToArray(),
                report.AppliedText, report.ProjectionError);
        });

    public LatexEditorFormat FormatLatexSource(string source, uint start = 0, uint end = 0) =>
        DispatchPayload(new Payload(new FormatLatex { Source = source, Start = start, End = end }), static response =>
        {
            if (!response.TryGet(out FormattedLatex? result))
            {
                throw UnexpectedPayload();
            }
            return new LatexEditorFormat(result.Text, result.Edits.Select(ReadLatexEdit).ToArray());
        });

    public IReadOnlyList<LatexEditorCompletion> CompleteLatexSource(string source, uint cursor, string? project = null,
        string? file = null, string[]? installed = null) =>
        DispatchPayload(new Payload(new CompleteLatex
        {
            Source = source, Cursor = cursor, ProjectRoot = project, FileId = file, InstalledPackages = installed,
        }), static response =>
        {
            if (!response.TryGet(out LatexCompletions? result))
            {
                throw UnexpectedPayload();
            }
            return result.Items.Select(item => new LatexEditorCompletion(item.Label, ReadLatexEdit(item.Edit))).ToArray();
        });

    private static LatexSourceChange ReadLatexEdit(LatexSourceEdit edit) => new(edit.Start, edit.End, edit.Replacement);
}
