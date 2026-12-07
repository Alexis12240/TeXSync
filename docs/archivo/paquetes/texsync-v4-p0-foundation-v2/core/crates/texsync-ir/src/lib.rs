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

//! `texsync-ir`: Lossless Intermediate Representation, resource limits, security
//! invariants, crash-safe atomic I/O, unified error model, and Automerge bridge
//! for TeXSync v4.

#![forbid(unsafe_code)]

pub mod atomic_io;
pub mod automerge_bridge;
pub mod error;
pub mod limits;
pub mod schema;
pub mod security;

pub use atomic_io::{
    MAX_COLLISION_RETRIES, SavePrecondition, SaveReceipt, atomic_write_bytes, atomic_write_checked,
    backup_path_for, content_hash_bytes, recover_from_backup, temp_path_for, unique_temp_path_for,
};
pub use automerge_bridge::{
    BridgeError, CursorAnchor, CursorBias, FormatKind, MarkExpand, ReconcileReport,
    TextFormatMark, apply_format_mark, reconcile_manifest,
};
pub use error::CoreError;
pub use limits::{
    DepthGuard, MAX_BIB_BYTES, MAX_BIB_VALUE_BYTES, MAX_COMPILE_TIMEOUT_SECS, MAX_INPUT_BYTES,
    MAX_MATH_DEPTH, MAX_SESSIONS, MAX_XML_BYTES, MAX_XML_DEPTH, MAX_ZIP_COMPRESSION_RATIO,
    MAX_ZIP_ENTRIES, MAX_ZIP_UNCOMPRESSED_BYTES, ResourceLimits,
};
pub use schema::{
    DocumentMode, EmbeddedIrManifest, IR_SCHEMA_VERSION, IrDocument, IrNode, IrNodeKind, OoxmlBag,
    RawTex, SpanAnchor, TextStyle,
};
pub use security::{
    AuthorizedUserPath, CancelToken, LatexProcessPolicy, OfficeComApp, UserPathOp,
    ZipBudgetTracker, escape_latex_text, is_symlink_or_reparse, sanitize_cite_key,
    validate_color_hex, validate_safe_rel_path, validate_safe_rel_path_lexical,
    validate_user_selected_path, validate_zip_budget, validate_zip_entry_path,
};

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn document_manifest_json_contains_core_metadata() {
        let mut doc = IrDocument::new("paper-2026", DocumentMode::Beamer16x9);
        doc.push_node(IrNode::new(
            "raw-1",
            IrNodeKind::RawTex(RawTex::new("\\tikz \\draw (0,0) -- (1,1);")),
        ));
        doc.refresh_manifest();

        let json = doc.manifest.to_json_string();
        assert!(json.contains("\"schema_version\":4"));
        assert!(json.contains("\"document_id\":\"paper-2026\""));
        assert!(json.contains("\"mode\":\"beamer\""));
        assert!(json.contains("\"raw-1\":"));
    }

    #[test]
    fn ooxml_bag_preserves_properties_and_relationships() {
        let mut bag = OoxmlBag::new();
        assert!(bag.is_empty());

        bag.part_uri = Some("/word/document.xml".to_string());
        bag.insert_property("w:pStyle", "Heading1");
        bag.insert_relationship("rId7", "media/image1.png");
        bag.push_xml("<w:pPr><w:keepNext/></w:pPr>");

        assert!(!bag.is_empty());
        assert_eq!(
            bag.properties.get("w:pStyle").map(String::as_str),
            Some("Heading1")
        );
        assert_eq!(
            bag.relationships.get("rId7").map(String::as_str),
            Some("media/image1.png")
        );
    }

    #[test]
    fn p0_security_and_limits_reexports_are_accessible_from_crate_root() {
        let limits = ResourceLimits::default();
        assert!(limits.validate_input_bytes(1024).is_ok());
        assert_eq!(
            validate_safe_rel_path_lexical("sections/s1.tex"),
            Ok("sections/s1.tex".to_string())
        );
        assert_eq!(
            validate_zip_entry_path("word/document.xml"),
            Ok("word/document.xml".to_string())
        );
        assert_eq!(validate_color_hex("#00ff88"), Ok("00FF88".to_string()));
        assert_eq!(
            sanitize_cite_key("smith:2026"),
            Ok("smith:2026".to_string())
        );
        assert_eq!(escape_latex_text("a_b"), r"a\_b");
        assert_eq!(OfficeComApp::Word.prog_id(), "Word.Application");

        let token = CancelToken::new();
        let policy = LatexProcessPolicy::new(15, token, &limits).expect("policy");
        assert_eq!(policy.timeout_secs(), 15);
    }
}
