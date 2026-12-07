//! Sincronización colaborativa CRDT (Automerge) y parches atómicos multi-vista.

use texsync_ir::{IrNode, NodeId};

#[derive(Debug, Clone)]
pub enum IrCommand {
    InsertNode { parent: Option<NodeId>, index: usize, node: IrNode },
    UpdateNode { id: NodeId, node: IrNode },
    DeleteNode { id: NodeId },
    ReanchorOrResizeFigure { id: NodeId, width_ratio: f32 },
}
