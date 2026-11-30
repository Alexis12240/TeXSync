// SPDX-License-Identifier: Apache-2.0
namespace TeXSync.Core.Services;

public readonly record struct WordAutoFormatEdit(int Start, int Length, string Replacement);

public static class WordAutoFormatEngine
{
    public static WordAutoFormatEdit? AtCaret(string text, int caret)
    {
        if (caret <= 0 || caret > text.Length) return null;
        var preceding = text.AsSpan(0, caret);
        var line = preceding[(preceding.LastIndexOfAny('\n', '\r', '\f') + 1)..];
        if (line.SequenceEqual("- ")) return new(caret - 2, 2, "• ");
        if (line.SequenceEqual("1. ")) return new(caret - 3, 3, "1.\u00a0");
        if (preceding.EndsWith("—-") || preceding.EndsWith("---"))
            return new(caret - (preceding.EndsWith("---") ? 3 : 2), preceding.EndsWith("---") ? 3 : 2, "—");
        if (preceding.EndsWith("--")) return new(caret - 2, 2, "–");
        if (preceding.EndsWith("–-")) return new(caret - 2, 2, "—");
        if (preceding[^1] is '\'' or '"')
        {
            var opening = caret == 1 || char.IsWhiteSpace(preceding[^2]) || preceding[^2] is '(' or '[' or '{';
            return new(caret - 1, 1, preceding[^1] == '\'' ? opening ? "‘" : "’" : opening ? "“" : "”");
        }
        return null;
    }
}
