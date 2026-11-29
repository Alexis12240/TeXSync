using TeXSync.Protocol;

namespace TeXSync.Interop;

public readonly record struct LatexDiagnostic(uint Line, uint Column, string Rule, string Message);

public sealed partial class DocumentSession
{
    public static IReadOnlyList<LatexDiagnostic> ReviewLatexSource(string source, string? executable, string? jar, string language)
    {
        using var session = new DocumentSession();
        return session.DispatchPayload(new Payload(new ReviewLatex
        {
            Source = source, Executable = executable, Jar = jar, Language = language,
            Tool = jar is null ? LatexReviewTool.ChkTex : LatexReviewTool.Textidote,
        }), static response =>
        {
            if (!response.TryGet(out LatexReviewReport? report))
            {
                throw UnexpectedPayload();
            }
            if (report.Error is { } error)
            {
                throw new InvalidOperationException(error);
            }
            return Array.AsReadOnly(report.Notices.Select(item =>
                new LatexDiagnostic(item.Line, item.Column, item.Rule, item.Message)).ToArray());
        });
    }
}
