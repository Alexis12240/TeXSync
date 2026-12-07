//! Parser CST incremental (tree-sitter-latex) y escritor LaTeX / Beamer.

use texsync_ir::{IrDocument, NodeId};

#[derive(Debug, Clone)]
pub struct TextEdit {
    pub byte_start: u32,
    pub old_byte_end: u32,
    pub new_text: String,
}

#[derive(Debug, Clone)]
pub struct IncrementalPatch {
    pub touched_nodes: Vec<NodeId>,
    pub elapsed_micros: u64,
}

pub trait IncrementalLatexEngine {
    /// Aplica una edición de teclado al CST (<1 ms) y devuelve solo los nodos IR afectados.
    fn apply_edit(&mut self, edit: TextEdit, doc: &mut IrDocument) -> IncrementalPatch;

    /// Serializa IrDocument a LaTeX preservando RawTex verbatim.
    fn emit_latex(&self, doc: &IrDocument) -> String;
}
