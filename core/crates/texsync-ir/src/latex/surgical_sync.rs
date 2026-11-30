// SPDX-License-Identifier: Apache-2.0
use std::collections::BTreeSet;

use super::SourceEdit;

#[derive(Default)]
pub struct SyncRevisionGuard {
    revision: Option<u64>,
    origins: BTreeSet<String>,
}

impl SyncRevisionGuard {
    pub fn accept(&mut self, origin: &str, revision: u64) -> bool {
        if self.revision.is_some_and(|current| revision < current) {
            return false;
        }
        if self.revision != Some(revision) {
            self.revision = Some(revision);
            self.origins.clear();
        }
        self.origins.len() < 32 && self.origins.insert(origin.to_owned())
    }
}

pub fn apply_surgical_edits(source: &str, edits: &[SourceEdit]) -> Option<String> {
    let mut sorted: Vec<_> = edits.iter().collect();
    sorted.sort_unstable_by_key(|edit| std::cmp::Reverse(edit.span.start));
    let mut limit = source.len();
    let mut last_start = None;
    for edit in &sorted {
        if edit.span.start > edit.span.end
            || edit.span.end > limit
            || last_start == Some(edit.span.start)
            || !source.is_char_boundary(edit.span.start)
            || !source.is_char_boundary(edit.span.end)
        {
            return None;
        }
        limit = edit.span.start;
        last_start = Some(limit);
    }
    let mut updated = source.to_owned();
    for edit in sorted {
        updated.replace_range(edit.span.clone(), &edit.replacement);
    }
    Some(updated)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn replaces_only_the_selected_utf8_ranges() {
        let source = "% nota\n\\newcommand{\\marca}{α}\nUno % final\nDos";
        let make_edit = |from: &str, to: &str| {
            let start = source.find(from).unwrap();
            SourceEdit {
                span: start..start + from.len(),
                replacement: to.into(),
            }
        };
        let edits = [make_edit("Uno", "Tres"), make_edit("Dos", "Cuatro")];
        assert_eq!(
            apply_surgical_edits(source, &edits).unwrap(),
            "% nota\n\\newcommand{\\marca}{α}\nTres % final\nCuatro"
        );
        assert!(apply_surgical_edits(source, &[edits[0].clone(), edits[0].clone()]).is_none());
        let at = source.find('α').unwrap() + 1;
        assert!(
            apply_surgical_edits(
                source,
                &[SourceEdit {
                    span: at..at,
                    replacement: "x".into()
                }]
            )
            .is_none()
        );
    }

    #[test]
    fn rejects_replays_and_stale_revisions() {
        let mut guard = SyncRevisionGuard::default();
        assert!(guard.accept("left", 4));
        assert!(!guard.accept("left", 4));
        assert!(!guard.accept("right", 3));
        assert!(guard.accept("right", 4));
        assert!(!guard.accept("left", 4));
        assert!(guard.accept("right", 5));
        assert!(!guard.accept("left", 4));
    }
}
