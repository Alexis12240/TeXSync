// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! WordprocessingML (`.docx`) codec supporting `w:document`, `w:p`, `m:oMath`,
//! `w:tbl`, `w:drawing`, `OoxmlBag` passthrough, and `customXml/texsync-ir.json`.

use std::collections::BTreeSet;

use texsync_math::{ast_to_latex, ast_to_omml_fragment, latex_to_ast, omml_to_ast};

use crate::manifest::{EmbeddedIrManifest, MANIFEST_PART_PATH, NodeFingerprint, ReconciliationReport, fnv1a_hex};
use crate::{
    BlockNode, DocumentIr, FigureIr, InlineNode, OoxmlBag, OoxmlCodec, OoxmlError, OoxmlFormat,
    OoxmlPackage, TableCellIr, TableIr, extract_attr, extract_tag_blocks, xml_escape, xml_unescape,
};

const W_NS: &str = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
const M_NS: &str = "http://schemas.openxmlformats.org/officeDocument/2006/math";
const R_NS: &str = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
const WP_NS: &str = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
const A_NS: &str = "http://schemas.openxmlformats.org/drawingml/2006/main";
const PIC_NS: &str = "http://schemas.openxmlformats.org/drawingml/2006/picture";

/// Bidirectional WordprocessingML (`.docx`) codec.
#[derive(Debug, Default, Clone, Copy)]
pub struct DocxCodec;

impl OoxmlCodec<DocumentIr> for DocxCodec {
    fn format(&self) -> OoxmlFormat {
        OoxmlFormat::Docx
    }

    fn encode(&self, ir: &DocumentIr) -> Result<OoxmlPackage, OoxmlError> {
        let mut pkg = OoxmlPackage::new();
        self.write_core_parts(ir, &mut pkg, 1)?;
        Ok(pkg)
    }

    fn decode(&self, package: &OoxmlPackage) -> Result<DocumentIr, OoxmlError> {
        let doc_xml = package
            .get_part_str("word/document.xml")
            .ok_or_else(|| OoxmlError::MissingPart("word/document.xml".to_string()))?;

        let rels_map = parse_relationships(
            package
                .get_part_str("word/_rels/document.xml.rels")
                .unwrap_or_default(),
        );

        let body_xml = extract_tag_blocks(doc_xml, "w:body")
            .into_iter()
            .next()
            .unwrap_or_else(|| doc_xml.to_string());

        let mut blocks = Vec::new();
        let mut bag = OoxmlBag::default();
        let mut block_idx = 0usize;

        for (tag, full_xml) in scan_top_level_body_elements(&body_xml) {
            block_idx += 1;
            let id = format!("blk-{block_idx}");
            match tag.as_str() {
                "w:p" => {
                    if let Some(block) = parse_word_paragraph(&id, &full_xml, &rels_map, package) {
                        blocks.push(block);
                    }
                }
                "w:tbl" => {
                    blocks.push(BlockNode::Table(parse_word_table(&id, &full_xml)));
                }
                "m:oMathPara" => {
                    let ast = omml_to_ast(&full_xml)?;
                    let latex = ast_to_latex(&ast);
                    blocks.push(BlockNode::DisplayMath { id, latex, ast });
                }
                "w:sectPr" => {
                    bag.raw_fragments.push(full_xml);
                }
                _ => {
                    bag.raw_fragments.push(full_xml.clone());
                    blocks.push(BlockNode::OpaqueBlock {
                        id,
                        raw_xml: full_xml,
                    });
                }
            }
        }

        // Preserve non-generated auxiliary ZIP parts in OoxmlBag.
        for (name, bytes) in package.parts() {
            if !is_generated_docx_part(name) {
                bag.preserved_parts.insert(name.clone(), bytes.clone());
            }
        }

        Ok(DocumentIr {
            title: None,
            blocks,
            bag,
        })
    }

    fn reconcile_encode(
        &self,
        ir: &DocumentIr,
        existing: &OoxmlPackage,
    ) -> Result<(OoxmlPackage, ReconciliationReport), OoxmlError> {
        let prev_manifest = existing
            .get_part_str(MANIFEST_PART_PATH)
            .and_then(|s| EmbeddedIrManifest::from_json(s).ok());
        let next_rev = prev_manifest.as_ref().map_or(1, |m| m.ir_revision + 1);

        let mut pkg = OoxmlPackage::new();
        let mut reused_zip_parts = Vec::new();

        // Copy all intact untouched ZIP parts from existing package byte-for-byte.
        for (name, bytes) in existing.parts() {
            if !is_generated_docx_part(name) {
                pkg.insert_part(name.clone(), bytes.clone());
                reused_zip_parts.push(name.clone());
            }
        }

        let new_manifest = self.write_core_parts(ir, &mut pkg, next_rev)?;
        let report = EmbeddedIrManifest::reconcile(
            prev_manifest.as_ref(),
            &new_manifest,
            reused_zip_parts,
        );
        Ok((pkg, report))
    }
}

impl DocxCodec {
    fn write_core_parts(
        &self,
        ir: &DocumentIr,
        pkg: &mut OoxmlPackage,
        revision: u64,
    ) -> Result<EmbeddedIrManifest, OoxmlError> {
        // Carry over bag preserved parts if not already copied from existing package.
        for (name, bytes) in &ir.bag.preserved_parts {
            if pkg.get_part(name).is_none() {
                pkg.insert_part(name.clone(), bytes.clone());
            }
        }

        let mut doc_rels: Vec<(String, String, String)> = Vec::new();
        let mut body = String::new();
        let mut fingerprints = Vec::new();

        for block in &ir.blocks {
            match block {
                BlockNode::Heading { id, level, inlines } => {
                    let style = format!("Heading{}", (*level).clamp(1, 6));
                    let mut p = String::new();
                    p.push_str("<w:p><w:pPr><w:pStyle w:val=\"");
                    p.push_str(&style);
                    p.push_str("\"/></w:pPr>");
                    emit_word_inlines(inlines, &mut p);
                    p.push_str("</w:p>");
                    fingerprints.push(NodeFingerprint {
                        node_id: id.clone(),
                        part_path: "word/document.xml".to_string(),
                        content_hash: fnv1a_hex(p.as_bytes()),
                        opaque_tex: None,
                    });
                    body.push_str(&p);
                }
                BlockNode::Paragraph { id, inlines } => {
                    let mut p = String::new();
                    p.push_str("<w:p>");
                    emit_word_inlines(inlines, &mut p);
                    p.push_str("</w:p>");
                    fingerprints.push(NodeFingerprint {
                        node_id: id.clone(),
                        part_path: "word/document.xml".to_string(),
                        content_hash: fnv1a_hex(p.as_bytes()),
                        opaque_tex: None,
                    });
                    body.push_str(&p);
                }
                BlockNode::DisplayMath { id, latex, ast } => {
                    let resolved = if ast.is_empty() && !latex.is_empty() {
                        latex_to_ast(latex)
                    } else {
                        ast.clone()
                    };
                    let omml_frag = ast_to_omml_fragment(&resolved);
                    let xml = format!("<m:oMathPara>{omml_frag}</m:oMathPara>");
                    fingerprints.push(NodeFingerprint {
                        node_id: id.clone(),
                        part_path: "word/document.xml".to_string(),
                        content_hash: fnv1a_hex(xml.as_bytes()),
                        opaque_tex: Some(latex.clone()),
                    });
                    body.push_str(&xml);
                }
                BlockNode::Table(table) => {
                    let xml = emit_word_table(table);
                    fingerprints.push(NodeFingerprint {
                        node_id: table.id.clone(),
                        part_path: "word/document.xml".to_string(),
                        content_hash: fnv1a_hex(xml.as_bytes()),
                        opaque_tex: None,
                    });
                    body.push_str(&xml);
                }
                BlockNode::Figure(fig) => {
                    if let Some(ref bytes) = fig.media_bytes {
                        let media_path = format!("word/{}", fig.target.trim_start_matches('/'));
                        pkg.insert_part(media_path, bytes.clone());
                    }
                    doc_rels.push((
                        fig.rel_id.clone(),
                        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"
                            .to_string(),
                        fig.target.clone(),
                    ));
                    let xml = emit_word_drawing(fig);
                    fingerprints.push(NodeFingerprint {
                        node_id: fig.id.clone(),
                        part_path: "word/document.xml".to_string(),
                        content_hash: fnv1a_hex(xml.as_bytes()),
                        opaque_tex: None,
                    });
                    body.push_str(&xml);
                }
                BlockNode::OpaqueBlock { id, raw_xml } => {
                    fingerprints.push(NodeFingerprint {
                        node_id: id.clone(),
                        part_path: "word/document.xml".to_string(),
                        content_hash: fnv1a_hex(raw_xml.as_bytes()),
                        opaque_tex: None,
                    });
                    body.push_str(raw_xml);
                }
            }
        }

        // Emit preserved OoxmlBag section properties or trailing XML fragments.
        let mut has_sect_pr = false;
        for frag in &ir.bag.raw_fragments {
            if frag.contains("<w:sectPr") {
                has_sect_pr = true;
                body.push_str(frag);
            }
        }
        if !has_sect_pr {
            body.push_str("<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/></w:sectPr>");
        }

        let document_xml = format!(
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
            <w:document xmlns:w=\"{W_NS}\" xmlns:m=\"{M_NS}\" xmlns:r=\"{R_NS}\" \
            xmlns:wp=\"{WP_NS}\" xmlns:a=\"{A_NS}\" xmlns:pic=\"{PIC_NS}\">\
            <w:body>{body}</w:body></w:document>"
        );
        pkg.insert_part("word/document.xml".to_string(), document_xml.into_bytes());

        let preserved_parts: Vec<String> = pkg
            .part_names()
            .filter(|n| !is_generated_docx_part(n))
            .map(ToString::to_string)
            .collect();
        let manifest = EmbeddedIrManifest::new(
            OoxmlFormat::Docx,
            revision,
            fingerprints,
            preserved_parts,
        );
        pkg.insert_part(
            MANIFEST_PART_PATH.to_string(),
            manifest.to_json().into_bytes(),
        );

        pkg.insert_part(
            "word/_rels/document.xml.rels".to_string(),
            build_docx_rels(&doc_rels).into_bytes(),
        );
        pkg.insert_part("_rels/.rels".to_string(), build_root_docx_rels().into_bytes());
        pkg.insert_part(
            "[Content_Types].xml".to_string(),
            build_docx_content_types(pkg).into_bytes(),
        );

        Ok(manifest)
    }
}

fn is_generated_docx_part(name: &str) -> bool {
    matches!(
        name,
        "[Content_Types].xml"
            | "_rels/.rels"
            | "word/document.xml"
            | "word/_rels/document.xml.rels"
            | MANIFEST_PART_PATH
    )
}

fn emit_word_inlines(inlines: &[InlineNode], out: &mut String) {
    for inline in inlines {
        match inline {
            InlineNode::Text {
                text,
                bold,
                italic,
                code,
            } => {
                out.push_str("<w:r>");
                if *bold || *italic || *code {
                    out.push_str("<w:rPr>");
                    if *bold {
                        out.push_str("<w:b/>");
                    }
                    if *italic {
                        out.push_str("<w:i/>");
                    }
                    if *code {
                        out.push_str("<w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\"/>");
                    }
                    out.push_str("</w:rPr>");
                }
                out.push_str("<w:t xml:space=\"preserve\">");
                out.push_str(&xml_escape(text));
                out.push_str("</w:t></w:r>");
            }
            InlineNode::MathInline { latex, ast } => {
                let resolved = if ast.is_empty() && !latex.is_empty() {
                    latex_to_ast(latex)
                } else {
                    ast.clone()
                };
                out.push_str(&ast_to_omml_fragment(&resolved));
            }
            InlineNode::Hyperlink { text, target } => {
                out.push_str("<w:r><w:rPr><w:rStyle w:val=\"Hyperlink\"/></w:rPr>");
                out.push_str("<w:t xml:space=\"preserve\">");
                out.push_str(&xml_escape(text));
                out.push_str(" (");
                out.push_str(&xml_escape(target));
                out.push_str(")</w:t></w:r>");
            }
            InlineNode::OpaqueXml(raw) => out.push_str(raw),
        }
    }
}

fn emit_word_table(table: &TableIr) -> String {
    let mut out = String::new();
    out.push_str("<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/></w:tblPr>");
    if !table.headers.is_empty() {
        out.push_str("<w:tr><w:trPr><w:tblHeader/></w:trPr>");
        for cell in &table.headers {
            out.push_str("<w:tc><w:p>");
            emit_word_inlines(&cell.inlines, &mut out);
            out.push_str("</w:p></w:tc>");
        }
        out.push_str("</w:tr>");
    }
    for row in &table.rows {
        out.push_str("<w:tr>");
        for cell in row {
            out.push_str("<w:tc><w:p>");
            emit_word_inlines(&cell.inlines, &mut out);
            out.push_str("</w:p></w:tc>");
        }
        out.push_str("</w:tr>");
    }
    out.push_str("</w:tbl>");
    out
}

fn emit_word_drawing(fig: &FigureIr) -> String {
    let caption_xml = fig.caption.as_deref().map_or_else(String::new, |cap| {
        format!(
            "<w:r><w:t xml:space=\"preserve\">{}</w:t></w:r>",
            xml_escape(cap)
        )
    });
    format!(
        "<w:p><w:r><w:drawing>\
        <wp:inline><wp:extent cx=\"{cx}\" cy=\"{cy}\"/>\
        <wp:docPr id=\"1\" name=\"{name}\" descr=\"{alt}\"/>\
        <a:graphic><a:graphicData uri=\"{PIC_NS}\">\
        <pic:pic><pic:blipFill><a:blip r:embed=\"{rel}\"/></pic:blipFill></pic:pic>\
        </a:graphicData></a:graphic></wp:inline></w:drawing></w:r>{caption_xml}</w:p>",
        cx = fig.width_emu,
        cy = fig.height_emu,
        name = xml_escape(&fig.id),
        alt = xml_escape(&fig.alt_text),
        rel = xml_escape(&fig.rel_id),
    )
}

fn build_root_docx_rels() -> String {
    format!(
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
        <Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\
        <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>\
        <Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXml\" Target=\"{MANIFEST_PART_PATH}\"/>\
        </Relationships>"
    )
}

fn build_docx_rels(extra: &[(String, String, String)]) -> String {
    let mut out = String::from(
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
        <Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">",
    );
    for (id, rel_type, target) in extra {
        out.push_str(&format!(
            "<Relationship Id=\"{}\" Type=\"{}\" Target=\"{}\"/>",
            xml_escape(id),
            xml_escape(rel_type),
            xml_escape(target)
        ));
    }
    out.push_str("</Relationships>");
    out
}

fn build_docx_content_types(pkg: &OoxmlPackage) -> String {
    let mut extensions = BTreeSet::new();
    for name in pkg.part_names() {
        if let Some((_, ext)) = name.rsplit_once('.') {
            extensions.insert(ext.to_ascii_lowercase());
        }
    }
    let mut out = String::from(
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
        <Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\
        <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\
        <Default Extension=\"xml\" ContentType=\"application/xml\"/>\
        <Default Extension=\"json\" ContentType=\"application/json\"/>",
    );
    if extensions.contains("png") {
        out.push_str("<Default Extension=\"png\" ContentType=\"image/png\"/>");
    }
    if extensions.contains("jpg") || extensions.contains("jpeg") {
        out.push_str("<Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>");
    }
    out.push_str(
        "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>\
        </Types>",
    );
    out
}

// ---------------------------------------------------------------------------
// WordprocessingML XML Parsing Helpers
// ---------------------------------------------------------------------------

fn parse_relationships(rels_xml: &str) -> std::collections::BTreeMap<String, String> {
    let mut map = std::collections::BTreeMap::new();
    let mut pos = 0usize;
    while let Some(rel_idx) = rels_xml[pos..].find("<Relationship ") {
        let start = pos + rel_idx;
        let Some(end_rel) = rels_xml[start..].find("/>") else {
            break;
        };
        let tag = &rels_xml[start..start + end_rel + 2];
        if let (Some(id), Some(target)) = (extract_attr(tag, "Id"), extract_attr(tag, "Target")) {
            map.insert(id, target);
        }
        pos = start + end_rel + 2;
    }
    map
}

fn scan_top_level_body_elements(body_xml: &str) -> Vec<(String, String)> {
    let mut out = Vec::new();
    let inner = strip_outer_tag(body_xml);
    let mut pos = 0usize;
    while pos < inner.len() {
        let rest = &inner[pos..];
        let Some(lt) = rest.find('<') else {
            break;
        };
        pos += lt;
        let rest = &inner[pos..];
        if rest.starts_with("<!--") {
            if let Some(end) = rest.find("-->") {
                pos += end + 3;
                continue;
            }
            break;
        }
        if rest.starts_with("</") {
            break;
        }
        let name_end = rest[1..]
            .find(|c: char| c.is_whitespace() || c == '>' || c == '/')
            .unwrap_or(rest.len() - 1);
        let tag_name = &rest[1..1 + name_end];
        let open_end = match rest.find('>') {
            Some(i) => i,
            None => break,
        };
        if rest[..open_end].ends_with('/') {
            out.push((tag_name.to_string(), rest[..=open_end].to_string()));
            pos += open_end + 1;
            continue;
        }
        let close_pat = format!("</{tag_name}>");
        let open_pat = format!("<{tag_name}");
        let mut depth = 1usize;
        let mut scan = open_end + 1;
        while scan < rest.len() && depth > 0 {
            if rest[scan..].starts_with(&close_pat) {
                depth -= 1;
                scan += close_pat.len();
                continue;
            } else if rest[scan..].starts_with(&open_pat) {
                let after = rest[scan + open_pat.len()..].chars().next();
                if matches!(after, Some('>') | Some(' ') | Some('/') | Some('\t') | Some('\n')) {
                    if let Some(gt) = rest[scan..].find('>') {
                        if !rest[scan..scan + gt].ends_with('/') {
                            depth += 1;
                        }
                        scan += gt + 1;
                        continue;
                    }
                }
            }
            // Advance by a complete Unicode scalar, not a single byte.
            scan += rest[scan..].chars().next().map_or(1, char::len_utf8);
        }
        out.push((tag_name.to_string(), rest[..scan].to_string()));
        pos += scan;
    }
    out
}

fn strip_outer_tag(xml: &str) -> &str {
    let Some(first_gt) = xml.find('>') else {
        return xml;
    };
    let Some(last_lt) = xml.rfind("</") else {
        return "";
    };
    if first_gt + 1 <= last_lt {
        &xml[first_gt + 1..last_lt]
    } else {
        ""
    }
}

fn parse_word_paragraph(
    id: &str,
    p_xml: &str,
    rels_map: &std::collections::BTreeMap<String, String>,
    package: &OoxmlPackage,
) -> Option<BlockNode> {
    // Check for drawing / figure inside paragraph.
    if p_xml.contains("<w:drawing>") {
        let rel_id = extract_attr(p_xml, "r:embed").unwrap_or_else(|| "rIdImg".to_string());
        let target = rels_map
            .get(&rel_id)
            .cloned()
            .unwrap_or_else(|| "media/image1.png".to_string());
        let width_emu = extract_attr(p_xml, "cx")
            .and_then(|s| s.parse::<u64>().ok())
            .unwrap_or(4_572_000);
        let height_emu = extract_attr(p_xml, "cy")
            .and_then(|s| s.parse::<u64>().ok())
            .unwrap_or(3_429_000);
        let alt_text = extract_attr(p_xml, "descr").unwrap_or_default();
        let fig_id = extract_attr(p_xml, "name").unwrap_or_else(|| id.to_string());
        let media_path = format!("word/{}", target.trim_start_matches('/'));
        let media_bytes = package.get_part(&media_path).map(<[u8]>::to_vec);
        let caption = extract_tag_blocks(p_xml, "w:t")
            .into_iter()
            .map(|t| xml_unescape(strip_outer_tag(&t)))
            .collect::<Vec<_>>()
            .join("");
        return Some(BlockNode::Figure(FigureIr {
            id: fig_id,
            rel_id,
            target,
            alt_text,
            caption: if caption.is_empty() { None } else { Some(caption) },
            width_emu,
            height_emu,
            media_bytes,
        }));
    }

    let heading_level = extract_tag_blocks(p_xml, "w:pPr")
        .into_iter()
        .next()
        .and_then(|pr| extract_attr(&pr, "w:val"))
        .and_then(|val| val.strip_prefix("Heading").and_then(|n| n.parse::<u8>().ok()));

    let inlines = parse_word_inlines(p_xml);
    if let Some(level) = heading_level {
        Some(BlockNode::Heading {
            id: id.to_string(),
            level,
            inlines,
        })
    } else {
        Some(BlockNode::Paragraph {
            id: id.to_string(),
            inlines,
        })
    }
}

fn parse_word_inlines(p_xml: &str) -> Vec<InlineNode> {
    let mut inlines = Vec::new();
    for (tag, elem) in scan_top_level_body_elements(p_xml) {
        match tag.as_str() {
            "w:r" => {
                let rpr = extract_tag_blocks(&elem, "w:rPr")
                    .into_iter()
                    .next()
                    .unwrap_or_default();
                let bold = rpr.contains("<w:b/>") || rpr.contains("<w:b ");
                let italic = rpr.contains("<w:i/>") || rpr.contains("<w:i ");
                let code = rpr.contains("Consolas") || rpr.contains("Courier");
                let text = extract_tag_blocks(&elem, "w:t")
                    .into_iter()
                    .map(|t| xml_unescape(strip_outer_tag(&t)))
                    .collect::<String>();
                if !text.is_empty() {
                    inlines.push(InlineNode::Text {
                        text,
                        bold,
                        italic,
                        code,
                    });
                }
            }
            "m:oMath" => {
                if let Ok(ast) = omml_to_ast(&elem) {
                    let latex = ast_to_latex(&ast);
                    inlines.push(InlineNode::MathInline { latex, ast });
                } else {
                    inlines.push(InlineNode::OpaqueXml(elem));
                }
            }
            _ => {}
        }
    }
    inlines
}

fn parse_word_table(id: &str, tbl_xml: &str) -> TableIr {
    let mut headers = Vec::new();
    let mut rows = Vec::new();
    for tr in extract_tag_blocks(tbl_xml, "w:tr") {
        let is_header = tr.contains("<w:tblHeader/>");
        let cells: Vec<TableCellIr> = extract_tag_blocks(&tr, "w:tc")
            .into_iter()
            .map(|tc| {
                let inlines = extract_tag_blocks(&tc, "w:p")
                    .into_iter()
                    .flat_map(|p| parse_word_inlines(&p))
                    .collect();
                TableCellIr { inlines }
            })
            .collect();
        if is_header && headers.is_empty() {
            headers = cells;
        } else {
            rows.push(cells);
        }
    }
    TableIr {
        id: id.to_string(),
        headers,
        rows,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn docx_round_trip_and_reconciliation() {
        let codec = DocxCodec;
        let mut ir = DocumentIr {
            title: Some("TeXSync v4 Spec".to_string()),
            blocks: vec![
                BlockNode::Heading {
                    id: "blk-1".to_string(),
                    level: 1,
                    inlines: vec![InlineNode::plain("Introduction")],
                },
                BlockNode::Paragraph {
                    id: "blk-2".to_string(),
                    inlines: vec![
                        InlineNode::plain("Energy satisfies "),
                        InlineNode::math_inline("E = mc^{2}"),
                        InlineNode::plain("."),
                    ],
                },
                BlockNode::DisplayMath {
                    id: "blk-3".to_string(),
                    latex: r"\frac{-b \pm \sqrt{b^{2} - 4ac}}{2a}".to_string(),
                    ast: latex_to_ast(r"\frac{-b \pm \sqrt{b^{2} - 4ac}}{2a}"),
                },
                BlockNode::Table(TableIr {
                    id: "blk-4".to_string(),
                    headers: vec![
                        TableCellIr {
                            inlines: vec![InlineNode::plain("Crate")],
                        },
                        TableCellIr {
                            inlines: vec![InlineNode::plain("Role")],
                        },
                    ],
                    rows: vec![vec![
                        TableCellIr {
                            inlines: vec![InlineNode::plain("texsync-math")],
                        },
                        TableCellIr {
                            inlines: vec![InlineNode::plain("OMML Engine")],
                        },
                    ]],
                }),
                BlockNode::Figure(FigureIr {
                    id: "fig-1".to_string(),
                    rel_id: "rId10".to_string(),
                    target: "media/diagram.png".to_string(),
                    alt_text: "Architecture diagram".to_string(),
                    caption: Some("Figure 1: Pipeline".to_string()),
                    width_emu: 4_572_000,
                    height_emu: 2_286_000,
                    media_bytes: Some(vec![0x89, b'P', b'N', b'G']),
                }),
            ],
            bag: OoxmlBag::default(),
        };
        ir.bag
            .preserved_parts
            .insert("word/styles.xml".to_string(), b"<w:styles/>".to_vec());

        let pkg = codec.encode(&ir).expect("docx encode should succeed");
        assert!(pkg.get_part(MANIFEST_PART_PATH).is_some());
        let doc_xml = pkg.get_part_str("word/document.xml").unwrap();
        assert!(doc_xml.contains("<w:document"));
        assert!(doc_xml.contains("<m:oMath>"));
        assert!(doc_xml.contains("<w:tbl>"));
        assert!(doc_xml.contains("<w:drawing>"));

        let compressed = pkg.to_deflated_zip_bytes().expect("compressed DOCX");
        let compressed_pkg = OoxmlPackage::from_zip_bytes(&compressed).expect("read compressed DOCX");
        assert_eq!(compressed_pkg, pkg);
        assert_eq!(codec.decode(&compressed_pkg).expect("decode compressed DOCX").blocks.len(), 5);

        let zip_bytes = pkg.to_zip_bytes();
        let reloaded = OoxmlPackage::from_zip_bytes(&zip_bytes).expect("zip round-trip");
        let decoded = codec.decode(&reloaded).expect("docx decode should succeed");
        assert_eq!(decoded.blocks.len(), 5);
        assert_eq!(
            decoded.bag.preserved_parts.get("word/styles.xml"),
            Some(&b"<w:styles/>".to_vec())
        );

        // Mutate one paragraph and reconcile against existing package.
        let mut ir_v2 = ir.clone();
        ir_v2.blocks[1] = BlockNode::Paragraph {
            id: "blk-2".to_string(),
            inlines: vec![InlineNode::plain("Updated paragraph text.")],
        };
        let (reconciled_pkg, report) = codec
            .reconcile_encode(&ir_v2, &reloaded)
            .expect("reconcile_encode should succeed");
        assert!(report.unchanged_nodes.contains(&"blk-1".to_string()));
        assert!(report.modified_nodes.contains(&"blk-2".to_string()));
        assert!(report.reused_zip_parts.contains(&"word/styles.xml".to_string()));
        assert_eq!(
            reconciled_pkg.get_part("word/styles.xml"),
            Some(b"<w:styles/>".as_slice())
        );
    }
}

#[cfg(test)]
mod body_unicode_tests {
    use super::scan_top_level_body_elements;

    #[test]
    fn scans_adjacent_word_blocks_with_unicode() {
        let body = "<w:body><w:p>± π café 中文 🧪</w:p><w:tbl><w:p>ñ</w:p></w:tbl><w:p>β</w:p></w:body>";
        assert_eq!(
            scan_top_level_body_elements(body),
            vec![
                ("w:p".to_string(), "<w:p>± π café 中文 🧪</w:p>".to_string()),
                ("w:tbl".to_string(), "<w:tbl><w:p>ñ</w:p></w:tbl>".to_string()),
                ("w:p".to_string(), "<w:p>β</w:p>".to_string()),
            ],
        );
    }
}
