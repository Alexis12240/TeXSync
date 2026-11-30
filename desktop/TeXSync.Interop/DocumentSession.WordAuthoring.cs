// SPDX-License-Identifier: Apache-2.0
using TeXSync.Protocol;

namespace TeXSync.Interop;

public sealed record WordTextMark(uint Start, uint End, string Kind, string Value);
public sealed record WordDocumentField(uint Position, string Kind, string Value);
public sealed record WordTableSpan(uint Asset, uint Row, uint Column, uint Columns);
public sealed record WordAuthoringState(WordTextMark[] Marks, WordDocumentField[] Fields, WordTableSpan[] Spans, bool Tracking);

public sealed partial class DocumentSession
{
    public WordAuthoringState ReadWordAuthoring() =>
        DispatchPayload(new Payload(new ReadWordAuthoring()), static payload =>
            payload.TryGet(out WordAuthoring? result)
                ? new WordAuthoringState(
                    result.Marks.Select(m => new WordTextMark(m.Start, m.End, m.Kind, m.Value ?? "")).ToArray(),
                    result.Fields.Select(f => new WordDocumentField(f.Position, f.Kind, f.Value ?? "")).ToArray(),
                    result.Spans.Select(s => new WordTableSpan(s.Asset, s.Row, s.Column, s.Columns)).ToArray(), result.Tracking)
                : throw UnexpectedPayload());

    public ulong FormatText(ulong revision, uint start, uint end, string kind, string value = "", bool remove = false) =>
        Dispatch(new Payload(new FormatWordText { Revision = revision, Start = start, End = end, Kind = kind, Value = value, Remove = remove }),
            static change => change.Revision);

    public ulong InsertField(ulong revision, uint position, string kind, string value = "") =>
        Dispatch(new Payload(new InsertWordField { Revision = revision, Position = position, Kind = kind, Value = value }),
            static change => change.Revision);

    public ulong MergeCells(ulong revision, uint asset, uint row, uint column, uint columns) =>
        Dispatch(new Payload(new MergeWordCells { Revision = revision, Asset = asset, Row = row, Column = column, Columns = columns }),
            static change => change.Revision);

    public string TrackText(ulong revision, string action) =>
        Dispatch(new Payload(new WordTrackChanges { Revision = revision, Action = action }), static change => change.DocumentText ?? "");

    public (uint Start, string Before, string After) CompareText(string? path = null) =>
        DispatchPayload(new Payload(new CompareWordText { Path = path }), static payload =>
            payload.TryGet(out WordTextDifference? result)
                ? (result.Start, result.Before ?? "", result.After ?? "") : throw UnexpectedPayload());
}
