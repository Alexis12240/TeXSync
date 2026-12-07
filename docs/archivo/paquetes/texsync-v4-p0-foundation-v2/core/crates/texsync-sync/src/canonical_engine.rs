// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Canonical atomic transaction engine operating directly on
//! `texsync_ir::schema::IrDocument` (`String` node IDs).
//!
//! Key architectural improvements over the legacy prototype engine:
//! - Single source of truth: mutates `texsync_ir::schema::IrDocument` directly.
//! - Zero full-document cloning per keystroke: applies commands in-place while
//!   recording exact inverse commands and unwinding on partial batch failure.
//! - $O(1)$ history trimming: stores undo/redo stacks in [`VecDeque`].
//! - Safe `undo()` / `redo()`: peeks and validates before popping from the stack
//!   and rolls back partial inverse batches if an unexpected error occurs.

use std::collections::VecDeque;
use std::fmt;
use std::time::{SystemTime, UNIX_EPOCH};

use texsync_ir::automerge_bridge::{BridgeError, TextFormatMark, apply_format_mark};
use texsync_ir::schema::{IrDocument, IrNode, IrNodeKind};

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

/// Atomic mutation command targeting a canonical [`IrDocument`].
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum CanonicalCommand {
    /// Inserts `node` at `index` inside `parent_id` (`None` = top-level `doc.nodes`,
    /// `Some(pid)` = children of a `SlideFrame` or `Paragraph`).
    InsertNode {
        parent_id: Option<String>,
        index: usize,
        node: IrNode,
    },
    /// Replaces an existing node anywhere in the tree identified by `node_id`.
    ReplaceNode {
        node_id: String,
        new_node: IrNode,
    },
    /// Deletes an existing node anywhere in the tree identified by `node_id`.
    DeleteNode {
        node_id: String,
    },
    /// Applies a UTF-8 byte-range replacement inside a text-bearing node
    /// (`Heading`, `TextRun`, `MathInline`, `MathBlock`, `Figure` caption, `RawTex`,
    /// or `SlideFrame` title).
    UpdateNodeText {
        node_id: String,
        byte_start: usize,
        byte_end: usize,
        replacement: String,
    },
    /// Resizes or updates options on an [`IrNodeKind::Figure`] node using OOXML EMU dimensions.
    ResizeFigure {
        node_id: String,
        width_emu: Option<u64>,
        height_emu: Option<u64>,
        options: Option<String>,
    },
    /// Applies an Automerge-compatible inline [`TextFormatMark`] onto a `Paragraph`.
    ApplyFormatMark {
        mark: TextFormatMark,
    },
}

/// Errors produced when validating or applying [`CanonicalCommand`] transactions.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CanonicalSyncError {
    NodeNotFound(String),
    ParentNotContainer(String),
    DuplicateNodeId(String),
    InvalidIndex { index: usize, len: usize },
    InvalidFigureTarget(String),
    InvalidTextTarget(String),
    InvalidTextRange { start: usize, end: usize, len: usize },
    NonPositiveDimensions,
    FormatMarkError(BridgeError),
    EmptyTransaction,
    NothingToUndo,
    NothingToRedo,
}

impl fmt::Display for CanonicalSyncError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::NodeNotFound(id) => write!(f, "canonical IR node `{id}` not found"),
            Self::ParentNotContainer(id) => {
                write!(f, "canonical IR node `{id}` cannot contain child nodes")
            }
            Self::DuplicateNodeId(id) => write!(f, "duplicate canonical IR node id `{id}`"),
            Self::InvalidIndex { index, len } => {
                write!(f, "insert index {index} out of bounds for length {len}")
            }
            Self::InvalidFigureTarget(id) => write!(f, "IR node `{id}` is not a Figure"),
            Self::InvalidTextTarget(id) => {
                write!(f, "IR node `{id}` does not support inline text edits")
            }
            Self::InvalidTextRange { start, end, len } => {
                write!(
                    f,
                    "invalid UTF-8 range {start}..{end} for text of length {len}"
                )
            }
            Self::NonPositiveDimensions => {
                write!(f, "figure EMU dimensions must be strictly positive when set")
            }
            Self::FormatMarkError(err) => write!(f, "format mark error: {err}"),
            Self::EmptyTransaction => write!(f, "transaction must contain at least one command"),
            Self::NothingToUndo => write!(f, "undo stack is empty"),
            Self::NothingToRedo => write!(f, "redo stack is empty"),
        }
    }
}

impl std::error::Error for CanonicalSyncError {}

impl From<BridgeError> for CanonicalSyncError {
    fn from(value: BridgeError) -> Self {
        Self::FormatMarkError(value)
    }
}

/// Recorded atomic transaction storing forward and exact inverse commands.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct CanonicalTransaction {
    pub tx_id: u64,
    pub label: String,
    pub forward: Vec<CanonicalCommand>,
    pub inverse: Vec<CanonicalCommand>,
    pub timestamp_ms: u64,
}

/// Atomic transaction engine operating directly on [`IrDocument`] with $O(1)$
/// [`VecDeque`] history trimming and in-place inverse rollback (no full-document clone).
#[derive(Debug, Clone)]
pub struct CanonicalSyncEngine {
    document: IrDocument,
    undo_stack: VecDeque<CanonicalTransaction>,
    redo_stack: VecDeque<CanonicalTransaction>,
    next_tx_id: u64,
    max_history: usize,
}

impl CanonicalSyncEngine {
    /// Creates a new engine with a default bounded history of 256 transactions.
    #[must_use]
    pub fn new(document: IrDocument) -> Self {
        Self::with_max_history(document, 256)
    }

    /// Creates a new engine with an explicit maximum history depth (clamped to `>= 1`).
    #[must_use]
    pub fn with_max_history(document: IrDocument, max_history: usize) -> Self {
        Self {
            document,
            undo_stack: VecDeque::new(),
            redo_stack: VecDeque::new(),
            next_tx_id: 1,
            max_history: max_history.max(1),
        }
    }

    /// Borrows the canonical [`IrDocument`].
    #[must_use]
    pub fn document(&self) -> &IrDocument {
        &self.document
    }

    /// Returns the current logical document revision from `document.manifest.revision`.
    #[must_use]
    pub const fn revision(&self) -> u64 {
        self.document.manifest.revision
    }

    /// Returns `true` if there is at least one transaction to undo.
    #[must_use]
    pub fn can_undo(&self) -> bool {
        !self.undo_stack.is_empty()
    }

    /// Returns `true` if there is at least one transaction to redo.
    #[must_use]
    pub fn can_redo(&self) -> bool {
        !self.redo_stack.is_empty()
    }

    /// Number of transactions currently on the undo stack.
    #[must_use]
    pub fn undo_depth(&self) -> usize {
        self.undo_stack.len()
    }

    /// Number of transactions currently on the redo stack.
    #[must_use]
    pub fn redo_depth(&self) -> usize {
        self.redo_stack.len()
    }

    /// Applies a single [`CanonicalCommand`] atomically without cloning the document.
    ///
    /// # Errors
    /// Returns [`CanonicalSyncError`] if validation or execution fails.
    pub fn apply_command(&mut self, command: CanonicalCommand) -> Result<u64, CanonicalSyncError> {
        self.apply_transaction("single_command", vec![command])
    }

    /// Applies a batch of [`CanonicalCommand`]s in-place.
    ///
    /// If command `k` fails, commands `k - 1` down to `0` are immediately unwound
    /// via their recorded inverses so `self.document` remains byte-for-byte identical
    /// to its pre-transaction state without cloning the entire document.
    ///
    /// # Errors
    /// Returns [`CanonicalSyncError`] on failure, leaving `self.document` and history intact.
    pub fn apply_transaction(
        &mut self,
        label: impl Into<String>,
        commands: Vec<CanonicalCommand>,
    ) -> Result<u64, CanonicalSyncError> {
        if commands.is_empty() {
            return Err(CanonicalSyncError::EmptyTransaction);
        }

        let mut inverses = Vec::with_capacity(commands.len());
        for cmd in &commands {
            match apply_in_place(&mut self.document, cmd) {
                Ok(inv) => inverses.push(inv),
                Err(err) => {
                    // Roll back already-applied commands in reverse order.
                    for rollback_cmd in inverses.iter().rev() {
                        let _ = apply_in_place(&mut self.document, rollback_cmd);
                    }
                    return Err(err);
                }
            }
        }

        inverses.reverse();
        self.document.manifest.revision = self.document.manifest.revision.saturating_add(1);
        let new_revision = self.document.manifest.revision;

        let tx_id = self.next_tx_id;
        self.next_tx_id = self.next_tx_id.saturating_add(1);
        let record = CanonicalTransaction {
            tx_id,
            label: label.into(),
            forward: commands,
            inverse: inverses,
            timestamp_ms: now_unix_ms(),
        };

        self.undo_stack.push_back(record);
        while self.undo_stack.len() > self.max_history {
            let _ = self.undo_stack.pop_front();
        }
        self.redo_stack.clear();

        Ok(new_revision)
    }

    /// Reverts the most recent transaction and moves it onto the redo stack.
    ///
    /// Validates the top inverse batch BEFORE popping from `undo_stack` so a
    /// failed undo never silently discards history.
    ///
    /// # Errors
    /// Returns [`CanonicalSyncError::NothingToUndo`] if the undo stack is empty,
    /// or the underlying validation error while preserving both document and stack.
    pub fn undo(&mut self) -> Result<u64, CanonicalSyncError> {
        let Some(top) = self.undo_stack.back() else {
            return Err(CanonicalSyncError::NothingToUndo);
        };

        // Validate every inverse command before mutating or popping from undo_stack.
        for inv_cmd in &top.inverse {
            validate_command(&self.document, inv_cmd)?;
        }

        let mut applied_rollbacks = Vec::with_capacity(top.inverse.len());
        for inv_cmd in &top.inverse {
            match apply_in_place(&mut self.document, inv_cmd) {
                Ok(rollback) => applied_rollbacks.push(rollback),
                Err(err) => {
                    for rb in applied_rollbacks.iter().rev() {
                        let _ = apply_in_place(&mut self.document, rb);
                    }
                    return Err(err);
                }
            }
        }

        // Only pop from undo_stack after inverse execution has completely succeeded.
        if let Some(record) = self.undo_stack.pop_back() {
            self.redo_stack.push_back(record);
        }
        self.document.manifest.revision = self.document.manifest.revision.saturating_add(1);
        Ok(self.document.manifest.revision)
    }

    /// Re-applies the most recently undone transaction and restores it onto `undo_stack`.
    ///
    /// Validates before popping from `redo_stack` and rolls back on partial failure.
    ///
    /// # Errors
    /// Returns [`CanonicalSyncError::NothingToRedo`] if the redo stack is empty.
    pub fn redo(&mut self) -> Result<u64, CanonicalSyncError> {
        let Some(top) = self.redo_stack.back() else {
            return Err(CanonicalSyncError::NothingToRedo);
        };

        for fwd_cmd in &top.forward {
            validate_command(&self.document, fwd_cmd)?;
        }

        let mut applied_rollbacks = Vec::with_capacity(top.forward.len());
        for fwd_cmd in &top.forward {
            match apply_in_place(&mut self.document, fwd_cmd) {
                Ok(rollback) => applied_rollbacks.push(rollback),
                Err(err) => {
                    for rb in applied_rollbacks.iter().rev() {
                        let _ = apply_in_place(&mut self.document, rb);
                    }
                    return Err(err);
                }
            }
        }

        if let Some(record) = self.redo_stack.pop_back() {
            self.undo_stack.push_back(record);
        }
        self.document.manifest.revision = self.document.manifest.revision.saturating_add(1);
        Ok(self.document.manifest.revision)
    }
}

/// Pre-validates a command against `doc` without mutating `doc`.
///
/// Note: for multi-command inverse batches where command `i+1` may depend on
/// command `i`, this validates the invariants for commands whose targets already
/// exist, while [`apply_in_place`] still performs full validation + rollback.
fn validate_command(doc: &IrDocument, cmd: &CanonicalCommand) -> Result<(), CanonicalSyncError> {
    match cmd {
        CanonicalCommand::InsertNode {
            parent_id,
            index,
            node,
        } => {
            if doc.find_node(&node.id).is_some() {
                return Err(CanonicalSyncError::DuplicateNodeId(node.id.clone()));
            }
            let children_len = match parent_id {
                None => doc.nodes.len(),
                Some(pid) => {
                    let parent = doc
                        .find_node(pid)
                        .ok_or_else(|| CanonicalSyncError::NodeNotFound(pid.clone()))?;
                    container_children_len(&parent.kind)
                        .ok_or_else(|| CanonicalSyncError::ParentNotContainer(pid.clone()))?
                }
            };
            if *index > children_len {
                return Err(CanonicalSyncError::InvalidIndex {
                    index: *index,
                    len: children_len,
                });
            }
            Ok(())
        }
        CanonicalCommand::ReplaceNode { node_id, .. }
        | CanonicalCommand::DeleteNode { node_id } => {
            if doc.find_node(node_id).is_none() {
                return Err(CanonicalSyncError::NodeNotFound(node_id.clone()));
            }
            Ok(())
        }
        CanonicalCommand::UpdateNodeText {
            node_id,
            byte_start,
            byte_end,
            ..
        } => {
            let node = doc
                .find_node(node_id)
                .ok_or_else(|| CanonicalSyncError::NodeNotFound(node_id.clone()))?;
            let text = extract_text_ref(&node.kind)
                .ok_or_else(|| CanonicalSyncError::InvalidTextTarget(node_id.clone()))?;
            let len = text.len();
            if *byte_start > *byte_end
                || *byte_end > len
                || !text.is_char_boundary(*byte_start)
                || !text.is_char_boundary(*byte_end)
            {
                return Err(CanonicalSyncError::InvalidTextRange {
                    start: *byte_start,
                    end: *byte_end,
                    len,
                });
            }
            Ok(())
        }
        CanonicalCommand::ResizeFigure {
            node_id,
            width_emu,
            height_emu,
            ..
        } => {
            if matches!(width_emu, Some(0)) || matches!(height_emu, Some(0)) {
                return Err(CanonicalSyncError::NonPositiveDimensions);
            }
            let node = doc
                .find_node(node_id)
                .ok_or_else(|| CanonicalSyncError::NodeNotFound(node_id.clone()))?;
            if !matches!(node.kind, IrNodeKind::Figure { .. }) {
                return Err(CanonicalSyncError::InvalidFigureTarget(node_id.clone()));
            }
            Ok(())
        }
        CanonicalCommand::ApplyFormatMark { mark } => {
            let node = doc
                .find_node(&mark.node_id)
                .ok_or_else(|| CanonicalSyncError::NodeNotFound(mark.node_id.clone()))?;
            if !matches!(node.kind, IrNodeKind::Paragraph { .. }) {
                return Err(CanonicalSyncError::FormatMarkError(
                    BridgeError::UnsupportedNodeKind(mark.node_id.clone()),
                ));
            }
            Ok(())
        }
    }
}

/// Applies a single [`CanonicalCommand`] in-place and returns its exact inverse command.
fn apply_in_place(
    doc: &mut IrDocument,
    cmd: &CanonicalCommand,
) -> Result<CanonicalCommand, CanonicalSyncError> {
    match cmd {
        CanonicalCommand::InsertNode {
            parent_id,
            index,
            node,
        } => {
            if doc.find_node(&node.id).is_some() {
                return Err(CanonicalSyncError::DuplicateNodeId(node.id.clone()));
            }
            let target_vec = match parent_id {
                None => &mut doc.nodes,
                Some(pid) => {
                    let parent = doc
                        .find_node_mut(pid)
                        .ok_or_else(|| CanonicalSyncError::NodeNotFound(pid.clone()))?;
                    container_children_mut(&mut parent.kind)
                        .ok_or_else(|| CanonicalSyncError::ParentNotContainer(pid.clone()))?
                }
            };
            if *index > target_vec.len() {
                return Err(CanonicalSyncError::InvalidIndex {
                    index: *index,
                    len: target_vec.len(),
                });
            }
            let inserted_id = node.id.clone();
            let fp = node.fingerprint();
            target_vec.insert(*index, node.clone());
            doc.manifest.node_fingerprints.insert(inserted_id.clone(), fp);
            Ok(CanonicalCommand::DeleteNode {
                node_id: inserted_id,
            })
        }
        CanonicalCommand::ReplaceNode { node_id, new_node } => {
            if new_node.id != *node_id && doc.find_node(&new_node.id).is_some() {
                return Err(CanonicalSyncError::DuplicateNodeId(new_node.id.clone()));
            }
            let slot = doc
                .find_node_mut(node_id)
                .ok_or_else(|| CanonicalSyncError::NodeNotFound(node_id.clone()))?;
            let new_id = new_node.id.clone();
            let new_fp = new_node.fingerprint();
            let old_node = std::mem::replace(slot, new_node.clone());
            doc.manifest.node_fingerprints.remove(node_id);
            doc.manifest.node_fingerprints.insert(new_id.clone(), new_fp);
            Ok(CanonicalCommand::ReplaceNode {
                node_id: new_id,
                new_node: old_node,
            })
        }
        CanonicalCommand::DeleteNode { node_id } => {
            let (parent_id, index, removed) = remove_node_recursive(&mut doc.nodes, None, node_id)
                .ok_or_else(|| CanonicalSyncError::NodeNotFound(node_id.clone()))?;
            doc.manifest.node_fingerprints.remove(&removed.id);
            Ok(CanonicalCommand::InsertNode {
                parent_id,
                index,
                node: removed,
            })
        }
        CanonicalCommand::UpdateNodeText {
            node_id,
            byte_start,
            byte_end,
            replacement,
        } => {
            let node = doc
                .find_node_mut(node_id)
                .ok_or_else(|| CanonicalSyncError::NodeNotFound(node_id.clone()))?;
            let target_text = extract_text_mut(&mut node.kind)
                .ok_or_else(|| CanonicalSyncError::InvalidTextTarget(node_id.clone()))?;

            let len = target_text.len();
            if *byte_start > *byte_end
                || *byte_end > len
                || !target_text.is_char_boundary(*byte_start)
                || !target_text.is_char_boundary(*byte_end)
            {
                return Err(CanonicalSyncError::InvalidTextRange {
                    start: *byte_start,
                    end: *byte_end,
                    len,
                });
            }

            let old_slice = target_text[*byte_start..*byte_end].to_owned();
            target_text.replace_range(*byte_start..*byte_end, replacement);

            let updated_fp = node.fingerprint();
            doc.manifest
                .node_fingerprints
                .insert(node_id.clone(), updated_fp);

            Ok(CanonicalCommand::UpdateNodeText {
                node_id: node_id.clone(),
                byte_start: *byte_start,
                byte_end: *byte_start + replacement.len(),
                replacement: old_slice,
            })
        }
        CanonicalCommand::ResizeFigure {
            node_id,
            width_emu,
            height_emu,
            options,
        } => {
            if matches!(width_emu, Some(0)) || matches!(height_emu, Some(0)) {
                return Err(CanonicalSyncError::NonPositiveDimensions);
            }
            let node = doc
                .find_node_mut(node_id)
                .ok_or_else(|| CanonicalSyncError::NodeNotFound(node_id.clone()))?;
            let IrNodeKind::Figure {
                width_emu: cur_w,
                height_emu: cur_h,
                options: cur_opt,
                ..
            } = &mut node.kind
            else {
                return Err(CanonicalSyncError::InvalidFigureTarget(node_id.clone()));
            };

            let old_w = *cur_w;
            let old_h = *cur_h;
            let old_opt = cur_opt.clone();

            *cur_w = *width_emu;
            *cur_h = *height_emu;
            *cur_opt = options.clone();

            let updated_fp = node.fingerprint();
            doc.manifest
                .node_fingerprints
                .insert(node_id.clone(), updated_fp);

            Ok(CanonicalCommand::ResizeFigure {
                node_id: node_id.clone(),
                width_emu: old_w,
                height_emu: old_h,
                options: old_opt,
            })
        }
        CanonicalCommand::ApplyFormatMark { mark } => {
            // Clone only the single target Paragraph node (never the entire IrDocument)
            // so undo restores the exact pre-split TextRun structure.
            let prev_paragraph = doc
                .find_node(&mark.node_id)
                .ok_or_else(|| CanonicalSyncError::NodeNotFound(mark.node_id.clone()))?
                .clone();

            let _affected = apply_format_mark(doc, mark)?;
            if let Some(updated) = doc.find_node(&mark.node_id) {
                let fp = updated.fingerprint();
                doc.manifest
                    .node_fingerprints
                    .insert(mark.node_id.clone(), fp);
            }

            Ok(CanonicalCommand::ReplaceNode {
                node_id: mark.node_id.clone(),
                new_node: prev_paragraph,
            })
        }
    }
}

fn container_children_len(kind: &IrNodeKind) -> Option<usize> {
    match kind {
        IrNodeKind::SlideFrame { children, .. } | IrNodeKind::Paragraph { children } => {
            Some(children.len())
        }
        _ => None,
    }
}

fn container_children_mut(kind: &mut IrNodeKind) -> Option<&mut Vec<IrNode>> {
    match kind {
        IrNodeKind::SlideFrame { children, .. } | IrNodeKind::Paragraph { children } => {
            Some(children)
        }
        _ => None,
    }
}

fn remove_node_recursive(
    nodes: &mut Vec<IrNode>,
    parent_id: Option<&str>,
    target_id: &str,
) -> Option<(Option<String>, usize, IrNode)> {
    if let Some(pos) = nodes.iter().position(|n| n.id == target_id) {
        let removed = nodes.remove(pos);
        return Some((parent_id.map(ToOwned::to_owned), pos, removed));
    }
    for node in nodes.iter_mut() {
        let current_id = node.id.clone();
        match &mut node.kind {
            IrNodeKind::SlideFrame { children, .. } | IrNodeKind::Paragraph { children } => {
                if let Some(found) = remove_node_recursive(children, Some(&current_id), target_id) {
                    return Some(found);
                }
            }
            _ => {}
        }
    }
    None
}

fn extract_text_ref(kind: &IrNodeKind) -> Option<&str> {
    match kind {
        IrNodeKind::Heading { title, .. } => Some(title.as_str()),
        IrNodeKind::TextRun { text, .. } => Some(text.as_str()),
        IrNodeKind::MathInline { tex, .. } | IrNodeKind::MathBlock { tex, .. } => {
            Some(tex.as_str())
        }
        IrNodeKind::RawTex(raw) => Some(raw.source.as_str()),
        IrNodeKind::Figure {
            caption: Some(cap), ..
        } => Some(cap.as_str()),
        IrNodeKind::SlideFrame {
            title: Some(t), ..
        } => Some(t.as_str()),
        _ => None,
    }
}

fn extract_text_mut(kind: &mut IrNodeKind) -> Option<&mut String> {
    match kind {
        IrNodeKind::Heading { title, .. } => Some(title),
        IrNodeKind::TextRun { text, .. } => Some(text),
        IrNodeKind::MathInline { tex, .. } | IrNodeKind::MathBlock { tex, .. } => Some(tex),
        IrNodeKind::RawTex(raw) => Some(&mut raw.source),
        IrNodeKind::Figure {
            caption: Some(cap), ..
        } => Some(cap),
        IrNodeKind::SlideFrame {
            title: Some(t), ..
        } => Some(t),
        _ => None,
    }
}

fn now_unix_ms() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(0, |d| d.as_millis() as u64)
}

#[cfg(test)]
mod tests {
    use texsync_ir::automerge_bridge::{FormatKind, TextFormatMark};
    use texsync_ir::schema::{DocumentMode, IrDocument, IrNode, IrNodeKind, RawTex, TextStyle};

    use super::*;

    fn build_sample_engine() -> CanonicalSyncEngine {
        let mut doc = IrDocument::new("sync-p02", DocumentMode::Article);
        doc.push_node(IrNode::new(
            "p1",
            IrNodeKind::Paragraph {
                children: vec![IrNode::new(
                    "tr1",
                    IrNodeKind::TextRun {
                        text: "Hola TeXSync".to_owned(),
                        style: TextStyle::default(),
                    },
                )],
            },
        ));
        doc.push_node(IrNode::new(
            "fig1",
            IrNodeKind::Figure {
                path: "diagram.png".to_owned(),
                options: Some("width=0.5\\textwidth".to_owned()),
                caption: Some("Diagrama".to_owned()),
                label: None,
                width_emu: Some(2_540_000),
                height_emu: Some(1_270_000),
            },
        ));
        doc.push_node(IrNode::new(
            "raw1",
            IrNodeKind::RawTex(
                RawTex::new(r"\begin{tikzpicture}\draw (0,0) -- (2,2);\end{tikzpicture}")
                    .with_macro_or_env("tikzpicture"),
            ),
        ));
        doc.refresh_manifest();
        CanonicalSyncEngine::new(doc)
    }

    #[test]
    fn undo_and_redo_cover_all_canonical_commands_and_preserve_raw_tex() {
        let mut engine = build_sample_engine();
        let original_doc = engine.document().clone();

        // 1. UpdateNodeText on nested TextRun
        engine
            .apply_command(CanonicalCommand::UpdateNodeText {
                node_id: "tr1".to_owned(),
                byte_start: 5,
                byte_end: 12,
                replacement: "Rust 2024".to_owned(),
            })
            .expect("text edit");
        assert!(matches!(
            &engine.document().find_node("tr1").expect("tr1").kind,
            IrNodeKind::TextRun { text, .. } if text == "Hola Rust 2024"
        ));

        // 2. ApplyFormatMark on Paragraph
        engine
            .apply_command(CanonicalCommand::ApplyFormatMark {
                mark: TextFormatMark::new("m1", "p1", 0, 4, FormatKind::Bold(true)),
            })
            .expect("format mark");

        // 3. ResizeFigure
        engine
            .apply_command(CanonicalCommand::ResizeFigure {
                node_id: "fig1".to_owned(),
                width_emu: Some(3_810_000),
                height_emu: Some(1_905_000),
                options: Some("width=0.8\\textwidth".to_owned()),
            })
            .expect("resize figure");

        // 4. InsertNode, ReplaceNode, DeleteNode
        engine
            .apply_command(CanonicalCommand::InsertNode {
                parent_id: None,
                index: 0,
                node: IrNode::new(
                    "h1",
                    IrNodeKind::Heading {
                        level: 1,
                        title: "Inicio".to_owned(),
                        numbered: true,
                        label: None,
                    },
                ),
            })
            .expect("insert");
        engine
            .apply_command(CanonicalCommand::ReplaceNode {
                node_id: "h1".to_owned(),
                new_node: IrNode::new(
                    "h1",
                    IrNodeKind::Heading {
                        level: 2,
                        title: "Inicio Editado".to_owned(),
                        numbered: false,
                        label: None,
                    },
                ),
            })
            .expect("replace");
        engine
            .apply_command(CanonicalCommand::DeleteNode {
                node_id: "h1".to_owned(),
            })
            .expect("delete");

        assert_eq!(engine.undo_depth(), 6);

        // Unwind all 6 transactions
        for _ in 0..6 {
            engine.undo().expect("undo");
        }
        assert!(!engine.can_undo());
        assert_eq!(engine.redo_depth(), 6);
        assert_eq!(engine.document().nodes, original_doc.nodes);

        // Verify RawTex remained completely untouched
        assert!(matches!(
            &engine.document().find_node("raw1").expect("raw1").kind,
            IrNodeKind::RawTex(raw)
                if raw.source == r"\begin{tikzpicture}\draw (0,0) -- (2,2);\end{tikzpicture}"
                    && raw.macro_or_env.as_deref() == Some("tikzpicture")
        ));

        // Redo first command and confirm text update returns
        engine.redo().expect("redo");
        assert!(matches!(
            &engine.document().find_node("tr1").expect("tr1").kind,
            IrNodeKind::TextRun { text, .. } if text == "Hola Rust 2024"
        ));
    }

    #[test]
    fn rolls_back_partial_transaction_in_place_without_cloning_document() {
        let mut engine = build_sample_engine();
        let nodes_before = engine.document().nodes.clone();
        let rev_before = engine.revision();

        let err = engine
            .apply_transaction(
                "failing_batch",
                vec![
                    CanonicalCommand::UpdateNodeText {
                        node_id: "tr1".to_owned(),
                        byte_start: 0,
                        byte_end: 4,
                        replacement: "Hello".to_owned(),
                    },
                    CanonicalCommand::DeleteNode {
                        node_id: "nonexistent".to_owned(),
                    },
                ],
            )
            .expect_err("second command must fail");

        assert_eq!(
            err,
            CanonicalSyncError::NodeNotFound("nonexistent".to_owned())
        );
        assert_eq!(engine.revision(), rev_before);
        assert!(!engine.can_undo());
        assert_eq!(engine.document().nodes, nodes_before);
    }

    #[test]
    fn undo_validates_before_popping_stack_and_trims_history_in_o1() {
        let mut doc = IrDocument::new("bounded", DocumentMode::Article);
        doc.push_node(IrNode::new(
            "t1",
            IrNodeKind::TextRun {
                text: "a".to_owned(),
                style: TextStyle::default(),
            },
        ));
        let mut engine = CanonicalSyncEngine::with_max_history(doc, 2);

        // Empty undo returns NothingToUndo cleanly
        assert_eq!(engine.undo(), Err(CanonicalSyncError::NothingToUndo));

        for ch in ["b", "c", "d"] {
            engine
                .apply_command(CanonicalCommand::UpdateNodeText {
                    node_id: "t1".to_owned(),
                    byte_start: 0,
                    byte_end: 1,
                    replacement: ch.to_owned(),
                })
                .expect("edit");
        }
        // VecDeque trims oldest entry in O(1), keeping depth == max_history (2)
        assert_eq!(engine.undo_depth(), 2);

        // Simulate a corrupted inverse command on top of undo_stack:
        // undo() must fail WITHOUT popping the entry from undo_stack.
        if let Some(top) = engine.undo_stack.back_mut() {
            top.inverse = vec![CanonicalCommand::DeleteNode {
                node_id: "missing-node".to_owned(),
            }];
        }
        let undo_err = engine.undo().expect_err("invalid inverse must fail");
        assert_eq!(
            undo_err,
            CanonicalSyncError::NodeNotFound("missing-node".to_owned())
        );
        assert_eq!(
            engine.undo_depth(),
            2,
            "failed undo must not pop from undo_stack"
        );
        assert_eq!(engine.redo_depth(), 0);
    }
}
