// SPDX-License-Identifier: Apache-2.0
use flatbuffers::FlatBufferBuilder;

use super::{TsByteSlice, TsResultCode, change_event, finish_message, format_error, wire};
use texsync_ir::Document;

pub(super) fn dispatch(
    doc: &mut Document,
    m: wire::Message<'_>,
) -> Result<Option<TsByteSlice>, TsResultCode> {
    let check = |revision| {
        if revision == doc.revision() {
            Ok(())
        } else {
            Err(TsResultCode::StaleRevision)
        }
    };
    let invalid = |_| TsResultCode::InvalidArg;
    if let Some(r) = m.payload_as_format_word_text() {
        check(r.revision())?;
        doc.format_word(
            r.start() as usize..r.end() as usize,
            r.kind(),
            r.value().unwrap_or_default(),
            r.remove(),
        )
        .map_err(invalid)?;
    } else if let Some(r) = m.payload_as_insert_word_field() {
        check(r.revision())?;
        doc.insert_word_field(
            r.position() as usize,
            r.kind(),
            r.value().unwrap_or_default(),
        )
        .map_err(invalid)?;
    } else if let Some(r) = m.payload_as_merge_word_cells() {
        check(r.revision())?;
        doc.merge_word_cells(
            r.asset() as usize,
            r.row() as usize,
            r.column() as usize,
            r.columns() as usize,
        )
        .map_err(invalid)?;
    } else if let Some(r) = m.payload_as_update_word_table_format() {
        check(r.revision())?;
        let format = r.format();
        doc.set_word_table_format(
            format.asset() as usize,
            texsync_ir::TableFormat {
                width_percent: format.width_percent(),
                style: format.style(),
            },
        )
        .map_err(invalid)?;
    } else if let Some(r) = m.payload_as_word_track_changes() {
        check(r.revision())?;
        doc.word_tracking(r.action()).map_err(invalid)?;
    } else if m.payload_as_read_word_authoring().is_some() {
        let mut b = FlatBufferBuilder::new();
        let marks: Vec<_> = doc
            .word_marks()
            .iter()
            .map(|entry| {
                let kind = b.create_string(&entry.kind);
                let value = b.create_string(&entry.value);
                wire::WordMarkInfo::create(
                    &mut b,
                    &wire::WordMarkInfoArgs {
                        start: entry.range.start as u32,
                        end: entry.range.end as u32,
                        kind: Some(kind),
                        value: Some(value),
                    },
                )
            })
            .collect();
        let fields: Vec<_> = doc
            .word_fields()
            .iter()
            .map(|entry| {
                let kind = b.create_string(&entry.kind);
                let value = b.create_string(&entry.value);
                wire::WordFieldInfo::create(
                    &mut b,
                    &wire::WordFieldInfoArgs {
                        position: entry.position as u32,
                        kind: Some(kind),
                        value: Some(value),
                    },
                )
            })
            .collect();
        let mut spans = Vec::new();
        for asset in 0..doc.academic().len() {
            for span in doc.word_cell_spans(asset) {
                spans.push(wire::WordCellSpan::create(
                    &mut b,
                    &wire::WordCellSpanArgs {
                        asset: asset as u32,
                        row: span.row as u32,
                        column: span.column as u32,
                        columns: span.columns as u32,
                    },
                ));
            }
        }
        let table_formats = (0..doc.academic().len())
            .filter_map(|asset| {
                let format = doc.word_table_format(asset)?;
                Some(wire::WordTableFormat::create(
                    &mut b,
                    &wire::WordTableFormatArgs {
                        asset: asset as u32,
                        width_percent: format.width_percent,
                        style: format.style,
                    },
                ))
            })
            .collect::<Vec<_>>();
        let table_formats = b.create_vector(&table_formats);
        let marks = b.create_vector(&marks);
        let fields = b.create_vector(&fields);
        let spans = b.create_vector(&spans);
        let reply = wire::WordAuthoring::create(
            &mut b,
            &wire::WordAuthoringArgs {
                marks: Some(marks),
                fields: Some(fields),
                spans: Some(spans),
                tracking: doc.tracking_baseline().is_some(),
                table_formats: Some(table_formats),
            },
        );
        return Ok(Some(finish_message(
            b,
            wire::Payload::WordAuthoring,
            reply.as_union_value(),
        )));
    } else if let Some(r) = m.payload_as_compare_word_text() {
        let other = r
            .path()
            .map(|path| texsync_io::import_office(std::path::Path::new(path)).map_err(format_error))
            .transpose()?;
        let baseline = doc.tracking_baseline();
        let before = other
            .as_ref()
            .map(Document::text)
            .or(baseline.as_deref())
            .unwrap_or(doc.text());
        let result = texsync_ir::text_difference(before, doc.text());
        let mut b = FlatBufferBuilder::new();
        let before = b.create_string(&result.before);
        let after = b.create_string(&result.after);
        let reply = wire::WordTextDifference::create(
            &mut b,
            &wire::WordTextDifferenceArgs {
                start: result.start as u32,
                before: Some(before),
                after: Some(after),
            },
        );
        return Ok(Some(finish_message(
            b,
            wire::Payload::WordTextDifference,
            reply.as_union_value(),
        )));
    } else {
        return Ok(None);
    }
    Ok(Some(change_event(doc, true)))
}
