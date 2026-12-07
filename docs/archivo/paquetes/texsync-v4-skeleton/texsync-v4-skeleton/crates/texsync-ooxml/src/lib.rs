//! Codecs .docx y .pptx sin pérdidas sobre ooxmlsdk (MIT/Apache-2.0) + manifiesto IR embebido.

use std::path::Path;
use texsync_ir::{EmbeddedIrManifest, IrDocument};
use thiserror::Error;

pub const IR_MANIFEST_PART_URI: &str = "customXml/texsync-ir.json";

#[derive(Debug, Error)]
pub enum OoxmlError {
    #[error("error de I/O OOXML: {0}")]
    Io(#[from] std::io::Error),
    #[error("paquete OOXML inválido: {0}")]
    InvalidPackage(String),
    #[error("error de reconciliación round-trip: {0}")]
    Reconcile(String),
}

/// Contrato unificado para lectura, parcheo perezoso y escritura de .docx y .pptx.
pub trait OoxmlCodec {
    /// Abre un .docx o .pptx y reconstruye IrDocument preservando partes intactas en OoxmlBag.
    fn import_package(&self, path: &Path) -> Result<(IrDocument, Option<EmbeddedIrManifest>), OoxmlError>;

    /// Guarda cambios sobre un paquete existente reutilizando partes ZIP no cargadas (ooxmlsdk).
    fn export_or_patch_package(
        &self,
        doc: &IrDocument,
        base_template_or_source: Option<&Path>,
        output_path: &Path,
    ) -> Result<(), OoxmlError>;
}
