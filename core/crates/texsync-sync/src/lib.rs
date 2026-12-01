// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Atomic IR transaction engine (`IrCommand`) with full undo/redo history stacks.

use std::fmt;
use std::time::{SystemTime, UNIX_EPOCH};

use texsync_layout::{FigureAnchor, IrDocument, IrNode, IrNodeKind, NodeId};

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

/// Atomic mutation command targeting an [`IrDocument`].
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum IrCommand {
    /// Inserts a node at a specific index in `document.nodes`.
    InsertNode { index: usize, node: IrNode },
    /// Replaces an existing node identified by `node_id`.
    UpdateNode { node_id: NodeId, new_node: IrNode },
    /// Removes an existing node identified by `node_id`.
    DeleteNode { node_id: NodeId },
    /// Updates anchor mode and dimensions of a [`IrNodeKind::Figure`] node.
    ReanchorOrResizeFigure {
        node_id: NodeId,
        new_anchor: FigureAnchor,
        new_width_pt: f32,
        new_height_pt: f32,
    },
    /// Applies a UTF-8 byte-range text replacement inside a text-bearing node.
    ApplyTextEdit {
        node_id: NodeId,
        byte_start: usize,
        byte_end: usize,
        replacement: String,
    },
}

/// Errors produced when validating or applying [`IrCommand`] transactions.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SyncError {
    NodeNotFound(NodeId),
    InvalidIndex { index: usize, len: usize },
    InvalidFigureTarget(NodeId),
    InvalidTextTarget(NodeId),
    InvalidTextRange { start: usize, end: usize, len: usize },
    NonPositiveDimensions,
    EmptyTransaction,
    NothingToUndo,
    NothingToRedo,
}

impl fmt::Display for SyncError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::NodeNotFound(id) => write!(f, "IR node {id} not found"),
            Self::InvalidIndex { index, len } => {
                write!(f, "insert index {index} out of bounds for length {len}")
            }
            Self::InvalidFigureTarget(id) => write!(f, "IR node {id} is not a figure"),
            Self::InvalidTextTarget(id) => write!(f, "IR node {id} does not support text edits"),
            Self::InvalidTextRange { start, end, len } => {
                write!(f, "invalid UTF-8 range {start}..{end} for text of length {len}")
            }
            Self::NonPositiveDimensions => write!(f, "figure width and height must be positive"),
            Self::EmptyTransaction => write!(f, "transaction must contain at least one command"),
            Self::NothingToUndo => write!(f, "undo stack is empty"),
            Self::NothingToRedo => write!(f, "redo stack is empty"),
        }
    }
}

impl std::error::Error for SyncError {}

/// Recorded atomic transaction storing both forward and exact inverse commands.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct TransactionRecord {
    pub tx_id: u64,
    pub label: String,
    pub forward: Vec<IrCommand>,
    pub inverse: Vec<IrCommand>,
    pub timestamp_ms: u64,
}

/// Manages an [`IrDocument`] with atomic transactions and bounded undo/redo stacks.
#[derive(Debug, Clone)]
pub struct SyncEngine {
    document: IrDocument,
    undo_stack: Vec<TransactionRecord>,
    redo_stack: Vec<TransactionRecord>,
    next_tx_id: u64,
    max_history: usize,
}

impl SyncEngine {
    #[must_use]
    pub fn new(document: IrDocument) -> Self {
        Self::with_max_history(document, 256)
    }

    #[must_use]
    pub fn with_max_history(document: IrDocument, max_history: usize) -> Self {
        Self {
            document,
            undo_stack: Vec::new(),
            redo_stack: Vec::new(),
            next_tx_id: 1,
            max_history: max_history.max(1),
        }
    }

    #[must_use]
    pub fn document(&self) -> &IrDocument {
        &self.document
    }

    #[must_use]
    pub fn revision(&self) -> u64 {
        self.document.revision
    }

    #[must_use]
    pub fn can_undo(&self) -> bool {
        !self.undo_stack.is_empty()
    }

    #[must_use]
    pub fn can_redo(&self) -> bool {
        !self.redo_stack.is_empty()
    }

    #[must_use]
    pub fn undo_depth(&self) -> usize {
        self.undo_stack.len()
    }

    #[must_use]
    pub fn redo_depth(&self) -> usize {
        self.redo_stack.len()
    }

    /// Applies a single [`IrCommand`] as an atomic transaction and returns the new revision.
    ///
    /// # Errors
    /// Returns [`SyncError`] if the command cannot be applied cleanly.
    pub fn apply_command(&mut self, command: IrCommand) -> Result<u64, SyncError> {
        self.apply_transaction("single_command", vec![command])
    }

    /// Applies a batch of [`IrCommand`]s atomically: if any command fails, all preceding
    /// commands in the batch are rolled back so the document remains unchanged.
    ///
    /// # Errors
    /// Returns [`SyncError`] on validation or execution failure, leaving `self.document` untouched.
    pub fn apply_transaction(
        &mut self,
        label: impl Into<String>,
        commands: Vec<IrCommand>,
    ) -> Result<u64, SyncError> {
        if commands.is_empty() {
            return Err(SyncError::EmptyTransaction);
        }

        let mut staged = self.document.clone();
        let mut inverses = Vec::with_capacity(commands.len());

        for cmd in &commands {
            let inv = apply_single(&mut staged, cmd)?;
            inverses.push(inv);
        }

        // Reverse inverse sequence so undo unwinds commands in exact LIFO order.
        inverses.reverse();
        staged.revision += 1;
        let new_revision = staged.revision;
        self.document = staged;

        let tx_id = self.next_tx_id;
        self.next_tx_id += 1;
        let record = TransactionRecord {
            tx_id,
            label: label.into(),
            forward: commands,
            inverse: inverses,
            timestamp_ms: now_unix_ms(),
        };

        self.undo_stack.push(record);
        if self.undo_stack.len() > self.max_history {
            self.undo_stack.remove(0);
        }
        self.redo_stack.clear();

        Ok(new_revision)
    }

    /// Reverts the most recent transaction and pushes it onto the redo stack.
    ///
    /// # Errors
    /// Returns [`SyncError::NothingToUndo`] when the undo stack is empty.
    pub fn undo(&mut self) -> Result<u64, SyncError> {
        let record = self.undo_stack.pop().ok_or(SyncError::NothingToUndo)?;
        let mut staged = self.document.clone();
        for inv_cmd in &record.inverse {
            apply_single(&mut staged, inv_cmd)?;
        }
        staged.revision += 1;
        let rev = staged.revision;
        self.document = staged;
        self.redo_stack.push(record);
        Ok(rev)
    }

    /// Re-applies the most recently undone transaction and restores it onto the undo stack.
    ///
    /// # Errors
    /// Returns [`SyncError::NothingToRedo`] when the redo stack is empty.
    pub fn redo(&mut self) -> Result<u64, SyncError> {
        let record = self.redo_stack.pop().ok_or(SyncError::NothingToRedo)?;
        let mut staged = self.document.clone();
        for fwd_cmd in &record.forward {
            apply_single(&mut staged, fwd_cmd)?;
        }
        staged.revision += 1;
        let rev = staged.revision;
        self.document = staged;
        self.undo_stack.push(record);
        Ok(rev)
    }
}

fn apply_single(doc: &mut IrDocument, cmd: &IrCommand) -> Result<IrCommand, SyncError> {
    match cmd {
        IrCommand::InsertNode { index, node } => {
            if *index > doc.nodes.len() {
                return Err(SyncError::InvalidIndex {
                    index: *index,
                    len: doc.nodes.len(),
                });
            }
            doc.nodes.insert(*index, node.clone());
            Ok(IrCommand::DeleteNode { node_id: node.id })
        }
        IrCommand::UpdateNode { node_id, new_node } => {
            let slot = doc
                .nodes
                .iter_mut()
                .find(|n| n.id == *node_id)
                .ok_or(SyncError::NodeNotFound(*node_id))?;
            let old_node = std::mem::replace(slot, new_node.clone());
            Ok(IrCommand::UpdateNode {
                node_id: new_node.id,
                new_node: old_node,
            })
        }
        IrCommand::DeleteNode { node_id } => {
            let pos = doc
                .nodes
                .iter()
                .position(|n| n.id == *node_id)
                .ok_or(SyncError::NodeNotFound(*node_id))?;
            let removed = doc.nodes.remove(pos);
            Ok(IrCommand::InsertNode {
                index: pos,
                node: removed,
            })
        }
        IrCommand::ReanchorOrResizeFigure {
            node_id,
            new_anchor,
            new_width_pt,
            new_height_pt,
        } => {
            if *new_width_pt <= 0.0 || *new_height_pt <= 0.0 {
                return Err(SyncError::NonPositiveDimensions);
            }
            let node = doc
                .get_node_mut(*node_id)
                .ok_or(SyncError::NodeNotFound(*node_id))?;
            if let IrNodeKind::Figure {
                anchor,
                width_pt,
                height_pt,
                ..
            } = &mut node.kind
            {
                let old_anchor = *anchor;
                let old_width = *width_pt;
                let old_height = *height_pt;
                *anchor = *new_anchor;
                *width_pt = *new_width_pt;
                *height_pt = *new_height_pt;
                Ok(IrCommand::ReanchorOrResizeFigure {
                    node_id: *node_id,
                    new_anchor: old_anchor,
                    new_width_pt: old_width,
                    new_height_pt: old_height,
                })
            } else {
                Err(SyncError::InvalidFigureTarget(*node_id))
            }
        }
        IrCommand::ApplyTextEdit {
            node_id,
            byte_start,
            byte_end,
            replacement,
        } => {
            let node = doc
                .get_node_mut(*node_id)
                .ok_or(SyncError::NodeNotFound(*node_id))?;
            let target_text = extract_mutable_text(&mut node.kind)
                .ok_or(SyncError::InvalidTextTarget(*node_id))?;

            let len = target_text.len();
            if *byte_start > *byte_end
                || *byte_end > len
                || !target_text.is_char_boundary(*byte_start)
                || !target_text.is_char_boundary(*byte_end)
            {
                return Err(SyncError::InvalidTextRange {
                    start: *byte_start,
                    end: *byte_end,
                    len,
                });
            }

            let old_slice = target_text[*byte_start..*byte_end].to_owned();
            target_text.replace_range(*byte_start..*byte_end, replacement);

            Ok(IrCommand::ApplyTextEdit {
                node_id: *node_id,
                byte_start: *byte_start,
                byte_end: *byte_start + replacement.len(),
                replacement: old_slice,
            })
        }
    }
}

fn extract_mutable_text(kind: &mut IrNodeKind) -> Option<&mut String> {
    match kind {
        IrNodeKind::Heading { text, .. } | IrNodeKind::Paragraph { text, .. } => Some(text),
        IrNodeKind::MathBlock { latex, .. } => Some(latex),
        IrNodeKind::Figure { caption, .. } => Some(caption),
        IrNodeKind::Citation { formatted, .. } => Some(formatted),
        IrNodeKind::SvgGraphic { .. }
        | IrNodeKind::HorizontalRule
        | IrNodeKind::SlideBreak
        | IrNodeKind::Table { .. } => None,
    }
}

fn now_unix_ms() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(0, |d| d.as_millis() as u64)
}

#[cfg(test)]
mod tests {
    use super::*;
    use texsync_layout::{PageGeometry, SourceSpan, TextStyle};

    fn sample_engine() -> (SyncEngine, NodeId, NodeId) {
        let mut doc = IrDocument::new("Sync Test", PageGeometry::word_a4());
        let p_id = doc.push_node(IrNodeKind::Paragraph {
            text: "Hello TeXSync".to_owned(),
            style: TextStyle::default(),
        });
        let f_id = doc.push_node(IrNodeKind::Figure {
            asset_uri: "fig1.png".to_owned(),
            caption: "System Diagram".to_owned(),
            width_pt: 240.0,
            height_pt: 120.0,
            anchor: FigureAnchor::Inline,
        });
        (SyncEngine::new(doc), p_id, f_id)
    }

    #[test]
    fn supports_undo_and_redo_across_all_command_variants() {
        let (mut engine, p_id, f_id) = sample_engine();

        // 1. ApplyTextEdit
        engine
            .apply_command(IrCommand::ApplyTextEdit {
                node_id: p_id,
                byte_start: 6,
                byte_end: 13,
                replacement: "Rust 2024".to_owned(),
            })
            .expect("text edit");
        assert!(matches!(
            &engine.document().get_node(p_id).expect("p").kind,
            IrNodeKind::Paragraph { text, .. } if text == "Hello Rust 2024"
        ));

        // 2. ReanchorOrResizeFigure
        engine
            .apply_command(IrCommand::ReanchorOrResizeFigure {
                node_id: f_id,
                new_anchor: FigureAnchor::Floating {
                    x_pt: 100.0,
                    y_pt: 200.0,
                },
                new_width_pt: 320.0,
                new_height_pt: 180.0,
            })
            .expect("figure resize");

        // 3. InsertNode & UpdateNode & DeleteNode
        let inserted = IrNode {
            id: NodeId(99),
            kind: IrNodeKind::Heading {
                level: 2,
                text: "Section".to_owned(),
            },
            span: SourceSpan::default(),
        };
        engine
            .apply_command(IrCommand::InsertNode {
                index: 0,
                node: inserted,
            })
            .expect("insert");
        assert_eq!(engine.document().nodes.len(), 3);

        engine
            .apply_command(IrCommand::UpdateNode {
                node_id: NodeId(99),
                new_node: IrNode {
                    id: NodeId(99),
                    kind: IrNodeKind::Heading {
                        level: 1,
                        text: "Updated Section".to_owned(),
                    },
                    span: SourceSpan::default(),
                },
            })
            .expect("update");

        engine
            .apply_command(IrCommand::DeleteNode {
                node_id: NodeId(99),
            })
            .expect("delete");
        assert_eq!(engine.document().nodes.len(), 2);

        // Unwind all 5 commands via undo
        assert_eq!(engine.undo_depth(), 5);
        for _ in 0..5 {
            engine.undo().expect("undo");
        }
        assert!(!engine.can_undo());
        assert_eq!(engine.redo_depth(), 5);

        // Original paragraph & figure state must be completely restored
        assert!(matches!(
            &engine.document().get_node(p_id).expect("p").kind,
            IrNodeKind::Paragraph { text, .. } if text == "Hello TeXSync"
        ));
        assert!(matches!(
            &engine.document().get_node(f_id).expect("f").kind,
            IrNodeKind::Figure {
                anchor: FigureAnchor::Inline,
                width_pt,
                ..
            } if (*width_pt - 240.0).abs() < f32::EPSILON
        ));

        // Redo first command and verify text edit returns
        engine.redo().expect("redo");
        assert!(matches!(
            &engine.document().get_node(p_id).expect("p").kind,
            IrNodeKind::Paragraph { text, .. } if text == "Hello Rust 2024"
        ));
    }

    #[test]
    fn rolls_back_entire_transaction_when_later_command_fails() {
        let (mut engine, p_id, _) = sample_engine();
        let rev_before = engine.revision();

        let result = engine.apply_transaction(
            "failing_batch",
            vec![
                IrCommand::ApplyTextEdit {
                    node_id: p_id,
                    byte_start: 0,
                    byte_end: 5,
                    replacement: "Hola".to_owned(),
                },
                IrCommand::DeleteNode {
                    node_id: NodeId(9999),
                },
            ],
        );

        assert_eq!(result, Err(SyncError::NodeNotFound(NodeId(9999))));
        assert_eq!(engine.revision(), rev_before);
        assert!(!engine.can_undo());
        assert!(matches!(
            &engine.document().get_node(p_id).expect("p").kind,
            IrNodeKind::Paragraph { text, .. } if text == "Hello TeXSync"
        ));
    }
}
