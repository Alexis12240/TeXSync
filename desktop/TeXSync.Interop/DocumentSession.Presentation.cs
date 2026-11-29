using TeXSync.Protocol;

namespace TeXSync.Interop;

public sealed record PresentationSlides(ulong Revision, IReadOnlyList<string> Slides, IReadOnlyList<uint> Starts, IReadOnlyList<uint> Ends);

public sealed partial class DocumentSession
{
    public PresentationSlides ReadPresentation() =>
        DispatchPayload(new Payload(new ReadSlides()), static response =>
        {
            if (!response.TryGet(out SlideList? content))
            {
                throw UnexpectedPayload();
            }
            return new PresentationSlides(content.Revision, Array.AsReadOnly(content.Slides.ToArray()),
                Array.AsReadOnly(content.Starts?.ToArray() ?? []), Array.AsReadOnly(content.Ends?.ToArray() ?? []));
        });

    public string EditPresentationSlide(ulong revision, uint index, string text) => UpdateSlideText(revision, index, text).Text;

    public (ulong Revision, string Text) UpdateSlideText(ulong revision, uint index, string text) =>
        Dispatch(new Payload(new EditSlide { Revision = revision, Index = index, Text = text }), static change =>
            change.Diagnostic is { } diagnostic
                ? throw new InvalidOperationException(diagnostic)
                : (change.Revision, change.DocumentText ?? throw UnexpectedPayload()));
}
