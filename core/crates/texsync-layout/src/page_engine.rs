// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Page layout engine, IR document model, and `harfrust` / `read-fonts` shaping adapter.

use crate::display_list::{
    ColorRgba, DisplayList, DisplayPage, DrawCommand, NodeId, PageGeometry, PositionedGlyph, RectF,
};

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

#[cfg(feature = "harfrust-shaping")]
use read_fonts::TableProvider;

/// Byte span in the originating LaTeX or OOXML source document.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct SourceSpan {
    pub start: usize,
    pub end: usize,
}

/// Inline text formatting attributes.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct TextStyle {
    pub font_family: String,
    pub font_size_pt: f32,
    pub bold: bool,
    pub italic: bool,
    pub color: ColorRgba,
}

impl Default for TextStyle {
    fn default() -> Self {
        Self {
            font_family: "Helvetica".to_owned(),
            font_size_pt: 11.0,
            bold: false,
            italic: false,
            color: ColorRgba::BLACK,
        }
    }
}

/// Anchoring behavior for figures inside pages or slides.
#[derive(Debug, Clone, Copy, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum FigureAnchor {
    /// Flows inline with surrounding paragraphs.
    Inline,
    /// Floats to the top of the current or next page.
    TopOfPage,
    /// Pinned at explicit `(x_pt, y_pt)` page coordinates.
    Floating { x_pt: f32, y_pt: f32 },
}

/// Semantic content carried by an [`IrNode`].
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum IrNodeKind {
    Heading {
        level: u8,
        text: String,
    },
    Paragraph {
        text: String,
        style: TextStyle,
    },
    MathBlock {
        latex: String,
        display_mode: bool,
    },
    Figure {
        asset_uri: String,
        caption: String,
        width_pt: f32,
        height_pt: f32,
        anchor: FigureAnchor,
    },
    SvgGraphic {
        svg_markup: String,
        width_pt: f32,
        height_pt: f32,
    },
    HorizontalRule,
    SlideBreak,
    Citation {
        key: String,
        formatted: String,
    },
    Table {
        headers: Vec<String>,
        rows: Vec<Vec<String>>,
    },
}

/// A single node in the TeXSync Intermediate Representation.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct IrNode {
    pub id: NodeId,
    pub kind: IrNodeKind,
    pub span: SourceSpan,
}

/// Document root consumed by [`PageLayoutEngine`] and mutated by `texsync-sync`.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct IrDocument {
    pub title: String,
    pub geometry: PageGeometry,
    pub nodes: Vec<IrNode>,
    pub revision: u64,
    next_node_id: u64,
}

impl IrDocument {
    #[must_use]
    pub fn new(title: impl Into<String>, geometry: PageGeometry) -> Self {
        Self {
            title: title.into(),
            geometry,
            nodes: Vec::new(),
            revision: 1,
            next_node_id: 1,
        }
    }

    /// Allocates the next unique [`NodeId`].
    pub fn allocate_node_id(&mut self) -> NodeId {
        let id = NodeId(self.next_node_id);
        self.next_node_id += 1;
        id
    }

    /// Appends a node with an auto-allocated [`NodeId`] and returns that ID.
    pub fn push_node(&mut self, kind: IrNodeKind) -> NodeId {
        let id = self.allocate_node_id();
        self.nodes.push(IrNode {
            id,
            kind,
            span: SourceSpan::default(),
        });
        id
    }

    /// Looks up a node by its [`NodeId`].
    #[must_use]
    pub fn get_node(&self, id: NodeId) -> Option<&IrNode> {
        self.nodes.iter().find(|n| n.id == id)
    }

    /// Looks up a mutable node by its [`NodeId`].
    #[must_use]
    pub fn get_node_mut(&mut self, id: NodeId) -> Option<&mut IrNode> {
        self.nodes.iter_mut().find(|n| n.id == id)
    }
}

/// Output of shaping a single line of text.
#[derive(Debug, Clone, PartialEq)]
pub struct ShapedRun {
    pub glyphs: Vec<PositionedGlyph>,
    pub width_pt: f32,
    pub ascent_pt: f32,
    pub descent_pt: f32,
}

/// Abstraction over text shaping backends (`harfrust` + `read-fonts` or pure-Rust fallback).
pub trait TextShaper {
    fn shape_line(&self, text: &str, font_family: &str, font_size_pt: f32, bold: bool)
        -> ShapedRun;
}

/// Deterministic pure-Rust proportional metrics shaper for offline execution.
#[derive(Debug, Clone, Copy, Default)]
pub struct FallbackMetricsShaper;

impl FallbackMetricsShaper {
    fn char_advance_ratio(ch: char) -> f32 {
        match ch {
            ' ' => 0.28,
            'i' | 'l' | 'I' | '!' | '.' | ',' | ':' | ';' | '|' | '\'' => 0.28,
            'f' | 'j' | 'r' | 't' | '(' | ')' | '[' | ']' => 0.34,
            'm' | 'w' | 'M' | 'W' => 0.78,
            'A'..='Z' => 0.64,
            '0'..='9' => 0.56,
            _ => 0.52,
        }
    }
}

impl TextShaper for FallbackMetricsShaper {
    fn shape_line(
        &self,
        text: &str,
        _font_family: &str,
        font_size_pt: f32,
        bold: bool,
    ) -> ShapedRun {
        let bold_factor = if bold { 1.06 } else { 1.0 };
        let mut glyphs = Vec::with_capacity(text.len());
        let mut total_width = 0.0_f32;

        for (byte_idx, ch) in text.char_indices() {
            let advance = Self::char_advance_ratio(ch) * font_size_pt * bold_factor;
            glyphs.push(PositionedGlyph {
                glyph_id: u32::from(ch),
                cluster: byte_idx as u32,
                x_advance: advance,
                y_advance: 0.0,
                x_offset: 0.0,
                y_offset: 0.0,
            });
            total_width += advance;
        }

        ShapedRun {
            glyphs,
            width_pt: total_width,
            ascent_pt: font_size_pt * 0.82,
            descent_pt: font_size_pt * 0.22,
        }
    }
}

/// Adapter connecting `harfrust` and `read-fonts` to [`TextShaper`].
///
/// When compiled without the `harfrust-shaping` feature (e.g., in offline environments),
/// or when no TrueType/OpenType font bytes are supplied, this adapter seamlessly delegates
/// to [`FallbackMetricsShaper`].
#[derive(Debug, Clone, Default)]
pub struct HarfRustShaperAdapter {
    font_bytes: Option<Vec<u8>>,
    font_index: u32,
    fallback: FallbackMetricsShaper,
}

impl HarfRustShaperAdapter {
    #[must_use]
    pub fn new() -> Self {
        Self::default()
    }

    #[must_use]
    pub fn from_font_bytes(font_bytes: Vec<u8>, font_index: u32) -> Self {
        Self {
            font_bytes: Some(font_bytes),
            font_index,
            fallback: FallbackMetricsShaper,
        }
    }

    /// Returns `true` when native `harfrust` + `read-fonts` shaping is compiled in.
    #[must_use]
    pub const fn is_native_harfrust_enabled() -> bool {
        cfg!(feature = "harfrust-shaping")
    }

    #[must_use]
    pub fn has_loaded_font(&self) -> bool {
        self.font_bytes.as_ref().is_some_and(|b| !b.is_empty())
    }

    #[must_use]
    pub const fn font_index(&self) -> u32 {
        self.font_index
    }
}

impl TextShaper for HarfRustShaperAdapter {
    fn shape_line(
        &self,
        text: &str,
        font_family: &str,
        font_size_pt: f32,
        bold: bool,
    ) -> ShapedRun {
        #[cfg(feature = "harfrust-shaping")]
        if let Some(bytes) = &self.font_bytes {
            if let Ok(font_ref) = read_fonts::FontRef::from_index(bytes, self.font_index) {
                let shaper_data = harfrust::ShaperData::new(&font_ref);
                let shaper = shaper_data
                    .shaper(&font_ref)
                    .build();
                let mut buffer = harfrust::UnicodeBuffer::new();
                buffer.push_str(text);
                let glyph_buffer = shaper.shape(buffer, &[]);
                let upem = f32::from(font_ref.head().map(|h| h.units_per_em()).unwrap_or(1000));
                let scale = font_size_pt / upem.max(1.0);
                let infos = glyph_buffer.glyph_infos();
                let positions = glyph_buffer.glyph_positions();
                let mut glyphs = Vec::with_capacity(infos.len());
                let mut total_width = 0.0_f32;
                for (info, pos) in infos.iter().zip(positions.iter()) {
                    let x_adv = pos.x_advance as f32 * scale;
                    glyphs.push(PositionedGlyph {
                        glyph_id: info.glyph_id,
                        cluster: info.cluster,
                        x_advance: x_adv,
                        y_advance: pos.y_advance as f32 * scale,
                        x_offset: pos.x_offset as f32 * scale,
                        y_offset: pos.y_offset as f32 * scale,
                    });
                    total_width += x_adv;
                }
                return ShapedRun {
                    glyphs,
                    width_pt: total_width,
                    ascent_pt: font_size_pt * 0.82,
                    descent_pt: font_size_pt * 0.22,
                };
            }
        }

        self.fallback.shape_line(text, font_family, font_size_pt, bold)
    }
}

/// Configurable typography and spacing knobs for [`PageLayoutEngine`].
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct LayoutConfig {
    pub line_height_multiplier: f32,
    pub paragraph_spacing_pt: f32,
    pub heading_spacing_before_pt: f32,
    pub heading_spacing_after_pt: f32,
    pub show_page_numbers: bool,
}

impl Default for LayoutConfig {
    fn default() -> Self {
        Self {
            line_height_multiplier: 1.35,
            paragraph_spacing_pt: 8.0,
            heading_spacing_before_pt: 12.0,
            heading_spacing_after_pt: 6.0,
            show_page_numbers: true,
        }
    }
}

/// Converts an [`IrDocument`] into a paginated [`DisplayList`].
#[derive(Debug, Clone)]
pub struct PageLayoutEngine<S: TextShaper = HarfRustShaperAdapter> {
    pub shaper: S,
    pub config: LayoutConfig,
}

impl Default for PageLayoutEngine<HarfRustShaperAdapter> {
    fn default() -> Self {
        Self {
            shaper: HarfRustShaperAdapter::new(),
            config: LayoutConfig::default(),
        }
    }
}

impl<S: TextShaper> PageLayoutEngine<S> {
    #[must_use]
    pub fn with_shaper(shaper: S, config: LayoutConfig) -> Self {
        Self { shaper, config }
    }

    /// Runs full document layout and returns the resulting [`DisplayList`].
    #[must_use]
    pub fn layout(&self, doc: &IrDocument) -> DisplayList {
        let mut list = DisplayList::new(&doc.title, doc.revision);
        let geom = doc.geometry;
        let content = geom.content_rect();

        let mut current_page = DisplayPage::new(0, geom);
        let mut cursor_y = content.y;

        let flush_and_new_page =
            |list: &mut DisplayList, page: &mut DisplayPage, cursor_y: &mut f32| {
                let next_index = list.pages.len() + 1;
                let completed = std::mem::replace(page, DisplayPage::new(next_index, geom));
                list.pages.push(completed);
                *cursor_y = content.y;
            };

        for node in &doc.nodes {
            match &node.kind {
                IrNodeKind::SlideBreak => {
                    flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                }
                IrNodeKind::Heading { level, text } => {
                    let font_size = match level {
                        1 => if geom.is_slide() { 26.0 } else { 20.0 },
                        2 => if geom.is_slide() { 20.0 } else { 15.0 },
                        _ => 13.0,
                    };
                    let line_height = font_size * self.config.line_height_multiplier;
                    let wrapped = self.wrap_text(text, "Helvetica", font_size, true, content.width);
                    let block_height = wrapped.len().max(1) as f32 * line_height;

                    if cursor_y > content.y {
                        cursor_y += self.config.heading_spacing_before_pt;
                    }
                    if cursor_y + block_height > content.bottom() && !current_page.commands.is_empty()
                    {
                        flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                    }

                    for line in wrapped {
                        let shaped = self.shaper.shape_line(&line, "Helvetica", font_size, true);
                        let bounds = RectF::new(content.x, cursor_y, shaped.width_pt, line_height);
                        current_page.commands.push(DrawCommand::GlyphRun {
                            node_id: node.id,
                            text: line,
                            font_family: "Helvetica".to_owned(),
                            font_size_pt: font_size,
                            bold: true,
                            italic: false,
                            color: ColorRgba::BLACK,
                            origin_x: content.x,
                            origin_y: cursor_y + shaped.ascent_pt,
                            bounds,
                            glyphs: shaped.glyphs,
                        });
                        cursor_y += line_height;
                    }
                    cursor_y += self.config.heading_spacing_after_pt;
                }
                IrNodeKind::Paragraph { text, style } => {
                    let line_height = style.font_size_pt * self.config.line_height_multiplier;
                    let wrapped = self.wrap_text(
                        text,
                        &style.font_family,
                        style.font_size_pt,
                        style.bold,
                        content.width,
                    );

                    for line in wrapped {
                        if cursor_y + line_height > content.bottom()
                            && !current_page.commands.is_empty()
                        {
                            flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                        }
                        let shaped = self.shaper.shape_line(
                            &line,
                            &style.font_family,
                            style.font_size_pt,
                            style.bold,
                        );
                        let bounds = RectF::new(content.x, cursor_y, shaped.width_pt, line_height);
                        current_page.commands.push(DrawCommand::GlyphRun {
                            node_id: node.id,
                            text: line,
                            font_family: style.font_family.clone(),
                            font_size_pt: style.font_size_pt,
                            bold: style.bold,
                            italic: style.italic,
                            color: style.color,
                            origin_x: content.x,
                            origin_y: cursor_y + shaped.ascent_pt,
                            bounds,
                            glyphs: shaped.glyphs,
                        });
                        cursor_y += line_height;
                    }
                    cursor_y += self.config.paragraph_spacing_pt;
                }
                IrNodeKind::MathBlock {
                    latex,
                    display_mode,
                } => {
                    let font_size = if *display_mode { 13.0 } else { 11.0 };
                    let box_height = if *display_mode { 36.0 } else { 22.0 };
                    if cursor_y + box_height > content.bottom() && !current_page.commands.is_empty()
                    {
                        flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                    }
                    let shaped = self.shaper.shape_line(latex, "Courier", font_size, false);
                    let box_width = (shaped.width_pt + 24.0).min(content.width).max(80.0);
                    let box_x = if *display_mode {
                        content.x + (content.width - box_width) * 0.5
                    } else {
                        content.x
                    };
                    let bounds = RectF::new(box_x, cursor_y, box_width, box_height);
                    current_page.commands.push(DrawCommand::MathBox {
                        node_id: node.id,
                        latex_source: latex.clone(),
                        omml_preview: None,
                        display_mode: *display_mode,
                        bounds,
                        font_size_pt: font_size,
                        color: ColorRgba::BLACK,
                    });
                    cursor_y += box_height + self.config.paragraph_spacing_pt;
                }
                IrNodeKind::Figure {
                    asset_uri,
                    caption,
                    width_pt,
                    height_pt,
                    anchor,
                } => {
                    let clamped_w = width_pt.min(content.width).max(24.0);
                    let clamped_h = height_pt.min(content.height * 0.8).max(24.0);
                    let caption_h = if caption.is_empty() { 0.0 } else { 16.0 };

                    let (fig_x, fig_y, advance_flow) = match anchor {
                        FigureAnchor::Floating { x_pt, y_pt } => (*x_pt, *y_pt, false),
                        FigureAnchor::TopOfPage => {
                            if cursor_y > content.y + 4.0 {
                                flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                            }
                            (content.x + (content.width - clamped_w) * 0.5, content.y, true)
                        }
                        FigureAnchor::Inline => {
                            if cursor_y + clamped_h + caption_h > content.bottom()
                                && !current_page.commands.is_empty()
                            {
                                flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                            }
                            (content.x + (content.width - clamped_w) * 0.5, cursor_y, true)
                        }
                    };

                    let bounds = RectF::new(fig_x, fig_y, clamped_w, clamped_h);
                    current_page.commands.push(DrawCommand::Image {
                        node_id: node.id,
                        asset_uri: asset_uri.clone(),
                        bounds,
                        alt_text: caption.clone(),
                        opacity: 1.0,
                    });

                    if !caption.is_empty() {
                        let shaped = self.shaper.shape_line(caption, "Helvetica", 9.5, false);
                        let cap_x = fig_x + (clamped_w - shaped.width_pt).max(0.0) * 0.5;
                        let cap_y = fig_y + clamped_h + 4.0;
                        current_page.commands.push(DrawCommand::GlyphRun {
                            node_id: node.id,
                            text: caption.clone(),
                            font_family: "Helvetica".to_owned(),
                            font_size_pt: 9.5,
                            bold: false,
                            italic: true,
                            color: ColorRgba::MUTED_GRAY,
                            origin_x: cap_x,
                            origin_y: cap_y + shaped.ascent_pt,
                            bounds: RectF::new(cap_x, cap_y, shaped.width_pt, 12.0),
                            glyphs: shaped.glyphs,
                        });
                    }

                    if advance_flow {
                        cursor_y = fig_y + clamped_h + caption_h + self.config.paragraph_spacing_pt;
                    }
                }
                IrNodeKind::SvgGraphic {
                    svg_markup,
                    width_pt,
                    height_pt,
                } => {
                    let w = width_pt.min(content.width).max(24.0);
                    let h = height_pt.min(content.height * 0.8).max(24.0);
                    if cursor_y + h > content.bottom() && !current_page.commands.is_empty() {
                        flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                    }
                    let x = content.x + (content.width - w) * 0.5;
                    current_page.commands.push(DrawCommand::SvgPayload {
                        node_id: node.id,
                        svg_markup: svg_markup.clone(),
                        bounds: RectF::new(x, cursor_y, w, h),
                    });
                    cursor_y += h + self.config.paragraph_spacing_pt;
                }
                IrNodeKind::HorizontalRule => {
                    if cursor_y + 10.0 > content.bottom() && !current_page.commands.is_empty() {
                        flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                    }
                    let y = cursor_y + 4.0;
                    current_page.commands.push(DrawCommand::Line {
                        node_id: node.id,
                        x1: content.x,
                        y1: y,
                        x2: content.right(),
                        y2: y,
                        color: ColorRgba::LIGHT_BORDER,
                        width_pt: 0.75,
                    });
                    cursor_y += 12.0;
                }
                IrNodeKind::Citation { formatted, .. } => {
                    let line_height = 10.0 * self.config.line_height_multiplier;
                    let wrapped = self.wrap_text(formatted, "Helvetica", 10.0, false, content.width);
                    for line in wrapped {
                        if cursor_y + line_height > content.bottom()
                            && !current_page.commands.is_empty()
                        {
                            flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                        }
                        let shaped = self.shaper.shape_line(&line, "Helvetica", 10.0, false);
                        current_page.commands.push(DrawCommand::GlyphRun {
                            node_id: node.id,
                            text: line,
                            font_family: "Helvetica".to_owned(),
                            font_size_pt: 10.0,
                            bold: false,
                            italic: false,
                            color: ColorRgba::MUTED_GRAY,
                            origin_x: content.x,
                            origin_y: cursor_y + shaped.ascent_pt,
                            bounds: RectF::new(content.x, cursor_y, shaped.width_pt, line_height),
                            glyphs: shaped.glyphs,
                        });
                        cursor_y += line_height;
                    }
                    cursor_y += self.config.paragraph_spacing_pt * 0.75;
                }
                IrNodeKind::Table { headers, rows } => {
                    let col_count = headers
                        .len()
                        .max(rows.iter().map(Vec::len).max().unwrap_or(0))
                        .max(1);
                    let col_w = content.width / col_count as f32;
                    let row_h = 20.0_f32;
                    let total_rows = usize::from(!headers.is_empty()) + rows.len();
                    let table_h = total_rows as f32 * row_h;

                    if cursor_y + table_h > content.bottom() && !current_page.commands.is_empty() {
                        flush_and_new_page(&mut list, &mut current_page, &mut cursor_y);
                    }

                    let mut row_y = cursor_y;
                    if !headers.is_empty() {
                        current_page.commands.push(DrawCommand::Rect {
                            node_id: node.id,
                            rect: RectF::new(content.x, row_y, content.width, row_h),
                            fill: Some(ColorRgba::SOFT_SURFACE),
                            stroke: Some(ColorRgba::LIGHT_BORDER),
                            stroke_width_pt: 0.5,
                            corner_radius_pt: 0.0,
                        });
                        for (c_idx, cell) in headers.iter().enumerate() {
                            let cx = content.x + c_idx as f32 * col_w + 4.0;
                            let shaped = self.shaper.shape_line(cell, "Helvetica", 10.0, true);
                            current_page.commands.push(DrawCommand::GlyphRun {
                                node_id: node.id,
                                text: cell.clone(),
                                font_family: "Helvetica".to_owned(),
                                font_size_pt: 10.0,
                                bold: true,
                                italic: false,
                                color: ColorRgba::BLACK,
                                origin_x: cx,
                                origin_y: row_y + 13.0,
                                bounds: RectF::new(cx, row_y + 2.0, shaped.width_pt, 14.0),
                                glyphs: shaped.glyphs,
                            });
                        }
                        row_y += row_h;
                    }

                    for row in rows {
                        current_page.commands.push(DrawCommand::Rect {
                            node_id: node.id,
                            rect: RectF::new(content.x, row_y, content.width, row_h),
                            fill: None,
                            stroke: Some(ColorRgba::LIGHT_BORDER),
                            stroke_width_pt: 0.5,
                            corner_radius_pt: 0.0,
                        });
                        for (c_idx, cell) in row.iter().enumerate() {
                            let cx = content.x + c_idx as f32 * col_w + 4.0;
                            let shaped = self.shaper.shape_line(cell, "Helvetica", 10.0, false);
                            current_page.commands.push(DrawCommand::GlyphRun {
                                node_id: node.id,
                                text: cell.clone(),
                                font_family: "Helvetica".to_owned(),
                                font_size_pt: 10.0,
                                bold: false,
                                italic: false,
                                color: ColorRgba::BLACK,
                                origin_x: cx,
                                origin_y: row_y + 13.0,
                                bounds: RectF::new(cx, row_y + 2.0, shaped.width_pt, 14.0),
                                glyphs: shaped.glyphs,
                            });
                        }
                        row_y += row_h;
                    }

                    cursor_y = row_y + self.config.paragraph_spacing_pt;
                }
            }
        }

        list.pages.push(current_page);

        if self.config.show_page_numbers && geom.footer_height_pt > 0.0 {
            let total = list.pages.len();
            for page in &mut list.pages {
                let label = format!("{} / {}", page.page_index + 1, total);
                let shaped = self.shaper.shape_line(&label, "Helvetica", 9.0, false);
                let x = geom.width_pt - geom.margins.right - shaped.width_pt;
                let y = geom.height_pt - (geom.margins.bottom * 0.5).max(12.0);
                page.commands.push(DrawCommand::GlyphRun {
                    node_id: NodeId(0),
                    text: label,
                    font_family: "Helvetica".to_owned(),
                    font_size_pt: 9.0,
                    bold: false,
                    italic: false,
                    color: ColorRgba::MUTED_GRAY,
                    origin_x: x,
                    origin_y: y,
                    bounds: RectF::new(x, y - 9.0, shaped.width_pt, 11.0),
                    glyphs: shaped.glyphs,
                });
            }
        }

        list
    }

    fn wrap_text(
        &self,
        text: &str,
        font_family: &str,
        font_size_pt: f32,
        bold: bool,
        max_width_pt: f32,
    ) -> Vec<String> {
        let mut lines = Vec::new();
        for raw_line in text.split('\n') {
            let mut current = String::new();
            for word in raw_line.split_whitespace() {
                let candidate = if current.is_empty() {
                    word.to_owned()
                } else {
                    format!("{current} {word}")
                };
                let width = self
                    .shaper
                    .shape_line(&candidate, font_family, font_size_pt, bold)
                    .width_pt;
                if width > max_width_pt && !current.is_empty() {
                    lines.push(std::mem::take(&mut current));
                    current.push_str(word);
                } else {
                    current = candidate;
                }
            }
            if !current.is_empty() || lines.is_empty() {
                lines.push(current);
            }
        }
        lines
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn paginates_long_word_document_automatically() {
        let mut doc = IrDocument::new("Long Document", PageGeometry::word_a4());
        for i in 0..45 {
            doc.push_node(IrNodeKind::Paragraph {
                text: format!(
                    "Paragraph {i}: Lorem ipsum dolor sit amet, consectetur adipiscing elit, \
                     sed do eiusmod tempor incididunt ut labore et dolore magna aliqua."
                ),
                style: TextStyle::default(),
            });
        }
        let engine = PageLayoutEngine::default();
        let dl = engine.layout(&doc);
        assert!(dl.page_count() >= 2, "expected multi-page flow, got {}", dl.page_count());
    }

    #[test]
    fn handles_powerpoint_slide_breaks_and_geometry() {
        let mut doc = IrDocument::new("Pitch Deck", PageGeometry::powerpoint_16_9_960());
        let s1 = doc.push_node(IrNodeKind::Heading {
            level: 1,
            text: "Slide One".to_owned(),
        });
        doc.push_node(IrNodeKind::SlideBreak);
        let s2 = doc.push_node(IrNodeKind::Heading {
            level: 1,
            text: "Slide Two".to_owned(),
        });

        let engine = PageLayoutEngine::default();
        let dl = engine.layout(&doc);
        assert_eq!(dl.page_count(), 2);
        assert_eq!(dl.pages[0].geometry.width_pt, 960.0);
        assert_eq!(dl.pages[0].geometry.height_pt, 540.0);
        assert!(dl.pages[0].commands.iter().any(|c| c.node_id() == s1));
        assert!(dl.pages[1].commands.iter().any(|c| c.node_id() == s2));
    }

    #[test]
    fn harfrust_adapter_shapes_deterministically_offline() {
        let adapter = HarfRustShaperAdapter::new();
        let shaped = adapter.shape_line("TeXSync", "Helvetica", 12.0, false);
        assert_eq!(shaped.glyphs.len(), 7);
        assert!(shaped.width_pt > 20.0);
    }
}
