// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

//! Automerge-compatible rich-text marks, cursor anchors, and manifest reconciliation.
//!
//! Works out of the box with pure `std` and exposes an optional `automerge`
//! adapter module behind the `automerge` Cargo feature.

use std::collections::BTreeSet;
use std::fmt;

use crate::schema::{EmbeddedIrManifest, IrDocument, IrNode, IrNodeKind, TextStyle};

/// Boundary expansion behavior mirroring `automerge::marks::ExpandMark`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub enum MarkExpand {
    /// Text inserted at either boundary does not inherit the mark.
    None,
    /// Text inserted immediately before `start` inherits the mark.
    Before,
    /// Text inserted immediately at `end` inherits the mark.
    #[default]
    After,
    /// Text inserted at either boundary inherits the mark.
    Both,
}

/// Formatting attribute carried by a [`TextFormatMark`].
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub enum FormatKind {
    /// Set or clear bold styling.
    Bold(bool),
    /// Set or clear italic styling.
    Italic(bool),
    /// Set or clear underline styling.
    Underline(bool),
    /// Set or clear monospace styling.
    Monospace(bool),
    /// Set or clear strikethrough styling.
    Strikethrough(bool),
    /// Set (`Some("RRGGBB")`) or clear (`None`) foreground color.
    Color(Option<String>),
    /// Set or clear font size in tenths of a point.
    FontSizeTenthsPt(Option<u16>),
}

impl FormatKind {
    /// Applies this formatting attribute onto a [`TextStyle`].
    pub fn apply_to(&self, style: &mut TextStyle) {
        match self {
            Self::Bold(v) => style.bold = *v,
            Self::Italic(v) => style.italic = *v,
            Self::Underline(v) => style.underline = *v,
            Self::Monospace(v) => style.monospace = *v,
            Self::Strikethrough(v) => style.strikethrough = *v,
            Self::Color(hex) => style.color_hex = hex.clone(),
            Self::FontSizeTenthsPt(sz) => style.font_size_tenths_pt = *sz,
        }
    }
}

/// Automerge-compatible inline formatting mark over a byte range `[start, end)`
/// within a target `Paragraph` or `TextRun` node.
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct TextFormatMark {
    /// Unique mark identifier (e.g., CRDT operation ID).
    pub id: String,
    /// Target `Paragraph` node ID in the [`IrDocument`].
    pub node_id: String,
    /// Inclusive UTF-8 byte offset within the paragraph's concatenated `TextRun` text.
    pub start: usize,
    /// Exclusive UTF-8 byte offset within the paragraph's concatenated `TextRun` text.
    pub end: usize,
    /// Formatting operation to apply across `[start, end)`.
    pub format: FormatKind,
    /// Expansion semantics for concurrent insertions at mark boundaries.
    pub expand: MarkExpand,
}

impl TextFormatMark {
    /// Creates a new [`TextFormatMark`] with default [`MarkExpand::After`].
    #[must_use]
    pub fn new(
        id: impl Into<String>,
        node_id: impl Into<String>,
        start: usize,
        end: usize,
        format: FormatKind,
    ) -> Self {
        Self {
            id: id.into(),
            node_id: node_id.into(),
            start,
            end,
            format,
            expand: MarkExpand::After,
        }
    }
}

/// Tie-breaking direction when an insertion occurs directly at a [`CursorAnchor`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub enum CursorBias {
    /// Stay before text inserted at the exact cursor offset.
    Before,
    /// Advance after text inserted at the exact cursor offset.
    #[default]
    After,
}

/// CRDT-stable cursor anchor attached to a specific IR node and UTF-8 byte offset.
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct CursorAnchor {
    /// Collaborator / Automerge actor identifier.
    pub actor_id: String,
    /// Target IR node ID.
    pub node_id: String,
    /// Current UTF-8 byte offset inside the node.
    pub offset: usize,
    /// Bias when text is inserted directly at `offset`.
    pub bias: CursorBias,
    /// Logical document revision at which this anchor was last updated.
    pub revision: u64,
}

impl CursorAnchor {
    /// Creates a new [`CursorAnchor`].
    #[must_use]
    pub fn new(
        actor_id: impl Into<String>,
        node_id: impl Into<String>,
        offset: usize,
        bias: CursorBias,
        revision: u64,
    ) -> Self {
        Self {
            actor_id: actor_id.into(),
            node_id: node_id.into(),
            offset,
            bias,
            revision,
        }
    }

    /// Remaps `self.offset` after a text splice `[edit_start, edit_start + deleted_len)`
    /// replaced by `inserted_len` bytes, advancing `revision`.
    pub fn remap_after_edit(
        &mut self,
        edit_start: usize,
        deleted_len: usize,
        inserted_len: usize,
    ) {
        let edit_end = edit_start.saturating_add(deleted_len);
        if self.offset < edit_start {
            // Edit occurred strictly after cursor; offset is unchanged.
        } else if self.offset == edit_start {
            if deleted_len == 0 {
                if self.bias == CursorBias::After {
                    self.offset = edit_start.saturating_add(inserted_len);
                }
            } else {
                self.offset = edit_start;
            }
        } else if self.offset <= edit_end {
            // Cursor lay inside or at the right edge of the deleted span.
            self.offset = if self.bias == CursorBias::After && self.offset == edit_end {
                edit_start.saturating_add(inserted_len)
            } else {
                edit_start
            };
        } else {
            // Edit occurred strictly before cursor.
            self.offset = self
                .offset
                .saturating_sub(deleted_len)
                .saturating_add(inserted_len);
        }
        self.revision = self.revision.saturating_add(1);
    }
}

/// Errors produced when applying Automerge bridge operations to an [`IrDocument`].
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum BridgeError {
    /// Target node ID was not found in the document tree.
    NodeNotFound(String),
    /// Target node is not a `Paragraph` (and therefore cannot host inline text marks).
    UnsupportedNodeKind(String),
    /// Requested byte range `[start, end)` is empty, inverted, or exceeds text length.
    InvalidRange {
        start: usize,
        end: usize,
        len: usize,
    },
    /// Requested offset does not lie on a UTF-8 character boundary.
    InvalidCharBoundary { offset: usize },
}

impl fmt::Display for BridgeError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::NodeNotFound(id) => write!(f, "IR node not found: {id}"),
            Self::UnsupportedNodeKind(id) => {
                write!(f, "IR node `{id}` does not support inline TextFormatMark")
            }
            Self::InvalidRange { start, end, len } => {
                write!(
                    f,
                    "invalid mark range [{start}, {end}) for text length {len}"
                )
            }
            Self::InvalidCharBoundary { offset } => {
                write!(f, "mark offset {offset} is not on a UTF-8 char boundary")
            }
        }
    }
}

impl std::error::Error for BridgeError {}

/// Applies a [`TextFormatMark`] to the target `Paragraph` inside `doc`, splitting
/// `TextRun` children cleanly at `[mark.start, mark.end)` boundaries and merging
/// adjacent runs that end up with identical [`TextStyle`]s.
///
/// Returns the list of affected `TextRun` node IDs after the operation.
pub fn apply_format_mark(
    doc: &mut IrDocument,
    mark: &TextFormatMark,
) -> Result<Vec<String>, BridgeError> {
    let target = doc
        .find_node_mut(&mark.node_id)
        .ok_or_else(|| BridgeError::NodeNotFound(mark.node_id.clone()))?;

    let IrNodeKind::Paragraph { children } = &mut target.kind else {
        return Err(BridgeError::UnsupportedNodeKind(mark.node_id.clone()));
    };

    let total_text_len: usize = children
        .iter()
        .map(|child| match &child.kind {
            IrNodeKind::TextRun { text, .. } => text.len(),
            _ => 0,
        })
        .sum();

    if mark.start >= mark.end || mark.end > total_text_len {
        return Err(BridgeError::InvalidRange {
            start: mark.start,
            end: mark.end,
            len: total_text_len,
        });
    }

    // Validate UTF-8 char boundaries before mutating any children.
    let mut cursor = 0usize;
    for child in children.iter() {
        if let IrNodeKind::TextRun { text, .. } = &child.kind {
            let run_end = cursor + text.len();
            if mark.start > cursor && mark.start < run_end {
                let local = mark.start - cursor;
                if !text.is_char_boundary(local) {
                    return Err(BridgeError::InvalidCharBoundary { offset: mark.start });
                }
            }
            if mark.end > cursor && mark.end < run_end {
                let local = mark.end - cursor;
                if !text.is_char_boundary(local) {
                    return Err(BridgeError::InvalidCharBoundary { offset: mark.end });
                }
            }
            cursor = run_end;
        }
    }

    let mut rebuilt: Vec<IrNode> = Vec::with_capacity(children.len() + 2);
    let mut affected_ids: Vec<String> = Vec::new();
    let mut offset = 0usize;
    let mut split_seq = 0usize;

    for child in children.drain(..) {
        match child.kind {
            IrNodeKind::TextRun { text, style } => {
                let run_start = offset;
                let run_end = offset + text.len();
                offset = run_end;

                if mark.end <= run_start || mark.start >= run_end {
                    rebuilt.push(IrNode {
                        id: child.id,
                        kind: IrNodeKind::TextRun { text, style },
                        span: child.span,
                        ooxml_bag: child.ooxml_bag,
                        raw_fallback: child.raw_fallback,
                    });
                    continue;
                }

                let local_start = mark.start.saturating_sub(run_start);
                let local_end = mark.end.min(run_end) - run_start;

                if local_start > 0 {
                    let prefix = text[..local_start].to_string();
                    split_seq += 1;
                    rebuilt.push(IrNode::new(
                        format!("{}_pre_{split_seq}", child.id),
                        IrNodeKind::TextRun {
                            text: prefix,
                            style: style.clone(),
                        },
                    ));
                }

                let mut styled = style.clone();
                mark.format.apply_to(&mut styled);
                let middle = text[local_start..local_end].to_string();
                let mid_id = if local_start == 0 && local_end == text.len() {
                    child.id.clone()
                } else {
                    split_seq += 1;
                    format!("{}_m_{}_{split_seq}", child.id, mark.id)
                };
                affected_ids.push(mid_id.clone());
                rebuilt.push(IrNode::new(
                    mid_id,
                    IrNodeKind::TextRun {
                        text: middle,
                        style: styled,
                    },
                ));

                if local_end < text.len() {
                    let suffix = text[local_end..].to_string();
                    split_seq += 1;
                    rebuilt.push(IrNode::new(
                        format!("{}_post_{split_seq}", child.id),
                        IrNodeKind::TextRun {
                            text: suffix,
                            style,
                        },
                    ));
                }
            }
            other => {
                rebuilt.push(IrNode {
                    id: child.id,
                    kind: other,
                    span: child.span,
                    ooxml_bag: child.ooxml_bag,
                    raw_fallback: child.raw_fallback,
                });
            }
        }
    }

    // Coalesce adjacent TextRuns that share the exact same style and empty OOXML bag.
    let mut coalesced: Vec<IrNode> = Vec::with_capacity(rebuilt.len());
    for node in rebuilt {
        let can_merge = match (coalesced.last(), &node) {
            (
                Some(IrNode {
                    kind: IrNodeKind::TextRun { style: prev_s, .. },
                    ooxml_bag: prev_bag,
                    ..
                }),
                IrNode {
                    kind: IrNodeKind::TextRun { style: next_s, .. },
                    ooxml_bag: next_bag,
                    ..
                },
            ) => prev_s == next_s && prev_bag.is_empty() && next_bag.is_empty(),
            _ => false,
        };

        if can_merge {
            if let (
                Some(IrNode {
                    kind: IrNodeKind::TextRun { text: prev_t, .. },
                    ..
                }),
                IrNode {
                    kind: IrNodeKind::TextRun { text: next_t, .. },
                    ..
                },
            ) = (coalesced.last_mut(), &node)
            {
                prev_t.push_str(next_t);
            }
        } else {
            coalesced.push(node);
        }
    }

    *children = coalesced;
    doc.manifest.revision = doc.manifest.revision.saturating_add(1);
    doc.refresh_manifest();

    Ok(affected_ids)
}

/// Summary of differences detected and merged by [`reconcile_manifest`].
#[derive(Debug, Clone, PartialEq, Eq, Default)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct ReconcileReport {
    /// Node IDs present in `remote` that were not present in `local`.
    pub added_nodes: Vec<String>,
    /// Node IDs present in both manifests with differing fingerprints.
    pub modified_nodes: Vec<String>,
    /// Node IDs present in `local` that were absent from `remote`.
    pub removed_nodes: Vec<String>,
    /// Deduplicated union of Automerge heads from both manifests.
    pub merged_heads: Vec<String>,
    /// Resulting logical revision stored in `local`.
    pub new_revision: u64,
}

impl ReconcileReport {
    /// Returns `true` when both manifests had identical node fingerprints.
    #[must_use]
    pub fn is_clean(&self) -> bool {
        self.added_nodes.is_empty()
            && self.modified_nodes.is_empty()
            && self.removed_nodes.is_empty()
    }
}

/// Reconciles `local` against `remote`, classifying added, modified, and removed
/// nodes, merging `automerge_heads`, and advancing `local.revision` when changes occur.
pub fn reconcile_manifest(
    local: &mut EmbeddedIrManifest,
    remote: &EmbeddedIrManifest,
) -> ReconcileReport {
    let mut added_nodes = Vec::new();
    let mut modified_nodes = Vec::new();
    let mut removed_nodes = Vec::new();

    for (node_id, remote_fp) in &remote.node_fingerprints {
        match local.node_fingerprints.get(node_id) {
            None => added_nodes.push(node_id.clone()),
            Some(local_fp) if local_fp != remote_fp => modified_nodes.push(node_id.clone()),
            Some(_) => {}
        }
    }

    for node_id in local.node_fingerprints.keys() {
        if !remote.node_fingerprints.contains_key(node_id) {
            removed_nodes.push(node_id.clone());
        }
    }

    // Apply remote fingerprint additions and modifications to local.
    for node_id in &added_nodes {
        if let Some(fp) = remote.node_fingerprints.get(node_id) {
            local.node_fingerprints.insert(node_id.clone(), fp.clone());
        }
    }
    for node_id in &modified_nodes {
        if let Some(fp) = remote.node_fingerprints.get(node_id) {
            local.node_fingerprints.insert(node_id.clone(), fp.clone());
        }
    }
    for node_id in &removed_nodes {
        local.node_fingerprints.remove(node_id);
    }

    // Merge Automerge heads deterministically without duplicates.
    let mut seen_heads = BTreeSet::new();
    let mut merged_heads = Vec::new();
    for head in local
        .automerge_heads
        .iter()
        .chain(remote.automerge_heads.iter())
    {
        if seen_heads.insert(head.clone()) {
            merged_heads.push(head.clone());
        }
    }
    local.automerge_heads = merged_heads.clone();

    let changed = !added_nodes.is_empty()
        || !modified_nodes.is_empty()
        || !removed_nodes.is_empty()
        || local.source_hash != remote.source_hash;

    let new_revision = if changed {
        local.revision.max(remote.revision).saturating_add(1)
    } else {
        local.revision.max(remote.revision)
    };
    local.revision = new_revision;
    if changed {
        local.source_hash = remote.source_hash.clone();
    }

    ReconcileReport {
        added_nodes,
        modified_nodes,
        removed_nodes,
        merged_heads,
        new_revision,
    }
}

/// Optional adapter bridging [`MarkExpand`] to the `automerge` crate when enabled.
#[cfg(feature = "automerge")]
pub mod crdt {
    use super::MarkExpand;

    /// Converts [`MarkExpand`] into `automerge::marks::ExpandMark`.
    #[must_use]
    pub const fn to_automerge_expand(expand: MarkExpand) -> automerge::marks::ExpandMark {
        match expand {
            MarkExpand::None => automerge::marks::ExpandMark::None,
            MarkExpand::Before => automerge::marks::ExpandMark::Before,
            MarkExpand::After => automerge::marks::ExpandMark::After,
            MarkExpand::Both => automerge::marks::ExpandMark::Both,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::schema::DocumentMode;

    fn sample_paragraph_doc() -> IrDocument {
        let mut doc = IrDocument::new("doc-1", DocumentMode::Article);
        let paragraph = IrNode::new(
            "p-1",
            IrNodeKind::Paragraph {
                children: vec![IrNode::new(
                    "r-1",
                    IrNodeKind::TextRun {
                        text: "Hello TeXSync world".to_string(),
                        style: TextStyle::default(),
                    },
                )],
            },
        );
        doc.push_node(paragraph);
        doc.refresh_manifest();
        doc
    }

    #[test]
    fn apply_format_mark_splits_text_run_into_three_segments() {
        let mut doc = sample_paragraph_doc();
        // "TeXSync" sits at bytes [6, 13) in "Hello TeXSync world".
        let mark = TextFormatMark::new("mk1", "p-1", 6, 13, FormatKind::Bold(true));
        let affected = apply_format_mark(&mut doc, &mark).expect("mark should succeed");

        assert_eq!(affected.len(), 1);
        assert_eq!(doc.manifest.revision, 1);

        let p = doc.find_node("p-1").expect("paragraph must exist");
        let IrNodeKind::Paragraph { children } = &p.kind else {
            panic!("expected paragraph");
        };
        assert_eq!(children.len(), 3);

        match &children[0].kind {
            IrNodeKind::TextRun { text, style } => {
                assert_eq!(text, "Hello ");
                assert!(!style.bold);
            }
            _ => panic!("expected prefix TextRun"),
        }
        match &children[1].kind {
            IrNodeKind::TextRun { text, style } => {
                assert_eq!(text, "TeXSync");
                assert!(style.bold);
            }
            _ => panic!("expected bold middle TextRun"),
        }
        match &children[2].kind {
            IrNodeKind::TextRun { text, style } => {
                assert_eq!(text, " world");
                assert!(!style.bold);
            }
            _ => panic!("expected suffix TextRun"),
        }
    }

    #[test]
    fn apply_format_mark_works_inside_slide_frame_and_coalesces_runs() {
        let mut doc = IrDocument::new("deck-1", DocumentMode::Beamer16x9);
        let frame = IrNode::new(
            "frame-1",
            IrNodeKind::SlideFrame {
                title: Some("Intro".to_string()),
                subtitle: None,
                options: Some("t".to_string()),
                children: vec![IrNode::new(
                    "p-slide",
                    IrNodeKind::Paragraph {
                        children: vec![
                            IrNode::new(
                                "r-a",
                                IrNodeKind::TextRun {
                                    text: "Alpha ".to_string(),
                                    style: TextStyle::default(),
                                },
                            ),
                            IrNode::new(
                                "r-b",
                                IrNodeKind::TextRun {
                                    text: "Beta".to_string(),
                                    style: TextStyle::default(),
                                },
                            ),
                        ],
                    },
                )],
            },
        );
        doc.push_node(frame);

        let mark = TextFormatMark::new("mk2", "p-slide", 0, 10, FormatKind::Italic(true));
        apply_format_mark(&mut doc, &mark).expect("mark across two runs should succeed");

        let p = doc.find_node("p-slide").expect("slide paragraph exists");
        let IrNodeKind::Paragraph { children } = &p.kind else {
            panic!("expected paragraph");
        };
        // Both runs now share italic=true and coalesce into one run.
        assert_eq!(children.len(), 1);
        match &children[0].kind {
            IrNodeKind::TextRun { text, style } => {
                assert_eq!(text, "Alpha Beta");
                assert!(style.italic);
            }
            _ => panic!("expected coalesced TextRun"),
        }
    }

    #[test]
    fn apply_format_mark_rejects_invalid_ranges_and_missing_nodes() {
        let mut doc = sample_paragraph_doc();

        let bad_node = TextFormatMark::new("m1", "missing", 0, 2, FormatKind::Bold(true));
        assert_eq!(
            apply_format_mark(&mut doc, &bad_node),
            Err(BridgeError::NodeNotFound("missing".to_string()))
        );

        let inverted = TextFormatMark::new("m2", "p-1", 5, 5, FormatKind::Bold(true));
        assert_eq!(
            apply_format_mark(&mut doc, &inverted),
            Err(BridgeError::InvalidRange {
                start: 5,
                end: 5,
                len: 19,
            })
        );
    }

    #[test]
    fn cursor_anchor_remaps_across_insertions_and_deletions() {
        let mut cursor_after = CursorAnchor::new("actor-a", "p-1", 5, CursorBias::After, 1);
        cursor_after.remap_after_edit(5, 0, 3);
        assert_eq!(cursor_after.offset, 8);
        assert_eq!(cursor_after.revision, 2);

        let mut cursor_before = CursorAnchor::new("actor-b", "p-1", 5, CursorBias::Before, 1);
        cursor_before.remap_after_edit(5, 0, 3);
        assert_eq!(cursor_before.offset, 5);

        // Delete [2, 10) covering cursor at 5, replacing with 4 bytes.
        cursor_before.remap_after_edit(2, 8, 4);
        assert_eq!(cursor_before.offset, 2);

        // Edit strictly before cursor shifts it by net delta (+5 - 2 = +3).
        let mut trailing = CursorAnchor::new("actor-c", "p-1", 12, CursorBias::After, 1);
        trailing.remap_after_edit(2, 2, 5);
        assert_eq!(trailing.offset, 15);
    }

    #[test]
    fn reconcile_manifest_tracks_added_modified_removed_and_heads() {
        let mut local = EmbeddedIrManifest::new("doc-1", DocumentMode::Article);
        local.revision = 2;
        local
            .node_fingerprints
            .insert("n1".to_string(), "aaa".to_string());
        local
            .node_fingerprints
            .insert("n2".to_string(), "bbb".to_string());
        local.automerge_heads = vec!["head-1".to_string()];

        let mut remote = EmbeddedIrManifest::new("doc-1", DocumentMode::Article);
        remote.revision = 4;
        remote.source_hash = "9999".to_string();
        remote
            .node_fingerprints
            .insert("n1".to_string(), "aaa".to_string());
        remote
            .node_fingerprints
            .insert("n3".to_string(), "ccc".to_string());
        remote.automerge_heads = vec!["head-1".to_string(), "head-2".to_string()];

        // Modify n1 on remote to test modified detection too.
        remote
            .node_fingerprints
            .insert("n1".to_string(), "aaa-updated".to_string());

        let report = reconcile_manifest(&mut local, &remote);
        assert_eq!(report.added_nodes, vec!["n3"]);
        assert_eq!(report.modified_nodes, vec!["n1"]);
        assert_eq!(report.removed_nodes, vec!["n2"]);
        assert_eq!(report.merged_heads, vec!["head-1", "head-2"]);
        assert_eq!(report.new_revision, 5);
        assert!(!report.is_clean());
        assert_eq!(local.node_fingerprints.get("n1").map(String::as_str), Some("aaa-updated"));
        assert!(!local.node_fingerprints.contains_key("n2"));
        assert_eq!(local.node_fingerprints.get("n3").map(String::as_str), Some("ccc"));
    }
}
