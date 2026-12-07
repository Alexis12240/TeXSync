// SPDX-License-Identifier: Apache-2.0
using TeXSync.Interop;

namespace TeXSync.Core.Services;

public static class ChktexDiagnosticsService
{
    public static IReadOnlyList<LatexDiagnostic> Read(string source, string? executable, string? grammarJar, string language) =>
        DocumentSession.ReviewLatexSource(source, executable, grammarJar, language);

    // The native parser has converted the ChkTeX column to a UTF-16 position.
    public static SourceTextRange? Locate(string source, LatexDiagnostic notice)
    {
        if (notice.Line == 0)
        {
            return null;
        }
        var start = 0;
        for (var line = 1u; line < notice.Line; line++)
        {
            var newline = source.IndexOf('\n', start);
            if (newline < 0)
            {
                return null;
            }
            start = newline + 1;
        }
        var end = source.IndexOf('\n', start);
        end = end < 0 ? source.Length : end;
        var text = source.AsSpan(start, end - start);
        var target = notice.Column > 0 ? notice.Column - 1 : 0;
        var processed = 0u;
        var offset = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var width = (uint)rune.Utf16SequenceLength;
            if (target < processed + width)
            {
                return new SourceTextRange(start + offset, rune.Utf16SequenceLength);
            }
            processed += width;
            offset += rune.Utf16SequenceLength;
        }
        return new SourceTextRange(end, 0);
    }
}
