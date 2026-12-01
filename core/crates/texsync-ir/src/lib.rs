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

//! `texsync-ir`: Lossless Intermediate Representation and Automerge bridge for TeXSync v4.
//!
//! Provides the core document model ([`IrDocument`], [`IrNode`], [`IrNodeKind`]),
//! lossless passthrough containers ([`RawTex`], [`OoxmlBag`]), source anchors
//! ([`SpanAnchor`]), embedded sync manifests ([`EmbeddedIrManifest`]), and
//! Automerge-compatible text marks and cursors ([`TextFormatMark`], [`CursorAnchor`]).

pub mod automerge_bridge;
pub mod schema;

pub use automerge_bridge::{
    BridgeError, CursorAnchor, CursorBias, FormatKind, MarkExpand, ReconcileReport,
    TextFormatMark, apply_format_mark, reconcile_manifest,
};
pub use schema::{
    DocumentMode, EmbeddedIrManifest, IR_SCHEMA_VERSION, IrDocument, IrNode, IrNodeKind, OoxmlBag,
    RawTex, SpanAnchor, TextStyle,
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
        assert_eq!(bag.properties.get("w:pStyle").map(String::as_str), Some("Heading1"));
        assert_eq!(
            bag.relationships.get("rId7").map(String::as_str),
            Some("media/image1.png")
        );
    }
}
