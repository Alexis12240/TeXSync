// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! PresentationML (`.pptx`) codec with Beamer 16:9 slide mapping (`p:sld`, `p:sp`,
//! `a:p`, `a14:m`, `p:pic`, `notesSlide`) and `customXml/texsync-ir.json`.

use std::collections::BTreeSet;

use texsync_math::{ast_to_latex, ast_to_omml_fragment, latex_to_ast, omml_to_ast};

use crate::manifest::{
    EmbeddedIrManifest, MANIFEST_PART_PATH, NodeFingerprint, ReconciliationReport, fnv1a_hex,
};
use crate::{
    BlockNode, FigureIr, InlineNode, OoxmlBag, OoxmlCodec, OoxmlError, OoxmlFormat, OoxmlPackage,
    PresentationIr, SlideIr, SlideLayoutKind, extract_attr, extract_tag_blocks, xml_escape,
    xml_unescape,
};

const P_NS: &str = "http://schemas.openxmlformats.org/presentationml/2006/main";
const A_NS: &str = "http://schemas.openxmlformats.org/drawingml/2006/main";
const R_NS: &str = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
const A14_NS: &str = "http://schemas.microsoft.com/office/drawing/2010/main";
const M_NS: &str = "http://schemas.openxmlformats.org/officeDocument/2006/math";

/// Standard 16:9 widescreen width in EMU (13.333 inches, matching Beamer `aspectratio=169`).
pub const BEAMER_16_9_WIDTH_EMU: u64 = 12_192_000;
/// Standard 16:9 widescreen height in EMU (7.5 inches, matching Beamer `aspectratio=169`).
pub const BEAMER_16_9_HEIGHT_EMU: u64 = 6_858_000;

/// Bidirectional PresentationML (`.pptx`) codec for Beamer 16:9 decks.
#[derive(Debug, Default, Clone, Copy)]
pub struct PptxCodec;

impl OoxmlCodec<PresentationIr> for PptxCodec {
    fn format(&self) -> OoxmlFormat {
        OoxmlFormat::Pptx
    }

    fn encode(&self, ir: &PresentationIr) -> Result<OoxmlPackage, OoxmlError> {
        let mut pkg = OoxmlPackage::new();
        self.write_core_parts(ir, &mut pkg, 1)?;
        Ok(pkg)
    }

    fn decode(&self, package: &OoxmlPackage) -> Result<PresentationIr, OoxmlError> {
        let pres_xml = package
            .get_part_str("ppt/presentation.xml")
            .ok_or_else(|| OoxmlError::MissingPart("ppt/presentation.xml".to_string()))?;

        let slide_width_emu = extract_attr(pres_xml, "cx")
            .and_then(|v| v.parse::<u64>().ok())
            .unwrap_or(BEAMER_16_9_WIDTH_EMU);
        let slide_height_emu = extract_attr(pres_xml, "cy")
            .and_then(|v| v.parse::<u64>().ok())
            .unwrap_or(BEAMER_16_9_HEIGHT_EMU);

        let mut slide_paths: Vec<(usize, String)> = package
            .part_names()
            .filter_map(|name| {
                let rest = name.strip_prefix("ppt/slides/slide")?;
                let num_str = rest.strip_suffix(".xml")?;
                let idx = num_str.parse::<usize>().ok()?;
                Some((idx, name.to_string()))
            })
            .collect();
        slide_paths.sort_by_key(|(idx, _)| *idx);

        let mut slides = Vec::with_capacity(slide_paths.len());
        for (idx, path) in slide_paths {
            let xml = package
                .get_part_str(&path)
                .ok_or_else(|| OoxmlError::MissingPart(path.clone()))?;
            let notes_path = format!("ppt/notesSlides/notesSlide{idx}.xml");
            let notes = package
                .get_part_str(&notes_path)
                .map(parse_notes_slide)
                .filter(|s| !s.is_empty());

            let slide_rels_path = format!("ppt/slides/_rels/slide{idx}.xml.rels");
            let rels =
                parse_slide_rels(package.get_part_str(&slide_rels_path).unwrap_or_default());

            slides.push(parse_slide_xml(idx, xml, notes, &rels, package));
        }

        let mut bag = OoxmlBag::default();
        for (name, bytes) in package.parts() {
            if !is_generated_pptx_part(name) {
                bag.preserved_parts.insert(name.clone(), bytes.clone());
            }
        }

        let title = slides
            .first()
            .map(|s| s.title.clone())
            .unwrap_or_else(|| "Presentation".to_string());

        Ok(PresentationIr {
            title,
            slide_width_emu,
            slide_height_emu,
            slides,
            bag,
        })
    }

    fn reconcile_encode(
        &self,
        ir: &PresentationIr,
        existing: &OoxmlPackage,
    ) -> Result<(OoxmlPackage, ReconciliationReport), OoxmlError> {
        let prev_manifest = existing
            .get_part_str(MANIFEST_PART_PATH)
            .and_then(|s| EmbeddedIrManifest::from_json(s).ok());
        let next_rev = prev_manifest.as_ref().map_or(1, |m| m.ir_revision + 1);

        let mut pkg = OoxmlPackage::new();
        let mut reused_zip_parts = Vec::new();

        for (name, bytes) in existing.parts() {
            if !is_generated_pptx_part(name) {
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

impl PptxCodec {
    fn write_core_parts(
        &self,
        ir: &PresentationIr,
        pkg: &mut OoxmlPackage,
        revision: u64,
    ) -> Result<EmbeddedIrManifest, OoxmlError> {
        for (name, bytes) in &ir.bag.preserved_parts {
            if pkg.get_part(name).is_none() {
                pkg.insert_part(name.clone(), bytes.clone());
            }
        }

        let mut fingerprints = Vec::new();
        let mut slide_id_entries = String::new();
        let mut pres_rels = String::from(
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
            <Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">",
        );

        for (zero_idx, slide) in ir.slides.iter().enumerate() {
            let num = zero_idx + 1;
            let slide_path = format!("ppt/slides/slide{num}.xml");
            let mut slide_rels = Vec::new();

            for fig in &slide.figures {
                if let Some(ref bytes) = fig.media_bytes {
                    let media_path = format!("ppt/{}", fig.target.trim_start_matches("../"));
                    pkg.insert_part(media_path, bytes.clone());
                }
                slide_rels.push((
                    fig.rel_id.clone(),
                    "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"
                        .to_string(),
                    fig.target.clone(),
                ));
            }

            if let Some(ref notes_text) = slide.notes {
                let notes_path = format!("ppt/notesSlides/notesSlide{num}.xml");
                let notes_xml = emit_notes_slide(notes_text);
                pkg.insert_part(notes_path, notes_xml.into_bytes());
                slide_rels.push((
                    "rIdNotes".to_string(),
                    "http://schemas.openxmlformats.org/officeDocument/2006/relationships/notesSlide"
                        .to_string(),
                    format!("../notesSlides/notesSlide{num}.xml"),
                ));
            }

            let slide_xml = emit_slide_xml(slide);
            fingerprints.push(NodeFingerprint {
                node_id: slide.id.clone(),
                part_path: slide_path.clone(),
                content_hash: fnv1a_hex(slide_xml.as_bytes()),
                opaque_tex: None,
            });
            pkg.insert_part(slide_path, slide_xml.into_bytes());

            let slide_rels_path = format!("ppt/slides/_rels/slide{num}.xml.rels");
            pkg.insert_part(slide_rels_path, build_rels_xml(&slide_rels).into_bytes());

            let rid = format!("rId{num}");
            slide_id_entries.push_str(&format!(
                "<p:sldId id=\"{}\" r:id=\"{rid}\"/>",
                256 + zero_idx
            ));
            pres_rels.push_str(&format!(
                "<Relationship Id=\"{rid}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide\" Target=\"slides/slide{num}.xml\"/>"
            ));
        }
        pres_rels.push_str("</Relationships>");

        let presentation_xml = format!(
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
            <p:presentation xmlns:p=\"{P_NS}\" xmlns:a=\"{A_NS}\" xmlns:r=\"{R_NS}\">\
            <p:sldIdLst>{slide_id_entries}</p:sldIdLst>\
            <p:sldSz cx=\"{}\" cy=\"{}\" type=\"screen16x9\"/>\
            <p:notesSz cx=\"6858000\" cy=\"9144000\"/>\
            </p:presentation>",
            ir.slide_width_emu, ir.slide_height_emu
        );

        pkg.insert_part(
            "ppt/presentation.xml".to_string(),
            presentation_xml.into_bytes(),
        );
        pkg.insert_part(
            "ppt/_rels/presentation.xml.rels".to_string(),
            pres_rels.into_bytes(),
        );

        let preserved_parts: Vec<String> = pkg
            .part_names()
            .filter(|n| !is_generated_pptx_part(n))
            .map(ToString::to_string)
            .collect();
        let manifest = EmbeddedIrManifest::new(
            OoxmlFormat::Pptx,
            revision,
            fingerprints,
            preserved_parts,
        );
        pkg.insert_part(
            MANIFEST_PART_PATH.to_string(),
            manifest.to_json().into_bytes(),
        );

        pkg.insert_part(
            "_rels/.rels".to_string(),
            build_root_pptx_rels().into_bytes(),
        );
        pkg.insert_part(
            "[Content_Types].xml".to_string(),
            build_pptx_content_types(pkg).into_bytes(),
        );

        Ok(manifest)
    }
}

fn is_generated_pptx_part(name: &str) -> bool {
    matches!(
        name,
        "[Content_Types].xml"
            | "_rels/.rels"
            | "ppt/presentation.xml"
            | "ppt/_rels/presentation.xml.rels"
            | MANIFEST_PART_PATH
    ) || name.starts_with("ppt/slides/slide")
        || name.starts_with("ppt/slides/_rels/slide")
        || name.starts_with("ppt/notesSlides/notesSlide")
}

fn emit_slide_xml(slide: &SlideIr) -> String {
    let mut shapes = String::new();

    // Title shape (`p:sp` with Beamer 16:9 top band geometry).
    let (title_y, title_cy) = match slide.layout {
        SlideLayoutKind::Title => (1_828_800u64, 1_371_600u64),
        _ => (365_760u64, 914_400u64),
    };
    shapes.push_str(&format!(
        "<p:sp>\
        <p:nvSpPr><p:cNvPr id=\"2\" name=\"Title\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"title\"/></p:nvPr></p:nvSpPr>\
        <p:spPr><a:xfrm><a:off x=\"609600\" y=\"{title_y}\"/><a:ext cx=\"10972800\" cy=\"{title_cy}\"/></a:xfrm></p:spPr>\
        <p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>{}</a:t></a:r></a:p></p:txBody>\
        </p:sp>",
        xml_escape(&slide.title)
    ));

    if let Some(ref subtitle) = slide.subtitle {
        shapes.push_str(&format!(
            "<p:sp>\
            <p:nvSpPr><p:cNvPr id=\"3\" name=\"Subtitle\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"subTitle\"/></p:nvPr></p:nvSpPr>\
            <p:spPr><a:xfrm><a:off x=\"609600\" y=\"3352800\"/><a:ext cx=\"10972800\" cy=\"914400\"/></a:xfrm></p:spPr>\
            <p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>{}</a:t></a:r></a:p></p:txBody>\
            </p:sp>",
            xml_escape(subtitle)
        ));
    }

    if !slide.body_blocks.is_empty() {
        let mut body_paras = String::new();
        for block in &slide.body_blocks {
            match block {
                BlockNode::Heading { inlines, .. } | BlockNode::Paragraph { inlines, .. } => {
                    body_paras.push_str("<a:p>");
                    emit_drawingml_inlines(inlines, &mut body_paras);
                    body_paras.push_str("</a:p>");
                }
                BlockNode::DisplayMath { latex, ast, .. } => {
                    let resolved = if ast.is_empty() && !latex.is_empty() {
                        latex_to_ast(latex)
                    } else {
                        ast.clone()
                    };
                    let omml = ast_to_omml_fragment(&resolved);
                    body_paras.push_str(&format!("<a:p><a14:m>{omml}</a14:m></a:p>"));
                }
                BlockNode::OpaqueBlock { raw_xml, .. } => {
                    body_paras.push_str(raw_xml);
                }
                BlockNode::Table(_) | BlockNode::Figure(_) => {}
            }
        }
        shapes.push_str(&format!(
            "<p:sp>\
            <p:nvSpPr><p:cNvPr id=\"4\" name=\"Body\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"body\"/></p:nvPr></p:nvSpPr>\
            <p:spPr><a:xfrm><a:off x=\"609600\" y=\"1463040\"/><a:ext cx=\"10972800\" cy=\"4754880\"/></a:xfrm></p:spPr>\
            <p:txBody><a:bodyPr/><a:lstStyle/>{body_paras}</p:txBody>\
            </p:sp>"
        ));
    }

    for (pic_idx, fig) in slide.figures.iter().enumerate() {
        shapes.push_str(&format!(
            "<p:pic>\
            <p:nvPicPr><p:cNvPr id=\"{id}\" name=\"{name}\" descr=\"{alt}\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr>\
            <p:blipFill><a:blip r:embed=\"{rel}\"/></p:blipFill>\
            <p:spPr><a:xfrm><a:off x=\"6400800\" y=\"1645920\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm></p:spPr>\
            </p:pic>",
            id = 10 + pic_idx,
            name = xml_escape(&fig.id),
            alt = xml_escape(&fig.alt_text),
            rel = xml_escape(&fig.rel_id),
            cx = fig.width_emu,
            cy = fig.height_emu
        ));
    }

    format!(
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
        <p:sld xmlns:p=\"{P_NS}\" xmlns:a=\"{A_NS}\" xmlns:r=\"{R_NS}\" \
        xmlns:a14=\"{A14_NS}\" xmlns:m=\"{M_NS}\">\
        <p:cSld><p:spTree>\
        <p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>\
        <p:grpSpPr/>\
        {shapes}\
        </p:spTree></p:cSld></p:sld>"
    )
}

fn emit_drawingml_inlines(inlines: &[InlineNode], out: &mut String) {
    for inline in inlines {
        match inline {
            InlineNode::Text {
                text, bold, italic, ..
            } => {
                out.push_str("<a:r>");
                if *bold || *italic {
                    out.push_str("<a:rPr");
                    if *bold {
                        out.push_str(" b=\"1\"");
                    }
                    if *italic {
                        out.push_str(" i=\"1\"");
                    }
                    out.push_str("/>");
                }
                out.push_str("<a:t>");
                out.push_str(&xml_escape(text));
                out.push_str("</a:t></a:r>");
            }
            InlineNode::MathInline { latex, ast } => {
                let resolved = if ast.is_empty() && !latex.is_empty() {
                    latex_to_ast(latex)
                } else {
                    ast.clone()
                };
                out.push_str("<a14:m>");
                out.push_str(&ast_to_omml_fragment(&resolved));
                out.push_str("</a14:m>");
            }
            InlineNode::Hyperlink { text, target } => {
                out.push_str("<a:r><a:t>");
                out.push_str(&xml_escape(text));
                out.push_str(" (");
                out.push_str(&xml_escape(target));
                out.push_str(")</a:t></a:r>");
            }
            InlineNode::OpaqueXml(raw) => out.push_str(raw),
        }
    }
}

fn emit_notes_slide(notes: &str) -> String {
    format!(
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
        <p:notes xmlns:p=\"{P_NS}\" xmlns:a=\"{A_NS}\" xmlns:r=\"{R_NS}\">\
        <p:cSld><p:spTree>\
        <p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>\
        <p:grpSpPr/>\
        <p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Notes\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"body\"/></p:nvPr></p:nvSpPr>\
        <p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>{}</a:t></a:r></a:p></p:txBody></p:sp>\
        </p:spTree></p:cSld></p:notes>",
        xml_escape(notes)
    )
}

fn build_root_pptx_rels() -> String {
    format!(
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
        <Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\
        <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"ppt/presentation.xml\"/>\
        <Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXml\" Target=\"{MANIFEST_PART_PATH}\"/>\
        </Relationships>"
    )
}

fn build_rels_xml(rels: &[(String, String, String)]) -> String {
    let mut out = String::from(
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
        <Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">",
    );
    for (id, rel_type, target) in rels {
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

fn build_pptx_content_types(pkg: &OoxmlPackage) -> String {
    let mut extensions = BTreeSet::new();
    let mut overrides = String::new();
    for name in pkg.part_names() {
        if let Some((_, ext)) = name.rsplit_once('.') {
            extensions.insert(ext.to_ascii_lowercase());
        }
        let escaped_name = xml_escape(name);
        if name.starts_with("ppt/slides/slide") && name.ends_with(".xml") {
            overrides.push_str(&format!(
                "<Override PartName=\"/{escaped_name}\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slide+xml\"/>"
            ));
        } else if name.starts_with("ppt/notesSlides/notesSlide") && name.ends_with(".xml") {
            overrides.push_str(&format!(
                "<Override PartName=\"/{escaped_name}\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.notesSlide+xml\"/>"
            ));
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
    out.push_str(
        "<Override PartName=\"/ppt/presentation.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml\"/>",
    );
    out.push_str(&overrides);
    out.push_str("</Types>");
    out
}

// ---------------------------------------------------------------------------
// PresentationML XML Parsing Helpers
// ---------------------------------------------------------------------------

fn parse_slide_rels(xml: &str) -> std::collections::BTreeMap<String, String> {
    let mut map = std::collections::BTreeMap::new();
    let mut pos = 0usize;
    while let Some(idx) = xml[pos..].find("<Relationship ") {
        let start = pos + idx;
        let Some(end) = xml[start..].find("/>") else {
            break;
        };
        let tag = &xml[start..start + end + 2];
        if let (Some(id), Some(target)) = (extract_attr(tag, "Id"), extract_attr(tag, "Target")) {
            map.insert(id, target);
        }
        pos = start + end + 2;
    }
    map
}

fn parse_notes_slide(xml: &str) -> String {
    extract_tag_blocks(xml, "a:t")
        .into_iter()
        .map(|t| xml_unescape(strip_tag(&t)))
        .collect::<Vec<_>>()
        .join("\n")
}

fn parse_slide_xml(
    idx: usize,
    xml: &str,
    notes: Option<String>,
    rels: &std::collections::BTreeMap<String, String>,
    package: &OoxmlPackage,
) -> SlideIr {
    let mut title = String::new();
    let mut subtitle = None;
    let mut body_blocks = Vec::new();
    let mut figures = Vec::new();
    let mut block_counter = 0usize;

    for sp in extract_tag_blocks(xml, "p:sp") {
        let ph_type = extract_attr(&sp, "type").unwrap_or_default();
        match ph_type.as_str() {
            "title" | "ctrTitle" => {
                title = extract_tag_blocks(&sp, "a:t")
                    .into_iter()
                    .map(|t| xml_unescape(strip_tag(&t)))
                    .collect();
            }
            "subTitle" => {
                let st: String = extract_tag_blocks(&sp, "a:t")
                    .into_iter()
                    .map(|t| xml_unescape(strip_tag(&t)))
                    .collect();
                if !st.is_empty() {
                    subtitle = Some(st);
                }
            }
            _ => {
                for para in extract_tag_blocks(&sp, "a:p") {
                    block_counter += 1;
                    let bid = format!("slide-{idx}-blk-{block_counter}");
                    if para.contains("<a14:m>") && !para.contains("<a:r>") {
                        if let Some(omml) = extract_tag_blocks(&para, "m:oMath").into_iter().next()
                        {
                            if let Ok(ast) = omml_to_ast(&omml) {
                                let latex = ast_to_latex(&ast);
                                body_blocks.push(BlockNode::DisplayMath {
                                    id: bid,
                                    latex,
                                    ast,
                                });
                                continue;
                            }
                        }
                    }
                    let inlines = parse_drawingml_inlines(&para);
                    if !inlines.is_empty() {
                        body_blocks.push(BlockNode::Paragraph { id: bid, inlines });
                    }
                }
            }
        }
    }

    for pic in extract_tag_blocks(xml, "p:pic") {
        let rel_id = extract_attr(&pic, "r:embed").unwrap_or_else(|| "rIdPic".to_string());
        let target = rels
            .get(&rel_id)
            .cloned()
            .unwrap_or_else(|| "../media/pic1.png".to_string());
        let media_path = format!("ppt/{}", target.trim_start_matches("../"));
        let media_bytes = package.get_part(&media_path).map(<[u8]>::to_vec);
        figures.push(FigureIr {
            id: extract_attr(&pic, "name").unwrap_or_else(|| format!("pic-{idx}")),
            rel_id,
            target,
            alt_text: extract_attr(&pic, "descr").unwrap_or_default(),
            caption: None,
            width_emu: extract_attr(&pic, "cx")
                .and_then(|s| s.parse::<u64>().ok())
                .unwrap_or(4_572_000),
            height_emu: extract_attr(&pic, "cy")
                .and_then(|s| s.parse::<u64>().ok())
                .unwrap_or(3_429_000),
            media_bytes,
        });
    }

    let layout = if subtitle.is_some() && body_blocks.is_empty() {
        SlideLayoutKind::Title
    } else {
        SlideLayoutKind::Content
    };

    SlideIr {
        id: format!("slide-{idx}"),
        index: idx,
        layout,
        title,
        subtitle,
        body_blocks,
        figures,
        notes,
        bag: OoxmlBag::default(),
    }
}

fn parse_drawingml_inlines(para_xml: &str) -> Vec<InlineNode> {
    let mut inlines = Vec::new();
    let inner = strip_tag(para_xml);
    let mut pos = 0usize;
    while pos < inner.len() {
        let rest = &inner[pos..];
        let next_r = rest.find("<a:r>");
        let next_m = rest.find("<a14:m>");
        match (next_r, next_m) {
            (Some(r), Some(m)) if r < m => {
                if let Some(end) = rest[r..].find("</a:r>") {
                    let frag = &rest[r..r + end + 6];
                    if let Some(t) = extract_tag_blocks(frag, "a:t").into_iter().next() {
                        let bold = frag.contains("b=\"1\"");
                        let italic = frag.contains("i=\"1\"");
                        inlines.push(InlineNode::Text {
                            text: xml_unescape(strip_tag(&t)),
                            bold,
                            italic,
                            code: false,
                        });
                    }
                    pos += r + end + 6;
                } else {
                    break;
                }
            }
            (Some(r), None) => {
                if let Some(end) = rest[r..].find("</a:r>") {
                    let frag = &rest[r..r + end + 6];
                    if let Some(t) = extract_tag_blocks(frag, "a:t").into_iter().next() {
                        let bold = frag.contains("b=\"1\"");
                        let italic = frag.contains("i=\"1\"");
                        inlines.push(InlineNode::Text {
                            text: xml_unescape(strip_tag(&t)),
                            bold,
                            italic,
                            code: false,
                        });
                    }
                    pos += r + end + 6;
                } else {
                    break;
                }
            }
            (_, Some(m)) => {
                if let Some(end) = rest[m..].find("</a14:m>") {
                    let frag = &rest[m..m + end + 8];
                    if let Some(omml) = extract_tag_blocks(frag, "m:oMath").into_iter().next() {
                        if let Ok(ast) = omml_to_ast(&omml) {
                            let latex = ast_to_latex(&ast);
                            inlines.push(InlineNode::MathInline { latex, ast });
                        }
                    }
                    pos += m + end + 8;
                } else {
                    break;
                }
            }
            (None, None) => break,
        }
    }
    inlines
}

fn strip_tag(xml: &str) -> &str {
    let Some(gt) = xml.find('>') else {
        return xml;
    };
    let Some(lt) = xml.rfind("</") else {
        return "";
    };
    if gt + 1 <= lt { &xml[gt + 1..lt] } else { "" }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pptx_beamer_16_9_round_trip_and_reconciliation() {
        let codec = PptxCodec;
        let mut deck = PresentationIr::new_beamer_16_9("TeXSync v4 Architecture");
        deck.slides.push(SlideIr {
            id: "slide-1".to_string(),
            index: 1,
            layout: SlideLayoutKind::Title,
            title: "TeXSync v4".to_string(),
            subtitle: Some("Beamer 16:9 to PowerPoint".to_string()),
            body_blocks: Vec::new(),
            figures: Vec::new(),
            notes: Some("Welcome the audience and explain bidirectional sync.".to_string()),
            bag: OoxmlBag::default(),
        });
        deck.slides.push(SlideIr {
            id: "slide-2".to_string(),
            index: 2,
            layout: SlideLayoutKind::Content,
            title: "Math Engine".to_string(),
            subtitle: None,
            body_blocks: vec![
                BlockNode::Paragraph {
                    id: "s2-b1".to_string(),
                    inlines: vec![
                        InlineNode::plain("Euler identity: "),
                        InlineNode::math_inline(r"e^{i\pi} + 1 = 0"),
                    ],
                },
                BlockNode::DisplayMath {
                    id: "s2-b2".to_string(),
                    latex: r"\sum_{k=1}^{n} k = \frac{n(n+1)}{2}".to_string(),
                    ast: latex_to_ast(r"\sum_{k=1}^{n} k = \frac{n(n+1)}{2}"),
                },
            ],
            figures: vec![FigureIr {
                id: "pic-1".to_string(),
                rel_id: "rIdPic1".to_string(),
                target: "../media/arch.png".to_string(),
                alt_text: "Core crates".to_string(),
                caption: None,
                width_emu: 4_000_000,
                height_emu: 2_500_000,
                media_bytes: Some(vec![0x89, b'P', b'N', b'G']),
            }],
            notes: Some("Highlight lossless OMML inside a14:m.".to_string()),
            bag: OoxmlBag::default(),
        });
        deck.bag
            .preserved_parts
            .insert("ppt/theme/theme1.xml".to_string(), b"<a:theme/>".to_vec());

        let pkg = codec.encode(&deck).expect("pptx encode should succeed");
        let s2_xml = pkg
            .get_part_str("ppt/slides/slide2.xml")
            .expect("slide2 must exist");
        assert!(s2_xml.contains("<p:sld"));
        assert!(s2_xml.contains("<a14:m>"));
        assert!(s2_xml.contains("<p:pic>"));
        assert!(pkg.get_part_str("ppt/notesSlides/notesSlide2.xml").is_some());
        assert!(pkg.get_part_str(MANIFEST_PART_PATH).is_some());

        let zip = pkg.to_zip_bytes();
        let reloaded = OoxmlPackage::from_zip_bytes(&zip).expect("pptx zip round-trip");
        let decoded = codec.decode(&reloaded).expect("pptx decode should succeed");
        assert_eq!(decoded.slide_width_emu, BEAMER_16_9_WIDTH_EMU);
        assert_eq!(decoded.slide_height_emu, BEAMER_16_9_HEIGHT_EMU);
        assert_eq!(decoded.slides.len(), 2);
        assert_eq!(
            decoded.slides[1].notes.as_deref(),
            Some("Highlight lossless OMML inside a14:m.")
        );
        assert_eq!(decoded.slides[1].figures.len(), 1);

        // Reconcile after modifying slide 2 only.
        let mut deck_v2 = deck.clone();
        deck_v2.slides[1].title = "Math Engine v2".to_string();
        let (reconciled, report) = codec
            .reconcile_encode(&deck_v2, &reloaded)
            .expect("pptx reconcile_encode should succeed");
        assert_eq!(report.unchanged_nodes, vec!["slide-1"]);
        assert_eq!(report.modified_nodes, vec!["slide-2"]);
        assert!(report
            .reused_zip_parts
            .contains(&"ppt/theme/theme1.xml".to_string()));
        assert_eq!(
            reconciled.get_part("ppt/theme/theme1.xml"),
            Some(b"<a:theme/>".as_slice())
        );
    }

    #[test]
    fn content_types_escapes_special_xml_chars_in_part_name() {
        let mut pkg = OoxmlPackage::new();
        pkg.insert_part(
            "ppt/slides/slide\"&<1>.xml".to_string(),
            b"<p:sld/>".to_vec(),
        );
        let ct = build_pptx_content_types(&pkg);
        assert!(ct.contains("PartName=\"/ppt/slides/slide&quot;&amp;&lt;1&gt;.xml\""));
        assert!(!ct.contains("slide\"&<1>"));
    }
}
