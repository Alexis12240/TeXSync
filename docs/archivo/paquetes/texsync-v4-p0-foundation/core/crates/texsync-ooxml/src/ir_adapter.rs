// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Bidirectional lossless OOXML adapter bridging canonical
//! `texsync_ir::schema::IrDocument` with `.docx` ([`DocxCodec`]) and `.pptx`
//! ([`PptxCodec`]) packages.
//!
//! Security & architectural guarantees:
//! - Single source of truth: preserves `texsync_ir::schema::OoxmlBag` and
//!   `texsync_ir::schema::EmbeddedIrManifest` inside `customXml/texsync-ir.json`.
//! - Math delegation: routes inline and display formulas through
//!   `texsync_math::{latex_to_ast, ast_to_omml_fragment, omml_to_ast}`.
//! - Lossless `RawTex`: wraps verbatim LaTeX fragments safely inside XML-escaped
//!   opaque markers so they survive Word/PowerPoint round-trips intact.
//! - Security controls: enforces `texsync_ir::limits::ResourceLimits`, validates
//!   every OPC part path with `texsync_ir::security::validate_zip_entry_path`,
//!   and XML-escapes every attribute including `PartName` in `[Content_Types].xml`.

use std::collections::{BTreeMap, BTreeSet};

use texsync_ir::limits::ResourceLimits;
use texsync_ir::schema::{
    DocumentMode, EmbeddedIrManifest as IrManifest, IR_SCHEMA_VERSION, IrDocument, IrNode,
    IrNodeKind, OoxmlBag as IrOoxmlBag, RawTex, SpanAnchor, TextStyle,
};
use texsync_ir::security::validate_zip_entry_path;
use texsync_math::{ast_to_latex, ast_to_omml_fragment, latex_to_ast, omml_to_ast};

use crate::docx_codec::DocxCodec;
use crate::manifest::MANIFEST_PART_PATH;
use crate::pptx_codec::{BEAMER_16_9_HEIGHT_EMU, BEAMER_16_9_WIDTH_EMU, PptxCodec};
use crate::{
    BlockNode, DocumentIr, FigureIr, InlineNode, OoxmlBag as CodecOoxmlBag, OoxmlCodec, OoxmlError,
    OoxmlFormat, OoxmlPackage, PresentationIr, SlideIr, SlideLayoutKind, TableCellIr, TableIr,
    xml_escape, xml_unescape,
};

/// Default figure width in EMU (`3.5 in` = `3_200_400 EMU`) when unspecified.
const DEFAULT_FIGURE_WIDTH_EMU: u64 = 3_200_400;
/// Default figure height in EMU (`2.0 in` = `1_828_800 EMU`) when unspecified.
const DEFAULT_FIGURE_HEIGHT_EMU: u64 = 1_828_800;

/// XML marker tag prefix used inside opaque blocks to preserve `RawTex` losslessly.
const RAW_TEX_TAG_PREFIX: &str = "<w:p><w:r><w:t xml:space=\"preserve\">[TEXSYNC_RAWTEX:";
const RAW_TEX_TAG_SUFFIX: &str = "]</w:t></w:r></w:p>";

/// Companion OPC part storing canonical document-level `OoxmlBag`, preamble, and
/// `RawTex` metadata alongside `customXml/texsync-ir.json`.
pub const CANONICAL_SIDEBAR_PART_PATH: &str = "customXml/texsync-canonical-meta.json";

/// Bidirectional lossless adapter between canonical [`IrDocument`] and OOXML packages.
#[derive(Debug, Clone)]
pub struct CanonicalOoxmlAdapter {
    limits: ResourceLimits,
    docx_codec: DocxCodec,
    pptx_codec: PptxCodec,
}

impl Default for CanonicalOoxmlAdapter {
    fn default() -> Self {
        Self::new()
    }
}

impl CanonicalOoxmlAdapter {
    /// Creates an adapter initialized with default [`ResourceLimits`].
    #[must_use]
    pub fn new() -> Self {
        Self {
            limits: ResourceLimits::default(),
            docx_codec: DocxCodec,
            pptx_codec: PptxCodec,
        }
    }

    /// Creates an adapter with explicit [`ResourceLimits`].
    #[must_use]
    pub fn with_limits(limits: ResourceLimits) -> Self {
        Self {
            limits,
            docx_codec: DocxCodec,
            pptx_codec: PptxCodec,
        }
    }

    /// Returns the active [`ResourceLimits`].
    #[must_use]
    pub const fn limits(&self) -> &ResourceLimits {
        &self.limits
    }

    /// Encodes a canonical [`IrDocument`] into an [`OoxmlPackage`] (`.pptx` for
    /// [`DocumentMode::Beamer16x9`], `.docx` for `Article` / `Report` / `Book`).
    ///
    /// # Errors
    /// Returns [`OoxmlError`] if limits or OPC path security checks fail, or if
    /// the underlying codec rejects the document.
    pub fn encode(&self, doc: &IrDocument) -> Result<OoxmlPackage, OoxmlError> {
        let mut normalized = doc.clone();
        normalized.refresh_manifest();

        let (mut pkg, format) = if normalized.mode.is_presentation() {
            let pres_ir = ir_to_presentation(&normalized);
            let pkg = self.pptx_codec.encode(&pres_ir)?;
            (pkg, OoxmlFormat::Pptx)
        } else {
            let doc_ir = ir_to_document(&normalized);
            let pkg = self.docx_codec.encode(&doc_ir)?;
            (pkg, OoxmlFormat::Docx)
        };

        // Embed canonical texsync-ir EmbeddedIrManifest in customXml/texsync-ir.json.
        pkg.insert_part(
            MANIFEST_PART_PATH.to_owned(),
            normalized.manifest.to_json_string().into_bytes(),
        );

        // Embed lossless sidecar metadata (OoxmlBag, preamble, class_options, RawTex payloads, spans).
        let sidecar_json = serialize_canonical_sidecar(&normalized);
        pkg.insert_part(
            CANONICAL_SIDEBAR_PART_PATH.to_owned(),
            sidecar_json.into_bytes(),
        );

        // Rebuild [Content_Types].xml with strict XML escaping on ALL attributes including PartName.
        let safe_content_types = build_escaped_content_types(&pkg, format);
        pkg.insert_part("[Content_Types].xml".to_owned(), safe_content_types.into_bytes());

        self.validate_package(&pkg)?;
        Ok(pkg)
    }

    /// Encodes `doc` directly into stored ZIP bytes after validating limits and paths.
    ///
    /// # Errors
    /// Returns [`OoxmlError`] if encoding or validation fails.
    pub fn encode_to_zip_bytes(&self, doc: &IrDocument) -> Result<Vec<u8>, OoxmlError> {
        let pkg = self.encode(doc)?;
        let bytes = pkg.to_zip_bytes();
        if bytes.len() > self.limits.max_zip_uncompressed_bytes {
            return Err(OoxmlError::InvalidZip(format!(
                "encoded ZIP size {} exceeds limit {}",
                bytes.len(),
                self.limits.max_zip_uncompressed_bytes
            )));
        }
        Ok(bytes)
    }

    /// Decodes an [`OoxmlPackage`] back into a canonical [`IrDocument`], validating
    /// `ResourceLimits` and `validate_zip_entry_path` before parsing.
    ///
    /// # Errors
    /// Returns [`OoxmlError`] if any part path fails Zip Slip validation, if size/entry
    /// limits are exceeded, or if the package XML/manifest is malformed.
    pub fn decode(&self, package: &OoxmlPackage) -> Result<IrDocument, OoxmlError> {
        self.validate_package(package)?;

        let format = if package.get_part("ppt/presentation.xml").is_some() {
            OoxmlFormat::Pptx
        } else if package.get_part("word/document.xml").is_some() {
            OoxmlFormat::Docx
        } else {
            return Err(OoxmlError::MissingPart(
                "word/document.xml or ppt/presentation.xml".to_owned(),
            ));
        };

        let parsed_manifest = package
            .get_part_str(MANIFEST_PART_PATH)
            .and_then(|raw| parse_canonical_manifest_json(raw).ok());

        let sidecar = package
            .get_part_str(CANONICAL_SIDEBAR_PART_PATH)
            .and_then(|raw| parse_canonical_sidecar(raw).ok());

        let mode = parsed_manifest
            .as_ref()
            .map(|m| m.mode)
            .unwrap_or(match format {
                OoxmlFormat::Pptx => DocumentMode::Beamer16x9,
                OoxmlFormat::Docx => DocumentMode::Article,
            });
        let doc_id = parsed_manifest
            .as_ref()
            .map(|m| m.document_id.clone())
            .unwrap_or_else(|| "decoded-ooxml".to_owned());

        let mut doc = IrDocument::new(doc_id, mode);

        match format {
            OoxmlFormat::Docx => {
                let doc_ir = self.docx_codec.decode(package)?;
                doc.title = doc_ir.title;
                doc.ooxml_bag.xml_fragments = doc_ir.bag.raw_fragments;
                for block in doc_ir.blocks {
                    doc.nodes.push(block_to_ir_node(block, sidecar.as_ref()));
                }
            }
            OoxmlFormat::Pptx => {
                let pres_ir = self.pptx_codec.decode(package)?;
                doc.title = Some(pres_ir.title);
                doc.ooxml_bag.xml_fragments = pres_ir.bag.raw_fragments;
                for slide in pres_ir.slides {
                    doc.nodes.push(slide_to_ir_node(slide, sidecar.as_ref()));
                }
            }
        }

        // Restore lossless sidecar fields (OoxmlBag, preamble, metadata, exact RawTex nodes).
        if let Some(meta) = sidecar {
            if meta.title.is_some() {
                doc.title = meta.title;
            }
            doc.author = meta.author;
            doc.date = meta.date;
            doc.class_options = meta.class_options;
            doc.preamble = meta.preamble;
            if meta.ooxml_bag.part_uri.is_some() {
                doc.ooxml_bag.part_uri = meta.ooxml_bag.part_uri;
            }
            for (k, v) in meta.ooxml_bag.properties {
                doc.ooxml_bag.properties.insert(k, v);
            }
            for (k, v) in meta.ooxml_bag.relationships {
                doc.ooxml_bag.relationships.insert(k, v);
            }
            for frag in meta.ooxml_bag.xml_fragments {
                if !doc.ooxml_bag.xml_fragments.contains(&frag) {
                    doc.ooxml_bag.xml_fragments.push(frag);
                }
            }
            restore_node_metadata(&mut doc.nodes, &meta.node_raw_tex, &meta.node_spans);
        }

        if let Some(manifest) = parsed_manifest {
            doc.manifest = manifest;
        } else {
            doc.refresh_manifest();
        }

        Ok(doc)
    }

    /// Decodes a canonical [`IrDocument`] directly from ZIP archive bytes.
    ///
    /// # Errors
    /// Returns [`OoxmlError`] if input size exceeds [`ResourceLimits::max_input_bytes`],
    /// if the ZIP is malformed, or if path/limit validation fails.
    pub fn decode_from_zip_bytes(&self, bytes: &[u8]) -> Result<IrDocument, OoxmlError> {
        if bytes.len() > self.limits.max_input_bytes {
            return Err(OoxmlError::InvalidZip(format!(
                "input ZIP size {} exceeds limit {}",
                bytes.len(),
                self.limits.max_input_bytes
            )));
        }
        let pkg = OoxmlPackage::from_zip_bytes(bytes)?;
        self.decode(&pkg)
    }

    /// Validates all OPC part paths and total byte/entry counts in `package`
    /// against `texsync_ir::security::validate_zip_entry_path` and [`ResourceLimits`].
    ///
    /// # Errors
    /// Returns [`OoxmlError::InvalidZip`] on Zip Slip or resource limit violations.
    pub fn validate_package(&self, package: &OoxmlPackage) -> Result<(), OoxmlError> {
        let mut entry_count: usize = 0;
        let mut total_bytes: usize = 0;

        for (name, data) in package.parts() {
            entry_count = entry_count.saturating_add(1);
            if entry_count > self.limits.max_zip_entries {
                return Err(OoxmlError::InvalidZip(format!(
                    "package entry count exceeds limit {}",
                    self.limits.max_zip_entries
                )));
            }

            validate_zip_entry_path(name)
                .map_err(|err| OoxmlError::InvalidZip(format!("unsafe OPC part `{name}`: {err}")))?;

            total_bytes = total_bytes
                .checked_add(data.len())
                .ok_or_else(|| OoxmlError::InvalidZip("uncompressed size overflow".to_owned()))?;
            if total_bytes > self.limits.max_zip_uncompressed_bytes {
                return Err(OoxmlError::InvalidZip(format!(
                    "uncompressed package size {total_bytes} exceeds limit {}",
                    self.limits.max_zip_uncompressed_bytes
                )));
            }

            if name.ends_with(".xml") && data.len() > self.limits.max_xml_bytes {
                return Err(OoxmlError::InvalidXml(format!(
                    "XML part `{name}` ({} bytes) exceeds limit {}",
                    data.len(),
                    self.limits.max_xml_bytes
                )));
            }
        }

        Ok(())
    }
}

/// Builds `[Content_Types].xml` while applying strict XML attribute escaping to
/// EVERY attribute, explicitly including `PartName` (`SEC-06`).
#[must_use]
pub fn build_escaped_content_types(pkg: &OoxmlPackage, format: OoxmlFormat) -> String {
    let mut xml = String::from(
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\
         <Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\
         <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\
         <Default Extension=\"xml\" ContentType=\"application/xml\"/>\
         <Default Extension=\"json\" ContentType=\"application/json\"/>\
         <Default Extension=\"png\" ContentType=\"image/png\"/>\
         <Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>\
         <Default Extension=\"svg\" ContentType=\"image/svg+xml\"/>",
    );

    match format {
        OoxmlFormat::Docx => {
            xml.push_str(
                "<Override PartName=\"/word/document.xml\" \
                 ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>",
            );
        }
        OoxmlFormat::Pptx => {
            xml.push_str(
                "<Override PartName=\"/ppt/presentation.xml\" \
                 ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml\"/>",
            );
        }
    }

    let mut emitted: BTreeSet<String> = BTreeSet::new();
    emitted.insert("word/document.xml".to_owned());
    emitted.insert("ppt/presentation.xml".to_owned());

    for name in pkg.part_names() {
        if emitted.contains(name) {
            continue;
        }
        let content_type = if name == MANIFEST_PART_PATH || name == CANONICAL_SIDEBAR_PART_PATH {
            Some("application/json")
        } else if name.starts_with("ppt/slides/slide") && name.ends_with(".xml") {
            Some("application/vnd.openxmlformats-officedocument.presentationml.slide+xml")
        } else if name.starts_with("ppt/notesSlides/notesSlide") && name.ends_with(".xml") {
            Some("application/vnd.openxmlformats-officedocument.presentationml.notesSlide+xml")
        } else {
            None
        };

        if let Some(ct) = content_type {
            let escaped_part = xml_escape(&format!("/{}", name.trim_start_matches('/')));
            let escaped_ct = xml_escape(ct);
            xml.push_str("<Override PartName=\"");
            xml.push_str(&escaped_part);
            xml.push_str("\" ContentType=\"");
            xml.push_str(&escaped_ct);
            xml.push_str("\"/>");
            emitted.insert(name.to_owned());
        }
    }

    xml.push_str("</Types>");
    xml
}

// ---------------------------------------------------------------------------
// IrDocument -> DocumentIr / PresentationIr (Encoding)
// ---------------------------------------------------------------------------

fn ir_to_document(doc: &IrDocument) -> DocumentIr {
    let mut blocks = Vec::with_capacity(doc.nodes.len());
    for node in &doc.nodes {
        blocks.push(ir_node_to_block(node));
    }
    let mut bag = CodecOoxmlBag::default();
    bag.raw_fragments = doc.ooxml_bag.xml_fragments.clone();
    DocumentIr {
        title: doc.title.clone(),
        blocks,
        bag,
    }
}

fn ir_to_presentation(doc: &IrDocument) -> PresentationIr {
    let title = doc
        .title
        .clone()
        .unwrap_or_else(|| doc.id.clone());
    let mut pres = PresentationIr::new_beamer_16_9(title);
    pres.slide_width_emu = BEAMER_16_9_WIDTH_EMU;
    pres.slide_height_emu = BEAMER_16_9_HEIGHT_EMU;
    pres.bag.raw_fragments = doc.ooxml_bag.xml_fragments.clone();

    let mut loose_blocks: Vec<BlockNode> = Vec::new();
    for (idx, node) in doc.nodes.iter().enumerate() {
        match &node.kind {
            IrNodeKind::SlideFrame {
                title: frame_title,
                subtitle,
                options: _,
                children,
            } => {
                if !loose_blocks.is_empty() {
                    let slide_num = pres.slides.len() + 1;
                    pres.slides.push(SlideIr {
                        id: format!("auto-slide-{slide_num}"),
                        index: slide_num,
                        layout: SlideLayoutKind::Content,
                        title: doc.title.clone().unwrap_or_default(),
                        subtitle: None,
                        body_blocks: std::mem::take(&mut loose_blocks),
                        figures: Vec::new(),
                        notes: None,
                        bag: CodecOoxmlBag::default(),
                    });
                }

                let mut body_blocks = Vec::new();
                let mut figures = Vec::new();
                for child in children {
                    if let IrNodeKind::Figure {
                        path,
                        caption,
                        width_emu,
                        height_emu,
                        ..
                    } = &child.kind
                    {
                        figures.push(FigureIr {
                            id: child.id.clone(),
                            rel_id: format!("rIdFig{}", figures.len() + 1),
                            target: sanitize_rel_target(path),
                            alt_text: caption.clone().unwrap_or_default(),
                            caption: caption.clone(),
                            width_emu: width_emu.unwrap_or(DEFAULT_FIGURE_WIDTH_EMU),
                            height_emu: height_emu.unwrap_or(DEFAULT_FIGURE_HEIGHT_EMU),
                            media_bytes: None,
                        });
                    } else {
                        body_blocks.push(ir_node_to_block(child));
                    }
                }

                let mut slide_bag = CodecOoxmlBag::default();
                slide_bag.raw_fragments = node.ooxml_bag.xml_fragments.clone();

                pres.slides.push(SlideIr {
                    id: node.id.clone(),
                    index: idx + 1,
                    layout: if subtitle.is_some() && body_blocks.is_empty() {
                        SlideLayoutKind::Title
                    } else {
                        SlideLayoutKind::Content
                    },
                    title: frame_title.clone().unwrap_or_default(),
                    subtitle: subtitle.clone(),
                    body_blocks,
                    figures,
                    notes: None,
                    bag: slide_bag,
                });
            }
            _ => {
                loose_blocks.push(ir_node_to_block(node));
            }
        }
    }

    if !loose_blocks.is_empty() || pres.slides.is_empty() {
        let slide_num = pres.slides.len() + 1;
        pres.slides.push(SlideIr {
            id: format!("auto-slide-{slide_num}"),
            index: slide_num,
            layout: SlideLayoutKind::Content,
            title: doc.title.clone().unwrap_or_default(),
            subtitle: None,
            body_blocks: loose_blocks,
            figures: Vec::new(),
            notes: None,
            bag: CodecOoxmlBag::default(),
        });
    }

    pres
}

fn ir_node_to_block(node: &IrNode) -> BlockNode {
    match &node.kind {
        IrNodeKind::Heading {
            level,
            title,
            numbered: _,
            label: _,
        } => BlockNode::Heading {
            id: node.id.clone(),
            level: (*level).max(1),
            inlines: vec![InlineNode::plain(title.clone())],
        },
        IrNodeKind::SlideFrame {
            title,
            children,
            ..
        } => {
            let mut inlines = Vec::new();
            if let Some(t) = title {
                inlines.push(InlineNode::Text {
                    text: t.clone(),
                    bold: true,
                    italic: false,
                    code: false,
                });
            }
            for child in children {
                inlines.extend(ir_node_to_inlines(child));
            }
            BlockNode::Paragraph {
                id: node.id.clone(),
                inlines,
            }
        }
        IrNodeKind::Paragraph { children } => {
            let mut inlines = Vec::new();
            for child in children {
                inlines.extend(ir_node_to_inlines(child));
            }
            BlockNode::Paragraph {
                id: node.id.clone(),
                inlines,
            }
        }
        IrNodeKind::TextRun { text, style } => BlockNode::Paragraph {
            id: node.id.clone(),
            inlines: vec![InlineNode::Text {
                text: text.clone(),
                bold: style.bold,
                italic: style.italic,
                code: style.monospace,
            }],
        },
        IrNodeKind::MathInline { tex, .. } => {
            let ast = latex_to_ast(tex);
            BlockNode::Paragraph {
                id: node.id.clone(),
                inlines: vec![InlineNode::MathInline {
                    latex: tex.clone(),
                    ast,
                }],
            }
        }
        IrNodeKind::MathBlock { tex, .. } => {
            let ast = latex_to_ast(tex);
            BlockNode::DisplayMath {
                id: node.id.clone(),
                latex: tex.clone(),
                ast,
            }
        }
        IrNodeKind::Figure {
            path,
            caption,
            width_emu,
            height_emu,
            ..
        } => BlockNode::Figure(FigureIr {
            id: node.id.clone(),
            rel_id: format!("rId_{}", sanitize_id_token(&node.id)),
            target: sanitize_rel_target(path),
            alt_text: caption.clone().unwrap_or_default(),
            caption: caption.clone(),
            width_emu: width_emu.unwrap_or(DEFAULT_FIGURE_WIDTH_EMU),
            height_emu: height_emu.unwrap_or(DEFAULT_FIGURE_HEIGHT_EMU),
            media_bytes: None,
        }),
        IrNodeKind::Table { headers, rows, .. } => BlockNode::Table(TableIr {
            id: node.id.clone(),
            headers: headers
                .iter()
                .map(|h| TableCellIr {
                    inlines: vec![InlineNode::plain(h.clone())],
                })
                .collect(),
            rows: rows
                .iter()
                .map(|row| {
                    row.iter()
                        .map(|cell| TableCellIr {
                            inlines: vec![InlineNode::plain(cell.clone())],
                        })
                        .collect()
                })
                .collect(),
        }),
        IrNodeKind::Citation {
            keys,
            prenote,
            postnote,
            command,
        } => {
            let text = format_citation_inline(command, keys, prenote.as_deref(), postnote.as_deref());
            BlockNode::Paragraph {
                id: node.id.clone(),
                inlines: vec![InlineNode::plain(text)],
            }
        }
        IrNodeKind::RawTex(raw) => {
            let encoded = encode_raw_tex_marker(&node.id, raw);
            BlockNode::OpaqueBlock {
                id: node.id.clone(),
                raw_xml: format!("{RAW_TEX_TAG_PREFIX}{encoded}{RAW_TEX_TAG_SUFFIX}"),
            }
        }
    }
}

fn ir_node_to_inlines(node: &IrNode) -> Vec<InlineNode> {
    match &node.kind {
        IrNodeKind::TextRun { text, style } => vec![InlineNode::Text {
            text: text.clone(),
            bold: style.bold,
            italic: style.italic,
            code: style.monospace,
        }],
        IrNodeKind::MathInline { tex, .. } | IrNodeKind::MathBlock { tex, .. } => {
            let ast = latex_to_ast(tex);
            vec![InlineNode::MathInline {
                latex: tex.clone(),
                ast,
            }]
        }
        IrNodeKind::Citation {
            keys,
            prenote,
            postnote,
            command,
        } => vec![InlineNode::plain(format_citation_inline(
            command,
            keys,
            prenote.as_deref(),
            postnote.as_deref(),
        ))],
        IrNodeKind::RawTex(raw) => {
            let encoded = encode_raw_tex_marker(&node.id, raw);
            vec![InlineNode::plain(format!("[TEXSYNC_RAWTEX:{encoded}]"))]
        }
        IrNodeKind::Paragraph { children } => children
            .iter()
            .flat_map(ir_node_to_inlines)
            .collect(),
        IrNodeKind::Heading { title, .. } => vec![InlineNode::Text {
            text: title.clone(),
            bold: true,
            italic: false,
            code: false,
        }],
        IrNodeKind::Figure { path, .. } => vec![InlineNode::plain(format!("[Figure: {path}]"))],
        IrNodeKind::Table { headers, .. } => vec![InlineNode::plain(headers.join(" | "))],
        IrNodeKind::SlideFrame { title, .. } => {
            vec![InlineNode::plain(title.clone().unwrap_or_default())]
        }
    }
}

// ---------------------------------------------------------------------------
// DocumentIr / PresentationIr -> IrDocument (Decoding)
// ---------------------------------------------------------------------------

fn slide_to_ir_node(slide: SlideIr, sidecar: Option<&CanonicalSidecar>) -> IrNode {
    let mut children = Vec::with_capacity(slide.body_blocks.len() + slide.figures.len());
    for block in slide.body_blocks {
        children.push(block_to_ir_node(block, sidecar));
    }
    for fig in slide.figures {
        children.push(IrNode::new(
            fig.id,
            IrNodeKind::Figure {
                path: fig.target,
                options: None,
                caption: fig.caption.or_else(|| {
                    if fig.alt_text.is_empty() {
                        None
                    } else {
                        Some(fig.alt_text)
                    }
                }),
                label: None,
                width_emu: Some(fig.width_emu),
                height_emu: Some(fig.height_emu),
            },
        ));
    }
    let mut ir_bag = IrOoxmlBag::new();
    ir_bag.xml_fragments = slide.bag.raw_fragments;
    IrNode::new(
        slide.id,
        IrNodeKind::SlideFrame {
            title: if slide.title.is_empty() {
                None
            } else {
                Some(slide.title)
            },
            subtitle: slide.subtitle,
            options: None,
            children,
        },
    )
    .with_ooxml_bag(ir_bag)
}

fn block_to_ir_node(block: BlockNode, sidecar: Option<&CanonicalSidecar>) -> IrNode {
    match block {
        BlockNode::Heading { id, level, inlines } => {
            let title = inlines_to_plain_text(&inlines);
            IrNode::new(
                id,
                IrNodeKind::Heading {
                    level,
                    title,
                    numbered: true,
                    label: None,
                },
            )
        }
        BlockNode::Paragraph { id, inlines } => {
            // Check if this paragraph is a single preserved RawTex marker.
            if inlines.len() == 1
                && let InlineNode::Text { text, .. } = &inlines[0]
                && let Some((raw_id, raw)) = decode_raw_tex_marker(text, sidecar)
            {
                return IrNode::new(raw_id, IrNodeKind::RawTex(raw));
            }
            let mut children = Vec::with_capacity(inlines.len());
            for (idx, inline) in inlines.into_iter().enumerate() {
                let child_id = format!("{id}-in-{idx}");
                children.push(inline_to_ir_node(child_id, inline, sidecar));
            }
            IrNode::new(id, IrNodeKind::Paragraph { children })
        }
        BlockNode::DisplayMath { id, latex, ast } => {
            let resolved_ast = if ast.is_empty() && !latex.is_empty() {
                latex_to_ast(&latex)
            } else {
                ast
            };
            let omml_frag = ast_to_omml_fragment(&resolved_ast);
            let roundtripped_tex = omml_to_ast(&omml_frag)
                .map(|parsed| ast_to_latex(&parsed))
                .unwrap_or(latex);
            IrNode::new(
                id,
                IrNodeKind::MathBlock {
                    tex: roundtripped_tex,
                    numbered: false,
                    environment: None,
                    label: None,
                    omml: Some(omml_frag),
                },
            )
        }
        BlockNode::Table(tbl) => {
            let headers = tbl
                .headers
                .iter()
                .map(|c| inlines_to_plain_text(&c.inlines))
                .collect();
            let rows = tbl
                .rows
                .iter()
                .map(|r| r.iter().map(|c| inlines_to_plain_text(&c.inlines)).collect())
                .collect();
            IrNode::new(
                tbl.id,
                IrNodeKind::Table {
                    caption: None,
                    label: None,
                    column_spec: None,
                    headers,
                    rows,
                },
            )
        }
        BlockNode::Figure(fig) => IrNode::new(
            fig.id,
            IrNodeKind::Figure {
                path: fig.target,
                options: None,
                caption: fig.caption.or_else(|| {
                    if fig.alt_text.is_empty() {
                        None
                    } else {
                        Some(fig.alt_text)
                    }
                }),
                label: None,
                width_emu: Some(fig.width_emu),
                height_emu: Some(fig.height_emu),
            },
        ),
        BlockNode::OpaqueBlock { id, raw_xml } => {
            if let Some((raw_id, raw)) = decode_raw_tex_marker(&raw_xml, sidecar) {
                return IrNode::new(raw_id, IrNodeKind::RawTex(raw));
            }
            let mut bag = IrOoxmlBag::new();
            bag.push_xml(raw_xml.clone());
            IrNode::new(id, IrNodeKind::RawTex(RawTex::new(raw_xml))).with_ooxml_bag(bag)
        }
    }
}

fn inline_to_ir_node(
    id: String,
    inline: InlineNode,
    sidecar: Option<&CanonicalSidecar>,
) -> IrNode {
    match inline {
        InlineNode::Text {
            text,
            bold,
            italic,
            code,
        } => {
            if let Some((raw_id, raw)) = decode_raw_tex_marker(&text, sidecar) {
                return IrNode::new(raw_id, IrNodeKind::RawTex(raw));
            }
            IrNode::new(
                id,
                IrNodeKind::TextRun {
                    text,
                    style: TextStyle {
                        bold,
                        italic,
                        monospace: code,
                        ..TextStyle::default()
                    },
                },
            )
        }
        InlineNode::MathInline { latex, ast } => {
            let resolved_ast = if ast.is_empty() && !latex.is_empty() {
                latex_to_ast(&latex)
            } else {
                ast
            };
            let omml_frag = ast_to_omml_fragment(&resolved_ast);
            let canonical_tex = omml_to_ast(&omml_frag)
                .map(|parsed| ast_to_latex(&parsed))
                .unwrap_or(latex);
            IrNode::new(
                id,
                IrNodeKind::MathInline {
                    tex: canonical_tex,
                    omml: Some(omml_frag),
                },
            )
        }
        InlineNode::Hyperlink { text, target } => {
            let mut bag = IrOoxmlBag::new();
            bag.insert_property("hyperlink_target", target);
            IrNode::new(
                id,
                IrNodeKind::TextRun {
                    text,
                    style: TextStyle {
                        underline: true,
                        ..TextStyle::default()
                    },
                },
            )
            .with_ooxml_bag(bag)
        }
        InlineNode::OpaqueXml(raw_xml) => {
            let mut bag = IrOoxmlBag::new();
            bag.push_xml(raw_xml.clone());
            IrNode::new(id, IrNodeKind::RawTex(RawTex::new(raw_xml))).with_ooxml_bag(bag)
        }
    }
}

fn inlines_to_plain_text(inlines: &[InlineNode]) -> String {
    let mut out = String::new();
    for item in inlines {
        match item {
            InlineNode::Text { text, .. } | InlineNode::Hyperlink { text, .. } => {
                out.push_str(text);
            }
            InlineNode::MathInline { latex, .. } => {
                out.push('$');
                out.push_str(latex);
                out.push('$');
            }
            InlineNode::OpaqueXml(raw) => out.push_str(raw),
        }
    }
    out
}

fn format_citation_inline(
    command: &str,
    keys: &[String],
    prenote: Option<&str>,
    postnote: Option<&str>,
) -> String {
    let mut out = String::from("\\");
    out.push_str(if command.is_empty() { "cite" } else { command });
    if let Some(pre) = prenote {
        out.push('[');
        out.push_str(pre);
        out.push(']');
    }
    if let Some(post) = postnote {
        out.push('[');
        out.push_str(post);
        out.push(']');
    }
    out.push('{');
    out.push_str(&keys.join(","));
    out.push('}');
    out
}

fn sanitize_rel_target(raw: &str) -> String {
    let cleaned = raw.replace('\\', "/");
    let parts: Vec<&str> = cleaned
        .split('/')
        .filter(|seg| !seg.is_empty() && *seg != "." && *seg != "..")
        .collect();
    if parts.is_empty() {
        "media/asset.bin".to_owned()
    } else if parts[0] == "media" {
        parts.join("/")
    } else {
        format!("media/{}", parts.join("_"))
    }
}

fn sanitize_id_token(id: &str) -> String {
    let filtered: String = id
        .chars()
        .filter(|c| c.is_ascii_alphanumeric() || *c == '_' || *c == '-')
        .collect();
    if filtered.is_empty() {
        "node".to_owned()
    } else {
        filtered
    }
}

fn encode_raw_tex_marker(node_id: &str, raw: &RawTex) -> String {
    let id_esc = xml_escape(node_id);
    let src_esc = xml_escape(&raw.source);
    format!("{id_esc}|{src_esc}")
}

fn decode_raw_tex_marker(
    text: &str,
    sidecar: Option<&CanonicalSidecar>,
) -> Option<(String, RawTex)> {
    let start_marker = "[TEXSYNC_RAWTEX:";
    let idx = text.find(start_marker)?;
    let rest = &text[idx + start_marker.len()..];
    let end = rest.rfind(']')?;
    let payload = &rest[..end];
    let sep = payload.find('|')?;
    let node_id = xml_unescape(&payload[..sep]);
    let source = xml_unescape(&payload[sep + 1..]);

    if let Some(meta) = sidecar
        && let Some(exact) = meta.node_raw_tex.get(&node_id)
    {
        return Some((node_id, exact.clone()));
    }
    Some((node_id, RawTex::new(source)))
}

// ---------------------------------------------------------------------------
// Canonical Manifest & Lossless Sidecar JSON Serialization / Parsing (Pure std)
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Default)]
struct CanonicalSidecar {
    title: Option<String>,
    author: Option<String>,
    date: Option<String>,
    class_options: Vec<String>,
    preamble: Vec<RawTex>,
    ooxml_bag: IrOoxmlBag,
    node_raw_tex: BTreeMap<String, RawTex>,
    node_spans: BTreeMap<String, SpanAnchor>,
}

fn collect_node_sidecar(
    nodes: &[IrNode],
    raw_map: &mut BTreeMap<String, RawTex>,
    span_map: &mut BTreeMap<String, SpanAnchor>,
) {
    for node in nodes {
        if let Some(span) = node.span {
            span_map.insert(node.id.clone(), span);
        }
        if let IrNodeKind::RawTex(raw) = &node.kind {
            raw_map.insert(node.id.clone(), raw.clone());
        }
        match &node.kind {
            IrNodeKind::SlideFrame { children, .. } | IrNodeKind::Paragraph { children } => {
                collect_node_sidecar(children, raw_map, span_map);
            }
            _ => {}
        }
    }
}

fn restore_node_metadata(
    nodes: &mut [IrNode],
    raw_map: &BTreeMap<String, RawTex>,
    span_map: &BTreeMap<String, SpanAnchor>,
) {
    for node in nodes {
        if let Some(&span) = span_map.get(&node.id) {
            node.span = Some(span);
        }
        if let IrNodeKind::RawTex(existing) = &mut node.kind
            && let Some(exact) = raw_map.get(&node.id)
        {
            *existing = exact.clone();
        }
        match &mut node.kind {
            IrNodeKind::SlideFrame { children, .. } | IrNodeKind::Paragraph { children } => {
                restore_node_metadata(children, raw_map, span_map);
            }
            _ => {}
        }
    }
}

fn serialize_canonical_sidecar(doc: &IrDocument) -> String {
    let mut raw_map = BTreeMap::new();
    let mut span_map = BTreeMap::new();
    collect_node_sidecar(&doc.nodes, &mut raw_map, &mut span_map);

    let mut out = String::from("{");
    if let Some(ref t) = doc.title {
        out.push_str(&format!("\"title\":\"{}\",", escape_json_str(t)));
    }
    if let Some(ref a) = doc.author {
        out.push_str(&format!("\"author\":\"{}\",", escape_json_str(a)));
    }
    if let Some(ref d) = doc.date {
        out.push_str(&format!("\"date\":\"{}\",", escape_json_str(d)));
    }

    out.push_str("\"class_options\":[");
    for (i, opt) in doc.class_options.iter().enumerate() {
        if i > 0 {
            out.push(',');
        }
        out.push('"');
        out.push_str(&escape_json_str(opt));
        out.push('"');
    }
    out.push_str("],\"preamble\":[");
    for (i, raw) in doc.preamble.iter().enumerate() {
        if i > 0 {
            out.push(',');
        }
        out.push('"');
        out.push_str(&escape_json_str(&raw.source));
        out.push('"');
    }
    out.push_str("],\"ooxml_bag\":{");
    if let Some(ref uri) = doc.ooxml_bag.part_uri {
        out.push_str(&format!("\"part_uri\":\"{}\",", escape_json_str(uri)));
    }
    out.push_str("\"properties\":{");
    for (i, (k, v)) in doc.ooxml_bag.properties.iter().enumerate() {
        if i > 0 {
            out.push(',');
        }
        out.push_str(&format!(
            "\"{}\":\"{}\"",
            escape_json_str(k),
            escape_json_str(v)
        ));
    }
    out.push_str("},\"relationships\":{");
    for (i, (k, v)) in doc.ooxml_bag.relationships.iter().enumerate() {
        if i > 0 {
            out.push(',');
        }
        out.push_str(&format!(
            "\"{}\":\"{}\"",
            escape_json_str(k),
            escape_json_str(v)
        ));
    }
    out.push_str("}},\"raw_tex\":{");
    for (i, (id, raw)) in raw_map.iter().enumerate() {
        if i > 0 {
            out.push(',');
        }
        out.push_str(&format!(
            "\"{}\":{{\"source\":\"{}\"",
            escape_json_str(id),
            escape_json_str(&raw.source)
        ));
        if let Some(ref m) = raw.macro_or_env {
            out.push_str(&format!(",\"macro_or_env\":\"{}\"", escape_json_str(m)));
        }
        if let Some(ref n) = raw.note {
            out.push_str(&format!(",\"note\":\"{}\"", escape_json_str(n)));
        }
        out.push('}');
    }
    out.push_str("}}");
    out
}

fn parse_canonical_manifest_json(raw: &str) -> Result<IrManifest, OoxmlError> {
    let val = parse_json_value(raw)?;
    let obj = val
        .as_object()
        .ok_or_else(|| OoxmlError::InvalidManifest("manifest root must be object".to_owned()))?;

    let schema_version = obj
        .get("schema_version")
        .and_then(SimpleJson::as_u64)
        .unwrap_or(u64::from(IR_SCHEMA_VERSION)) as u32;
    let document_id = obj
        .get("document_id")
        .and_then(SimpleJson::as_str)
        .ok_or_else(|| OoxmlError::InvalidManifest("missing document_id".to_owned()))?
        .to_owned();
    let revision = obj
        .get("revision")
        .and_then(SimpleJson::as_u64)
        .unwrap_or(0);
    let source_hash = obj
        .get("source_hash")
        .and_then(SimpleJson::as_str)
        .unwrap_or_default()
        .to_owned();
    let mode_str = obj
        .get("mode")
        .and_then(SimpleJson::as_str)
        .unwrap_or("article");
    let mode = DocumentMode::from_latex_class(mode_str).unwrap_or(DocumentMode::Article);

    let mut node_fingerprints = BTreeMap::new();
    if let Some(fp_obj) = obj.get("node_fingerprints").and_then(SimpleJson::as_object) {
        for (k, v) in fp_obj {
            if let Some(s) = v.as_str() {
                node_fingerprints.insert(k.clone(), s.to_owned());
            }
        }
    }

    let mut automerge_heads = Vec::new();
    if let Some(heads) = obj.get("automerge_heads").and_then(SimpleJson::as_array) {
        for item in heads {
            if let Some(s) = item.as_str() {
                automerge_heads.push(s.to_owned());
            }
        }
    }

    Ok(IrManifest {
        schema_version,
        document_id,
        revision,
        source_hash,
        mode,
        node_fingerprints,
        automerge_heads,
    })
}

fn parse_canonical_sidecar(raw: &str) -> Result<CanonicalSidecar, OoxmlError> {
    let val = parse_json_value(raw)?;
    let obj = val
        .as_object()
        .ok_or_else(|| OoxmlError::InvalidManifest("sidecar root must be object".to_owned()))?;

    let mut sidecar = CanonicalSidecar {
        title: obj.get("title").and_then(SimpleJson::as_str).map(ToOwned::to_owned),
        author: obj.get("author").and_then(SimpleJson::as_str).map(ToOwned::to_owned),
        date: obj.get("date").and_then(SimpleJson::as_str).map(ToOwned::to_owned),
        ..CanonicalSidecar::default()
    };

    if let Some(arr) = obj.get("class_options").and_then(SimpleJson::as_array) {
        for item in arr {
            if let Some(s) = item.as_str() {
                sidecar.class_options.push(s.to_owned());
            }
        }
    }
    if let Some(arr) = obj.get("preamble").and_then(SimpleJson::as_array) {
        for item in arr {
            if let Some(s) = item.as_str() {
                sidecar.preamble.push(RawTex::new(s));
            }
        }
    }
    if let Some(bag_obj) = obj.get("ooxml_bag").and_then(SimpleJson::as_object) {
        sidecar.ooxml_bag.part_uri = bag_obj
            .get("part_uri")
            .and_then(SimpleJson::as_str)
            .map(ToOwned::to_owned);
        if let Some(props) = bag_obj.get("properties").and_then(SimpleJson::as_object) {
            for (k, v) in props {
                if let Some(s) = v.as_str() {
                    sidecar.ooxml_bag.insert_property(k.clone(), s.to_owned());
                }
            }
        }
        if let Some(rels) = bag_obj.get("relationships").and_then(SimpleJson::as_object) {
            for (k, v) in rels {
                if let Some(s) = v.as_str() {
                    sidecar.ooxml_bag.insert_relationship(k.clone(), s.to_owned());
                }
            }
        }
    }
    if let Some(raw_obj) = obj.get("raw_tex").and_then(SimpleJson::as_object) {
        for (id, entry) in raw_obj {
            if let Some(eobj) = entry.as_object()
                && let Some(src) = eobj.get("source").and_then(SimpleJson::as_str)
            {
                let mut raw_tex = RawTex::new(src);
                raw_tex.macro_or_env = eobj
                    .get("macro_or_env")
                    .and_then(SimpleJson::as_str)
                    .map(ToOwned::to_owned);
                raw_tex.note = eobj
                    .get("note")
                    .and_then(SimpleJson::as_str)
                    .map(ToOwned::to_owned);
                sidecar.node_raw_tex.insert(id.clone(), raw_tex);
            }
        }
    }

    Ok(sidecar)
}

fn escape_json_str(input: &str) -> String {
    let mut out = String::with_capacity(input.len() + 8);
    for ch in input.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => out.push_str(&format!("\\u{:04x}", c as u32)),
            c => out.push(c),
        }
    }
    out
}

#[derive(Debug, Clone)]
enum SimpleJson {
    Null,
    Bool(bool),
    Number(u64),
    Str(String),
    Array(Vec<SimpleJson>),
    Object(BTreeMap<String, SimpleJson>),
}

impl SimpleJson {
    fn as_str(&self) -> Option<&str> {
        match self {
            Self::Str(s) => Some(s.as_str()),
            _ => None,
        }
    }

    fn as_u64(&self) -> Option<u64> {
        match self {
            Self::Number(n) => Some(*n),
            _ => None,
        }
    }

    fn as_array(&self) -> Option<&[SimpleJson]> {
        match self {
            Self::Array(a) => Some(a.as_slice()),
            _ => None,
        }
    }

    fn as_object(&self) -> Option<&BTreeMap<String, SimpleJson>> {
        match self {
            Self::Object(o) => Some(o),
            _ => None,
        }
    }
}

struct SafeJsonReader<'a> {
    src: &'a str,
    pos: usize,
    depth: usize,
}

const MAX_JSON_DEPTH: usize = 64;

fn parse_json_value(src: &str) -> Result<SimpleJson, OoxmlError> {
    let mut reader = SafeJsonReader {
        src,
        pos: 0,
        depth: 0,
    };
    reader.parse_value()
}

impl SafeJsonReader<'_> {
    fn skip_ws(&mut self) {
        while let Some(ch) = self.peek_char() {
            if ch.is_ascii_whitespace() {
                self.pos += ch.len_utf8();
            } else {
                break;
            }
        }
    }

    fn peek_char(&self) -> Option<char> {
        self.src.get(self.pos..)?.chars().next()
    }

    fn next_char(&mut self) -> Option<char> {
        let ch = self.peek_char()?;
        self.pos += ch.len_utf8();
        Some(ch)
    }

    fn parse_value(&mut self) -> Result<SimpleJson, OoxmlError> {
        if self.depth >= MAX_JSON_DEPTH {
            return Err(OoxmlError::InvalidManifest(
                "JSON nesting depth exceeded".to_owned(),
            ));
        }
        self.skip_ws();
        match self.peek_char() {
            Some('{') => self.parse_object(),
            Some('[') => self.parse_array(),
            Some('"') => self.parse_string().map(SimpleJson::Str),
            Some('0'..='9') => self.parse_number(),
            Some('t') => self.parse_literal("true", SimpleJson::Bool(true)),
            Some('f') => self.parse_literal("false", SimpleJson::Bool(false)),
            Some('n') => self.parse_literal("null", SimpleJson::Null),
            _ => Err(OoxmlError::InvalidManifest(format!(
                "unexpected JSON token at byte {}",
                self.pos
            ))),
        }
    }

    fn parse_literal(&mut self, expected: &str, val: SimpleJson) -> Result<SimpleJson, OoxmlError> {
        if self.src.get(self.pos..).is_some_and(|s| s.starts_with(expected)) {
            self.pos += expected.len();
            Ok(val)
        } else {
            Err(OoxmlError::InvalidManifest(format!(
                "expected `{expected}` at byte {}",
                self.pos
            )))
        }
    }

    fn parse_number(&mut self) -> Result<SimpleJson, OoxmlError> {
        let start = self.pos;
        while let Some(ch) = self.peek_char() {
            if ch.is_ascii_digit() {
                self.pos += 1;
            } else {
                break;
            }
        }
        let slice = self
            .src
            .get(start..self.pos)
            .ok_or_else(|| OoxmlError::InvalidManifest("invalid number slice".to_owned()))?;
        let n = slice
            .parse::<u64>()
            .map_err(|_| OoxmlError::InvalidManifest(format!("invalid integer `{slice}`")))?;
        Ok(SimpleJson::Number(n))
    }

    fn parse_string(&mut self) -> Result<String, OoxmlError> {
        if self.next_char() != Some('"') {
            return Err(OoxmlError::InvalidManifest("expected `\"`".to_owned()));
        }
        let mut out = String::new();
        while let Some(ch) = self.next_char() {
            match ch {
                '"' => return Ok(out),
                '\\' => {
                    let esc = self.next_char().ok_or_else(|| {
                        OoxmlError::InvalidManifest("unterminated escape".to_owned())
                    })?;
                    match esc {
                        '"' => out.push('"'),
                        '\\' => out.push('\\'),
                        '/' => out.push('/'),
                        'n' => out.push('\n'),
                        'r' => out.push('\r'),
                        't' => out.push('\t'),
                        'b' => out.push('\u{0008}'),
                        'f' => out.push('\u{000C}'),
                        'u' => {
                            let hex = self.src.get(self.pos..self.pos + 4).ok_or_else(|| {
                                OoxmlError::InvalidManifest("truncated \\uXXXX escape".to_owned())
                            })?;
                            let code = u32::from_str_radix(hex, 16).map_err(|_| {
                                OoxmlError::InvalidManifest("invalid \\uXXXX hex".to_owned())
                            })?;
                            self.pos += 4;
                            if let Some(decoded) = char::from_u32(code) {
                                out.push(decoded);
                            }
                        }
                        other => out.push(other),
                    }
                }
                other => out.push(other),
            }
        }
        Err(OoxmlError::InvalidManifest("unterminated JSON string".to_owned()))
    }

    fn parse_array(&mut self) -> Result<SimpleJson, OoxmlError> {
        let _ = self.next_char(); // '['
        self.depth += 1;
        let mut items = Vec::new();
        self.skip_ws();
        if self.peek_char() == Some(']') {
            let _ = self.next_char();
            self.depth -= 1;
            return Ok(SimpleJson::Array(items));
        }
        loop {
            items.push(self.parse_value()?);
            self.skip_ws();
            match self.next_char() {
                Some(',') => continue,
                Some(']') => break,
                _ => {
                    return Err(OoxmlError::InvalidManifest(
                        "expected `,` or `]` in JSON array".to_owned(),
                    ));
                }
            }
        }
        self.depth -= 1;
        Ok(SimpleJson::Array(items))
    }

    fn parse_object(&mut self) -> Result<SimpleJson, OoxmlError> {
        let _ = self.next_char(); // '{'
        self.depth += 1;
        let mut map = BTreeMap::new();
        self.skip_ws();
        if self.peek_char() == Some('}') {
            let _ = self.next_char();
            self.depth -= 1;
            return Ok(SimpleJson::Object(map));
        }
        loop {
            self.skip_ws();
            let key = self.parse_string()?;
            self.skip_ws();
            if self.next_char() != Some(':') {
                return Err(OoxmlError::InvalidManifest("expected `:` in object".to_owned()));
            }
            let val = self.parse_value()?;
            map.insert(key, val);
            self.skip_ws();
            match self.next_char() {
                Some(',') => continue,
                Some('}') => break,
                _ => {
                    return Err(OoxmlError::InvalidManifest(
                        "expected `,` or `}` in JSON object".to_owned(),
                    ));
                }
            }
        }
        self.depth -= 1;
        Ok(SimpleJson::Object(map))
    }
}

#[cfg(test)]
mod tests {
    use texsync_ir::schema::{
        DocumentMode, IrDocument, IrNode, IrNodeKind, OoxmlBag as IrOoxmlBag, RawTex, TextStyle,
    };

    use super::*;

    #[test]
    fn docx_round_trip_preserves_manifest_ooxml_bag_math_and_raw_tex() {
        let mut doc = IrDocument::new("paper-p02", DocumentMode::Article);
        doc.title = Some("Lossless Adapter Paper".to_owned());
        doc.author = Some("TeXSync Team".to_owned());
        doc.preamble.push(RawTex::new(r"\usepackage{amsmath}"));
        doc.ooxml_bag.part_uri = Some("/word/document.xml".to_owned());
        doc.ooxml_bag.insert_property("w:theme", "AcademicBlue");
        doc.ooxml_bag.insert_relationship("rId9", "styles.xml");

        doc.push_node(IrNode::new(
            "h1",
            IrNodeKind::Heading {
                level: 1,
                title: "Resultados".to_owned(),
                numbered: true,
                label: None,
            },
        ));
        doc.push_node(IrNode::new(
            "m1",
            IrNodeKind::MathBlock {
                tex: r"\frac{a + b}{2}".to_owned(),
                numbered: true,
                environment: Some("equation".to_owned()),
                label: None,
                omml: None,
            },
        ));
        doc.push_node(IrNode::new(
            "raw1",
            IrNodeKind::RawTex(
                RawTex::new(r"\begin{tikzpicture}\draw (0,0) circle (1);\end{tikzpicture}")
                    .with_macro_or_env("tikzpicture"),
            ),
        ));

        let adapter = CanonicalOoxmlAdapter::new();
        let pkg = adapter.encode(&doc).expect("DOCX encode must succeed");

        // Verify canonical manifest in customXml/texsync-ir.json
        let manifest_json = pkg
            .get_part_str(MANIFEST_PART_PATH)
            .expect("customXml/texsync-ir.json must exist");
        assert!(manifest_json.contains("\"schema_version\":4"));
        assert!(manifest_json.contains("\"document_id\":\"paper-p02\""));

        let decoded = adapter.decode(&pkg).expect("DOCX decode must succeed");
        assert_eq!(decoded.id, "paper-p02");
        assert_eq!(decoded.mode, DocumentMode::Article);
        assert_eq!(decoded.title.as_deref(), Some("Lossless Adapter Paper"));
        assert_eq!(
            decoded.ooxml_bag.properties.get("w:theme").map(String::as_str),
            Some("AcademicBlue")
        );
        assert_eq!(decoded.preamble.len(), 1);

        let has_raw = decoded.nodes.iter().any(|n| {
            matches!(
                &n.kind,
                IrNodeKind::RawTex(raw)
                    if raw.source == r"\begin{tikzpicture}\draw (0,0) circle (1);\end{tikzpicture}"
                        && raw.macro_or_env.as_deref() == Some("tikzpicture")
            )
        });
        assert!(has_raw, "RawTex must survive DOCX round-trip verbatim");

        let has_math = decoded.nodes.iter().any(|n| {
            matches!(&n.kind, IrNodeKind::MathBlock { omml: Some(o), .. } if o.contains("<m:f>"))
        });
        assert!(has_math, "MathBlock must delegate to texsync-math OMML");
    }

    #[test]
    fn pptx_round_trip_preserves_beamer_slides_and_escapes_part_name() {
        let mut doc = IrDocument::new("deck-p02", DocumentMode::Beamer16x9);
        doc.title = Some("Beamer 16:9 Deck".to_owned());
        doc.push_node(IrNode::new(
            "slide-1",
            IrNodeKind::SlideFrame {
                title: Some("Slide Uno".to_owned()),
                subtitle: Some("Subtitulo".to_owned()),
                options: None,
                children: vec![IrNode::new(
                    "p1",
                    IrNodeKind::Paragraph {
                        children: vec![IrNode::new(
                            "t1",
                            IrNodeKind::TextRun {
                                text: "Contenido Beamer".to_owned(),
                                style: TextStyle::default(),
                            },
                        )],
                    },
                )],
            },
        ));

        let adapter = CanonicalOoxmlAdapter::new();
        let pkg = adapter.encode(&doc).expect("PPTX encode must succeed");
        assert!(pkg.get_part("ppt/presentation.xml").is_some());

        // Verify PartName escaping when a part path contains XML special characters.
        let mut special_pkg = pkg.clone();
        special_pkg.insert_part(
            "ppt/slides/slide99&\"test\".xml".to_owned(),
            b"<p:sld/>".to_vec(),
        );
        let ct_xml = build_escaped_content_types(&special_pkg, OoxmlFormat::Pptx);
        assert!(ct_xml.contains("PartName=\"/ppt/slides/slide99&amp;&quot;test&quot;.xml\""));

        let decoded = adapter.decode(&pkg).expect("PPTX decode must succeed");
        assert_eq!(decoded.mode, DocumentMode::Beamer16x9);
        assert_eq!(decoded.nodes.len(), 1);
        assert!(matches!(
            &decoded.nodes[0].kind,
            IrNodeKind::SlideFrame { title: Some(t), .. } if t == "Slide Uno"
        ));
    }

    #[test]
    fn rejects_zip_slip_and_resource_limit_violations() {
        let adapter = CanonicalOoxmlAdapter::new();
        let mut bad_pkg = OoxmlPackage::new();
        bad_pkg.insert_part("../etc/passwd".to_owned(), b"root:x:0:0".to_vec());
        bad_pkg.insert_part("word/document.xml".to_owned(), b"<w:document/>".to_vec());

        let err = adapter
            .decode(&bad_pkg)
            .expect_err("Zip Slip path must be rejected");
        assert!(matches!(err, OoxmlError::InvalidZip(_)));

        let mut tight_limits = ResourceLimits::default();
        tight_limits.max_zip_entries = 1;
        let strict_adapter = CanonicalOoxmlAdapter::with_limits(tight_limits);
        let mut two_parts = OoxmlPackage::new();
        two_parts.insert_part("word/document.xml".to_owned(), b"<w:document/>".to_vec());
        two_parts.insert_part("word/styles.xml".to_owned(), b"<w:styles/>".to_vec());

        let limit_err = strict_adapter
            .validate_package(&two_parts)
            .expect_err("entry count over max_zip_entries must fail");
        assert!(matches!(limit_err, OoxmlError::InvalidZip(_)));
    }
}
