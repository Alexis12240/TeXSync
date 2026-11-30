// SPDX-License-Identifier: Apache-2.0
using System.Text;

namespace TeXSync.Core.Services;

public sealed class LatexEditorViewModel
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(100);

    private DocumentChange? pending;
    public bool IsApplyingPatch { get; private set; }

    public void Schedule(DocumentChange change) => pending = change;

    public DocumentChange? TakePending()
    {
        var change = pending;
        pending = null;
        return change;
    }

    public void ApplyPatch(Action apply)
    {
        var wasApplyingPatch = IsApplyingPatch;
        IsApplyingPatch = true;
        try
        {
            apply();
        }
        finally
        {
            IsApplyingPatch = wasApplyingPatch;
        }
    }
}

public readonly record struct SourceTextRange(int Start, int Length);

public sealed record CrossPaneHighlightEvent(string Source, SourceTextRange Range)
{
    public DocumentChange? Change { get; init; }
    public string? SourceFile { get; init; }
    public string? NodeId { get; init; }

    public bool Matches(string source) => source == Source && Range.Start >= 0 && Range.Length > 0 &&
        Range.Start <= source.Length && Range.Length <= source.Length - Range.Start;
}

public static class LatexSourceOffsets
{
    public static uint ByteOffset(string source, int index)
    {
        if ((uint)index > source.Length || index < source.Length && char.IsLowSurrogate(source[index]))
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        return (uint)Encoding.UTF8.GetByteCount(source.AsSpan(0, index));
    }

    public static Dictionary<uint, int> Utf16Boundaries(string source, IEnumerable<uint> offsets)
    {
        var mapping = new Dictionary<uint, int>();
        using var requested = offsets.Distinct().Order().GetEnumerator();
        if (!requested.MoveNext())
        {
            return mapping;
        }
        uint bytes = 0;
        var chars = 0;
        foreach (var rune in source.EnumerateRunes())
        {
            while (requested.Current <= bytes)
            {
                if (requested.Current == bytes)
                {
                    mapping.Add(bytes, chars);
                }
                if (!requested.MoveNext())
                {
                    return mapping;
                }
            }
            bytes += (uint)rune.Utf8SequenceLength;
            chars += rune.Utf16SequenceLength;
        }
        while (requested.Current <= bytes)
        {
            if (requested.Current == bytes)
            {
                mapping.Add(bytes, chars);
            }
            if (!requested.MoveNext())
            {
                break;
            }
        }
        return mapping;
    }
}
