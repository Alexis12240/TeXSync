// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Canonical lossless layout adapter bridging `texsync_ir::schema::IrDocument`
//! directly into a paginated vector [`DisplayList`].
//!
//! Architectural guarantees:
//! - Single source of truth: consumes `&texsync_ir::schema::IrDocument` directly
//!   without duplicating a parallel document model.
//! - Linear-time text wrapping: [`wrap_text_linear`] measures each word once in
//!   $O(W)$ shaper calls instead of quadratic $O(W^2 \cdot L)$ re-shaping.
//! - Security control `SEC-07`: validates `f32::is_finite()` on all page
//!   geometry and emitted [`DrawCommand`] coordinates before PDF export.
//! - Lossless `RawTex` preservation: renders unrecognized LaTeX macros and
//!   environments as structured badges with their verbatim source intact.

use std::collections::BTreeMap;
use std::fmt;

use texsync_ir::schema::{
    DocumentMode, IrDocument, IrNode, IrNodeKind, RawTex, TextStyle as IrTextStyle,
};

use crate::display_list::{
    ColorRgba, DisplayList, DisplayPage, DrawCommand, NodeId, PageGeometry, RectF,
};
use crate::page_engine::{HarfRustShaperAdapter, LayoutConfig, TextShaper};

/// Conversion factor from OOXML English Metric Units (EMU) to typographic points.
/// `1 inch = 914_400 EMU = 72 pt` => `1 pt = 12_700 EMU`.
pub const EMU_PER_PT: f32 = 12_700.0;

/// Default paper preset for non-presentation modes (`Article`, `Report`, `Book`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum PaperPreference {
    /// ISO A4 (`595.28 x 841.89 pt`).
    #[default]
    A4,
    /// US Letter (`612.0 x 792.0 pt`).
    Letter,
}

/// Errors returned by [`CanonicalLayoutAdapter`] or `SEC-07` coordinate validation.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum LayoutAdapterError {
    /// A coordinate, dimension, or font metric was `NaN`, `+inf`, or `-inf` (`SEC-07`).
    NonFiniteCoordinate {
        context: String,
        field: &'static str,
    },
    /// A required positive metric (such as font size or max line width) was `<= 0.0`.
    NonPositiveMetric {
        context: String,
        field: &'static str,
    },
}

impl fmt::Display for LayoutAdapterError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::NonFiniteCoordinate { context, field } => {
                write!(f, "SEC-07 non-finite f32 in {context} (field `{field}`)")
            }
            Self::NonPositiveMetric { context, field } => {
                write!(f, "non-positive f32 metric in {context} (field `{field}`)")
            }
        }
    }
}

impl std::error::Error for LayoutAdapterError {}

/// Bidirectional lookup table mapping canonical `texsync_ir` `String` node IDs
/// to numeric [`NodeId`] handles stored in [`DrawCommand`].
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct NodeIdRegistry {
    ir_to_layout: BTreeMap<String, NodeId>,
    layout_to_ir: BTreeMap<NodeId, String>,
    next_id: u64,
}

impl NodeIdRegistry {
    /// Creates an empty registry starting at `NodeId(1)` (`NodeId(0)` is reserved for chrome/page numbers).
    #[must_use]
    pub fn new() -> Self {
        Self {
            ir_to_layout: BTreeMap::new(),
            layout_to_ir: BTreeMap::new(),
            next_id: 1,
        }
    }

    /// Returns the existing [`NodeId`] for `ir_id` or allocates a new sequential one.
    pub fn intern(&mut self, ir_id: &str) -> NodeId {
        if let Some(&existing) = self.ir_to_layout.get(ir_id) {
            return existing;
        }
        let allocated = NodeId(self.next_id);
        self.next_id = self.next_id.saturating_add(1);
        self.ir_to_layout.insert(ir_id.to_owned(), allocated);
        self.layout_to_ir.insert(allocated, ir_id.to_owned());
        allocated
    }

    /// Resolves a layout [`NodeId`] back to its canonical `texsync_ir` node ID.
    #[must_use]
    pub fn resolve_ir_id(&self, node_id: NodeId) -> Option<&str> {
        self.layout_to_ir.get(&node_id).map(String::as_str)
    }

    /// Looks up the layout [`NodeId`] assigned to a canonical `texsync_ir` node ID.
    #[must_use]
    pub fn resolve_layout_id(&self, ir_id: &str) -> Option<NodeId> {
        self.ir_to_layout.get(ir_id).copied()
    }

    /// Total number of unique IR nodes registered.
    #[must_use]
    pub fn len(&self) -> usize {
        self.ir_to_layout.len()
    }

    /// Returns `true` when no IR nodes have been registered.
    #[must_use]
    pub fn is_empty(&self) -> bool {
        self.ir_to_layout.is_empty()
    }
}

/// Combined output of [`CanonicalLayoutAdapter::layout_with_registry`], keeping
/// lossless hit-test resolution back to canonical `String` IR node IDs.
#[derive(Debug, Clone, PartialEq)]
pub struct CanonicalLayoutOutput {
    pub display_list: DisplayList,
    pub node_registry: NodeIdRegistry,
}

impl CanonicalLayoutOutput {
    /// Performs hit-testing at `(x, y)` on `page` and resolves directly to the
    /// canonical `texsync_ir::IrNode::id`.
    #[must_use]
    pub fn hit_test_ir_id(&self, page: usize, x: f32, y: f32) -> Option<&str> {
        let layout_id = self.display_list.hit_test(page, x, y)?;
        self.node_registry.resolve_ir_id(layout_id)
    }
}

/// Converts a canonical [`texsync_ir::schema::IrDocument`] directly into a
/// paginated [`DisplayList`] with $O(W)$ wrapping and `SEC-07` coordinate checks.
#[derive(Debug, Clone)]
pub struct CanonicalLayoutAdapter<S: TextShaper = HarfRustShaperAdapter> {
    pub shaper: S,
    pub config: LayoutConfig,
    pub paper_preference: PaperPreference,
}

impl Default for CanonicalLayoutAdapter<HarfRustShaperAdapter> {
    fn default() -> Self {
        Self {
            shaper: HarfRustShaperAdapter::new(),
            config: LayoutConfig::default(),
            paper_preference: PaperPreference::A4,
        }
    }
}

impl<S: TextShaper> CanonicalLayoutAdapter<S> {
    /// Creates an adapter with a custom [`TextShaper`], [`LayoutConfig`], and [`PaperPreference`].
    #[must_use]
    pub fn new(shaper: S, config: LayoutConfig, paper_preference: PaperPreference) -> Self {
        Self {
            shaper,
            config,
            paper_preference,
        }
    }

    /// Resolves the canonical [`PageGeometry`] for a [`IrDocument`].
    ///
    /// - `DocumentMode::Beamer16x9` -> `PageGeometry::powerpoint_16_9_960()` (16:9 widescreen, `960 x 540 pt`)
    /// - `DocumentMode::Article | Report | Book` -> US Letter if `class_options` specifies
    ///   `letterpaper` (or `self.paper_preference == PaperPreference::Letter`), otherwise A4.
    #[must_use]
    pub fn page_geometry_for(&self, doc: &IrDocument) -> PageGeometry {
        match doc.mode {
            DocumentMode::Beamer16x9 => PageGeometry::powerpoint_16_9_960(),
            DocumentMode::Article | DocumentMode::Report | DocumentMode::Book => {
                let wants_letter = doc
                    .class_options
                    .iter()
                    .any(|opt| opt.trim().eq_ignore_ascii_case("letterpaper"));
                let wants_a4 = doc
                    .class_options
                    .iter()
                    .any(|opt| opt.trim().eq_ignore_ascii_case("a4paper"));
                if wants_letter || (!wants_a4 && self.paper_preference == PaperPreference::Letter) {
                    PageGeometry::word_letter()
                } else {
                    PageGeometry::word_a4()
                }
            }
        }
    }

    /// Lays out `doc` directly into a validated [`DisplayList`].
    ///
    /// # Errors
    /// Returns [`LayoutAdapterError`] if any layout configuration or emitted coordinate
    /// violates `SEC-07` finiteness checks.
    pub fn layout(&self, doc: &IrDocument) -> Result<DisplayList, LayoutAdapterError> {
        Ok(self.layout_with_registry(doc)?.display_list)
    }

    /// Lays out `doc` into a validated [`DisplayList`] together with a lossless
    /// [`NodeIdRegistry`] mapping layout [`NodeId`]s back to canonical `String` IR IDs.
    ///
    /// # Errors
    /// Returns [`LayoutAdapterError`] if any coordinate or metric is non-finite (`SEC-07`).
    pub fn layout_with_registry(
        &self,
        doc: &IrDocument,
    ) -> Result<CanonicalLayoutOutput, LayoutAdapterError> {
        validate_layout_config(&self.config)?;
        let geom = self.page_geometry_for(doc);
        validate_page_geometry_finite(&geom)?;

        let title = doc
            .title
            .as_deref()
            .filter(|t| !t.trim().is_empty())
            .unwrap_or(&doc.id);
        let mut state = LayoutState {
            display_list: DisplayList::new(title, doc.manifest.revision),
            current_page: DisplayPage::new(0, geom),
            cursor_y: geom.content_rect().y,
            geom,
            content: geom.content_rect(),
            registry: NodeIdRegistry::new(),
        };

        for node in &doc.nodes {
            self.layout_node(node, &mut state)?;
        }

        state.display_list.pages.push(state.current_page);

        if self.config.show_page_numbers && geom.footer_height_pt > 0.0 {
            self.append_page_numbers(&mut state.display_list, geom);
        }

        validate_display_list_finite(&state.display_list)?;

        Ok(CanonicalLayoutOutput {
            display_list: state.display_list,
            node_registry: state.registry,
        })
    }

    fn layout_node(
        &self,
        node: &IrNode,
        state: &mut LayoutState,
    ) -> Result<(), LayoutAdapterError> {
        let layout_id = state.registry.intern(&node.id);
        match &node.kind {
            IrNodeKind::SlideFrame {
                title,
                subtitle,
                options,
                children,
            } => {
                if !state.current_page.commands.is_empty() {
                    state.flush_and_new_page();
                }

                // Subtle slide header divider/metadata when options or titles are present.
                if let Some(frame_title) = title {
                    let font_size = if state.geom.is_slide() { 26.0 } else { 20.0 };
                    self.emit_wrapped_text_block(
                        layout_id,
                        frame_title,
                        "Helvetica",
                        font_size,
                        true,
                        false,
                        ColorRgba::BLACK,
                        state,
                    )?;
                    state.cursor_y += 4.0;
                }

                if let Some(frame_subtitle) = subtitle {
                    let font_size = if state.geom.is_slide() { 15.0 } else { 13.0 };
                    self.emit_wrapped_text_block(
                        layout_id,
                        frame_subtitle,
                        "Helvetica",
                        font_size,
                        false,
                        true,
                        ColorRgba::MUTED_GRAY,
                        state,
                    )?;
                    state.cursor_y += 6.0;
                }

                if let Some(opt_text) = options
                    && !opt_text.trim().is_empty()
                {
                    let badge_label = format!("[frame: {opt_text}]");
                    let shaped = self
                        .shaper
                        .shape_line(&badge_label, "Courier", 8.5, false);
                    let badge_w = (shaped.width_pt + 10.0).min(state.content.width);
                    let badge_x = state.content.right() - badge_w;
                    let badge_y = state.content.y;
                    state.current_page.commands.push(DrawCommand::Rect {
                        node_id: layout_id,
                        rect: RectF::new(badge_x, badge_y, badge_w, 13.0),
                        fill: Some(ColorRgba::SOFT_SURFACE),
                        stroke: Some(ColorRgba::LIGHT_BORDER),
                        stroke_width_pt: 0.5,
                        corner_radius_pt: 2.0,
                    });
                    state.current_page.commands.push(DrawCommand::GlyphRun {
                        node_id: layout_id,
                        text: badge_label,
                        font_family: "Courier".to_owned(),
                        font_size_pt: 8.5,
                        bold: false,
                        italic: false,
                        color: ColorRgba::MUTED_GRAY,
                        origin_x: badge_x + 5.0,
                        origin_y: badge_y + 9.5,
                        bounds: RectF::new(badge_x + 5.0, badge_y + 1.0, shaped.width_pt, 11.0),
                        glyphs: shaped.glyphs,
                    });
                }

                if title.is_some() || subtitle.is_some() {
                    let rule_y = state.cursor_y;
                    state.current_page.commands.push(DrawCommand::Line {
                        node_id: layout_id,
                        x1: state.content.x,
                        y1: rule_y,
                        x2: state.content.right(),
                        y2: rule_y,
                        color: ColorRgba::LIGHT_BORDER,
                        width_pt: 0.75,
                    });
                    state.cursor_y += 10.0;
                }

                for child in children {
                    self.layout_node(child, state)?;
                }
            }
            IrNodeKind::Heading {
                level,
                title,
                numbered,
                label: _,
            } => {
                let font_size = match level {
                    0 => {
                        if state.geom.is_slide() {
                            28.0
                        } else {
                            22.0
                        }
                    }
                    1 => {
                        if state.geom.is_slide() {
                            24.0
                        } else {
                            18.0
                        }
                    }
                    2 => {
                        if state.geom.is_slide() {
                            19.0
                        } else {
                            15.0
                        }
                    }
                    _ => 13.0,
                };
                let display_title = if *numbered {
                    title.clone()
                } else {
                    title.clone()
                };
                let line_height = font_size * self.config.line_height_multiplier;
                let wrapped = wrap_text_linear(
                    &self.shaper,
                    &display_title,
                    "Helvetica",
                    font_size,
                    true,
                    state.content.width,
                )?;
                let block_height = wrapped.len().max(1) as f32 * line_height;

                if state.cursor_y > state.content.y {
                    state.cursor_y += self.config.heading_spacing_before_pt;
                }
                if state.cursor_y + block_height > state.content.bottom()
                    && !state.current_page.commands.is_empty()
                {
                    state.flush_and_new_page();
                }

                for line in wrapped {
                    let shaped = self.shaper.shape_line(&line, "Helvetica", font_size, true);
                    let bounds =
                        RectF::new(state.content.x, state.cursor_y, shaped.width_pt, line_height);
                    state.current_page.commands.push(DrawCommand::GlyphRun {
                        node_id: layout_id,
                        text: line,
                        font_family: "Helvetica".to_owned(),
                        font_size_pt: font_size,
                        bold: true,
                        italic: false,
                        color: ColorRgba::BLACK,
                        origin_x: state.content.x,
                        origin_y: state.cursor_y + shaped.ascent_pt,
                        bounds,
                        glyphs: shaped.glyphs,
                    });
                    state.cursor_y += line_height;
                }
                state.cursor_y += self.config.heading_spacing_after_pt;
            }
            IrNodeKind::Paragraph { children } => {
                self.layout_paragraph_children(layout_id, children, state)?;
                state.cursor_y += self.config.paragraph_spacing_pt;
            }
            IrNodeKind::TextRun { text, style } => {
                self.layout_text_run(layout_id, text, style, state)?;
                state.cursor_y += self.config.paragraph_spacing_pt;
            }
            IrNodeKind::MathInline { tex, omml } => {
                self.layout_math_box(layout_id, tex, omml.as_deref(), false, state);
            }
            IrNodeKind::MathBlock {
                tex,
                numbered: _,
                environment: _,
                label: _,
                omml,
            } => {
                self.layout_math_box(layout_id, tex, omml.as_deref(), true, state);
            }
            IrNodeKind::Figure {
                path,
                options: _,
                caption,
                label: _,
                width_emu,
                height_emu,
            } => {
                let raw_w = width_emu
                    .map(|emu| (emu as f32) / EMU_PER_PT)
                    .unwrap_or(240.0);
                let raw_h = height_emu
                    .map(|emu| (emu as f32) / EMU_PER_PT)
                    .unwrap_or(150.0);
                let clamped_w = sanitize_dimension(raw_w, 240.0)
                    .min(state.content.width)
                    .max(24.0);
                let clamped_h = sanitize_dimension(raw_h, 150.0)
                    .min(state.content.height * 0.75)
                    .max(24.0);
                let caption_text = caption.as_deref().unwrap_or("");
                let caption_h = if caption_text.is_empty() { 0.0 } else { 16.0 };

                if state.cursor_y + clamped_h + caption_h > state.content.bottom()
                    && !state.current_page.commands.is_empty()
                {
                    state.flush_and_new_page();
                }

                let fig_x = state.content.x + (state.content.width - clamped_w) * 0.5;
                let fig_y = state.cursor_y;
                state.current_page.commands.push(DrawCommand::Image {
                    node_id: layout_id,
                    asset_uri: path.clone(),
                    bounds: RectF::new(fig_x, fig_y, clamped_w, clamped_h),
                    alt_text: caption_text.to_owned(),
                    opacity: 1.0,
                });

                if !caption_text.is_empty() {
                    let shaped = self
                        .shaper
                        .shape_line(caption_text, "Helvetica", 9.5, false);
                    let cap_x = fig_x + (clamped_w - shaped.width_pt).max(0.0) * 0.5;
                    let cap_y = fig_y + clamped_h + 4.0;
                    state.current_page.commands.push(DrawCommand::GlyphRun {
                        node_id: layout_id,
                        text: caption_text.to_owned(),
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

                state.cursor_y = fig_y + clamped_h + caption_h + self.config.paragraph_spacing_pt;
            }
            IrNodeKind::Table {
                caption,
                label: _,
                column_spec: _,
                headers,
                rows,
            } => {
                if let Some(cap) = caption
                    && !cap.is_empty()
                {
                    self.emit_wrapped_text_block(
                        layout_id,
                        cap,
                        "Helvetica",
                        10.0,
                        true,
                        false,
                        ColorRgba::MUTED_GRAY,
                        state,
                    )?;
                    state.cursor_y += 3.0;
                }

                let col_count = headers
                    .len()
                    .max(rows.iter().map(Vec::len).max().unwrap_or(0))
                    .max(1);
                let col_w = state.content.width / col_count as f32;
                let row_h = 20.0_f32;
                let total_rows = usize::from(!headers.is_empty()) + rows.len();
                let table_h = total_rows as f32 * row_h;

                if state.cursor_y + table_h > state.content.bottom()
                    && !state.current_page.commands.is_empty()
                {
                    state.flush_and_new_page();
                }

                let mut row_y = state.cursor_y;
                if !headers.is_empty() {
                    state.current_page.commands.push(DrawCommand::Rect {
                        node_id: layout_id,
                        rect: RectF::new(state.content.x, row_y, state.content.width, row_h),
                        fill: Some(ColorRgba::SOFT_SURFACE),
                        stroke: Some(ColorRgba::LIGHT_BORDER),
                        stroke_width_pt: 0.5,
                        corner_radius_pt: 0.0,
                    });
                    for (c_idx, cell) in headers.iter().enumerate() {
                        let cx = state.content.x + c_idx as f32 * col_w + 4.0;
                        let shaped = self.shaper.shape_line(cell, "Helvetica", 10.0, true);
                        state.current_page.commands.push(DrawCommand::GlyphRun {
                            node_id: layout_id,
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
                    if row_y + row_h > state.content.bottom()
                        && !state.current_page.commands.is_empty()
                    {
                        state.flush_and_new_page();
                        row_y = state.cursor_y;
                    }
                    state.current_page.commands.push(DrawCommand::Rect {
                        node_id: layout_id,
                        rect: RectF::new(state.content.x, row_y, state.content.width, row_h),
                        fill: None,
                        stroke: Some(ColorRgba::LIGHT_BORDER),
                        stroke_width_pt: 0.5,
                        corner_radius_pt: 0.0,
                    });
                    for (c_idx, cell) in row.iter().enumerate() {
                        let cx = state.content.x + c_idx as f32 * col_w + 4.0;
                        let shaped = self.shaper.shape_line(cell, "Helvetica", 10.0, false);
                        state.current_page.commands.push(DrawCommand::GlyphRun {
                            node_id: layout_id,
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

                state.cursor_y = row_y + self.config.paragraph_spacing_pt;
            }
            IrNodeKind::Citation {
                keys,
                prenote,
                postnote,
                command: _,
            } => {
                let formatted = format_citation(keys, prenote.as_deref(), postnote.as_deref());
                self.emit_wrapped_text_block(
                    layout_id,
                    &formatted,
                    "Helvetica",
                    10.0,
                    false,
                    false,
                    ColorRgba::ACCENT_BLUE,
                    state,
                )?;
                state.cursor_y += self.config.paragraph_spacing_pt * 0.75;
            }
            IrNodeKind::RawTex(raw) => {
                self.layout_raw_tex_badge(layout_id, raw, state)?;
            }
        }
        Ok(())
    }

    fn layout_paragraph_children(
        &self,
        paragraph_layout_id: NodeId,
        children: &[IrNode],
        state: &mut LayoutState,
    ) -> Result<(), LayoutAdapterError> {
        if children.is_empty() {
            return Ok(());
        }

        // Fast path: if all children are plain or uniformly styled TextRuns/Citations,
        // emit each child with its own registered NodeId so hit-testing resolves accurately.
        for child in children {
            let child_id = state.registry.intern(&child.id);
            match &child.kind {
                IrNodeKind::TextRun { text, style } => {
                    self.layout_text_run(child_id, text, style, state)?;
                }
                IrNodeKind::MathInline { tex, omml } => {
                    self.layout_math_box(child_id, tex, omml.as_deref(), false, state);
                }
                IrNodeKind::Citation {
                    keys,
                    prenote,
                    postnote,
                    command: _,
                } => {
                    let formatted = format_citation(keys, prenote.as_deref(), postnote.as_deref());
                    self.emit_wrapped_text_block(
                        child_id,
                        &formatted,
                        "Helvetica",
                        10.5,
                        false,
                        false,
                        ColorRgba::ACCENT_BLUE,
                        state,
                    )?;
                }
                IrNodeKind::RawTex(raw) => {
                    self.layout_raw_tex_badge(child_id, raw, state)?;
                }
                _ => {
                    // Fallback for nested Figure, MathBlock, Table, etc.
                    let _ = paragraph_layout_id;
                    self.layout_node(child, state)?;
                }
            }
        }
        Ok(())
    }

    fn layout_text_run(
        &self,
        node_id: NodeId,
        text: &str,
        style: &IrTextStyle,
        state: &mut LayoutState,
    ) -> Result<(), LayoutAdapterError> {
        let font_family = if style.monospace {
            "Courier"
        } else {
            style.font_family.as_deref().unwrap_or("Helvetica")
        };
        let font_size = style
            .font_size_tenths_pt
            .map_or(if state.geom.is_slide() { 14.0 } else { 11.0 }, |tenths| {
                (f32::from(tenths) / 10.0).max(6.0)
            });
        let color = style
            .color_hex
            .as_deref()
            .and_then(parse_hex_color)
            .unwrap_or(ColorRgba::BLACK);

        self.emit_wrapped_text_block(
            node_id,
            text,
            font_family,
            font_size,
            style.bold,
            style.italic,
            color,
            state,
        )
    }

    fn layout_math_box(
        &self,
        node_id: NodeId,
        tex: &str,
        omml_preview: Option<&str>,
        display_mode: bool,
        state: &mut LayoutState,
    ) {
        let font_size = if display_mode { 13.0 } else { 11.0 };
        let box_height = if display_mode { 36.0 } else { 22.0 };
        if state.cursor_y + box_height > state.content.bottom()
            && !state.current_page.commands.is_empty()
        {
            state.flush_and_new_page();
        }
        let shaped = self.shaper.shape_line(tex, "Courier", font_size, false);
        let box_width = (shaped.width_pt + 24.0)
            .min(state.content.width)
            .max(80.0);
        let box_x = if display_mode {
            state.content.x + (state.content.width - box_width) * 0.5
        } else {
            state.content.x
        };
        let bounds = RectF::new(box_x, state.cursor_y, box_width, box_height);
        state.current_page.commands.push(DrawCommand::MathBox {
            node_id,
            latex_source: tex.to_owned(),
            omml_preview: omml_preview.map(ToOwned::to_owned),
            display_mode,
            bounds,
            font_size_pt: font_size,
            color: ColorRgba::BLACK,
        });
        state.cursor_y += box_height + self.config.paragraph_spacing_pt;
    }

    /// Renders a [`RawTex`] node as a lossless visual badge containing both its
    /// macro/environment header and its verbatim LaTeX source lines.
    fn layout_raw_tex_badge(
        &self,
        node_id: NodeId,
        raw: &RawTex,
        state: &mut LayoutState,
    ) -> Result<(), LayoutAdapterError> {
        let header_text = match &raw.macro_or_env {
            Some(name) if !name.trim().is_empty() => format!("RawTeX [{name}]"),
            _ => "RawTeX".to_owned(),
        };
        let font_size = 9.5_f32;
        let line_height = font_size * self.config.line_height_multiplier;
        let inner_width = (state.content.width - 16.0).max(40.0);
        let wrapped_src =
            wrap_text_linear(&self.shaper, &raw.source, "Courier", font_size, false, inner_width)?;
        let total_lines = 1 + wrapped_src.len().max(1);
        let badge_h = total_lines as f32 * line_height + 10.0;

        if state.cursor_y + badge_h > state.content.bottom()
            && !state.current_page.commands.is_empty()
        {
            state.flush_and_new_page();
        }

        let badge_rect = RectF::new(state.content.x, state.cursor_y, state.content.width, badge_h);
        state.current_page.commands.push(DrawCommand::Rect {
            node_id,
            rect: badge_rect,
            fill: Some(ColorRgba::SOFT_SURFACE),
            stroke: Some(ColorRgba::ACCENT_BLUE),
            stroke_width_pt: 0.75,
            corner_radius_pt: 4.0,
        });

        let mut text_y = state.cursor_y + 5.0;
        let text_x = state.content.x + 8.0;

        let hdr_shaped = self
            .shaper
            .shape_line(&header_text, "Helvetica", 8.5, true);
        state.current_page.commands.push(DrawCommand::GlyphRun {
            node_id,
            text: header_text,
            font_family: "Helvetica".to_owned(),
            font_size_pt: 8.5,
            bold: true,
            italic: false,
            color: ColorRgba::ACCENT_BLUE,
            origin_x: text_x,
            origin_y: text_y + hdr_shaped.ascent_pt,
            bounds: RectF::new(text_x, text_y, hdr_shaped.width_pt, line_height),
            glyphs: hdr_shaped.glyphs,
        });
        text_y += line_height;

        for line in wrapped_src {
            let shaped = self.shaper.shape_line(&line, "Courier", font_size, false);
            state.current_page.commands.push(DrawCommand::GlyphRun {
                node_id,
                text: line,
                font_family: "Courier".to_owned(),
                font_size_pt: font_size,
                bold: false,
                italic: false,
                color: ColorRgba::BLACK,
                origin_x: text_x,
                origin_y: text_y + shaped.ascent_pt,
                bounds: RectF::new(text_x, text_y, shaped.width_pt, line_height),
                glyphs: shaped.glyphs,
            });
            text_y += line_height;
        }

        state.cursor_y += badge_h + self.config.paragraph_spacing_pt;
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn emit_wrapped_text_block(
        &self,
        node_id: NodeId,
        text: &str,
        font_family: &str,
        font_size_pt: f32,
        bold: bool,
        italic: bool,
        color: ColorRgba,
        state: &mut LayoutState,
    ) -> Result<(), LayoutAdapterError> {
        let line_height = font_size_pt * self.config.line_height_multiplier;
        let wrapped = wrap_text_linear(
            &self.shaper,
            text,
            font_family,
            font_size_pt,
            bold,
            state.content.width,
        )?;

        for line in wrapped {
            if state.cursor_y + line_height > state.content.bottom()
                && !state.current_page.commands.is_empty()
            {
                state.flush_and_new_page();
            }
            let shaped = self
                .shaper
                .shape_line(&line, font_family, font_size_pt, bold);
            let bounds = RectF::new(state.content.x, state.cursor_y, shaped.width_pt, line_height);
            state.current_page.commands.push(DrawCommand::GlyphRun {
                node_id,
                text: line,
                font_family: font_family.to_owned(),
                font_size_pt,
                bold,
                italic,
                color,
                origin_x: state.content.x,
                origin_y: state.cursor_y + shaped.ascent_pt,
                bounds,
                glyphs: shaped.glyphs,
            });
            state.cursor_y += line_height;
        }
        Ok(())
    }

    fn append_page_numbers(&self, list: &mut DisplayList, geom: PageGeometry) {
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
}

struct LayoutState {
    display_list: DisplayList,
    current_page: DisplayPage,
    cursor_y: f32,
    geom: PageGeometry,
    content: RectF,
    registry: NodeIdRegistry,
}

impl LayoutState {
    fn flush_and_new_page(&mut self) {
        let next_index = self.display_list.pages.len() + 1;
        let completed = std::mem::replace(
            &mut self.current_page,
            DisplayPage::new(next_index, self.geom),
        );
        self.display_list.pages.push(completed);
        self.cursor_y = self.content.y;
    }
}

/// Wraps `text` into lines fitting within `max_width_pt` in **$O(W)$** time.
///
/// Each word is measured exactly once via [`TextShaper::shape_line`], and line
/// width is accumulated incrementally (`current_width + space_width + word_width`)
/// instead of re-shaping the growing line prefix on every word ($O(W^2 \cdot L)$).
///
/// # Errors
/// Returns [`LayoutAdapterError`] if `font_size_pt` or `max_width_pt` is non-finite
/// or non-positive (`SEC-07`).
pub fn wrap_text_linear<S: TextShaper>(
    shaper: &S,
    text: &str,
    font_family: &str,
    font_size_pt: f32,
    bold: bool,
    max_width_pt: f32,
) -> Result<Vec<String>, LayoutAdapterError> {
    if !font_size_pt.is_finite() {
        return Err(LayoutAdapterError::NonFiniteCoordinate {
            context: "wrap_text_linear".to_owned(),
            field: "font_size_pt",
        });
    }
    if font_size_pt <= 0.0 {
        return Err(LayoutAdapterError::NonPositiveMetric {
            context: "wrap_text_linear".to_owned(),
            field: "font_size_pt",
        });
    }
    if !max_width_pt.is_finite() {
        return Err(LayoutAdapterError::NonFiniteCoordinate {
            context: "wrap_text_linear".to_owned(),
            field: "max_width_pt",
        });
    }
    if max_width_pt <= 0.0 {
        return Err(LayoutAdapterError::NonPositiveMetric {
            context: "wrap_text_linear".to_owned(),
            field: "max_width_pt",
        });
    }

    let space_width = shaper
        .shape_line(" ", font_family, font_size_pt, bold)
        .width_pt;
    let safe_space_width = if space_width.is_finite() && space_width >= 0.0 {
        space_width
    } else {
        0.28 * font_size_pt
    };

    let mut lines = Vec::new();
    for raw_line in text.split('\n') {
        let mut current = String::new();
        let mut current_width = 0.0_f32;

        for word in raw_line.split_whitespace() {
            let word_width = shaper
                .shape_line(word, font_family, font_size_pt, bold)
                .width_pt;
            if !word_width.is_finite() {
                return Err(LayoutAdapterError::NonFiniteCoordinate {
                    context: "wrap_text_linear".to_owned(),
                    field: "word_width",
                });
            }

            if current.is_empty() {
                current.push_str(word);
                current_width = word_width;
            } else if current_width + safe_space_width + word_width > max_width_pt {
                lines.push(std::mem::take(&mut current));
                current.push_str(word);
                current_width = word_width;
            } else {
                current.push(' ');
                current.push_str(word);
                current_width += safe_space_width + word_width;
            }
        }

        if !current.is_empty() || lines.is_empty() {
            lines.push(current);
        }
    }

    Ok(lines)
}

/// Validates that all `f32` coordinates and metrics across every page and
/// [`DrawCommand`] in `display_list` are finite (`SEC-07`).
///
/// # Errors
/// Returns [`LayoutAdapterError::NonFiniteCoordinate`] on the first `NaN` or infinite value.
pub fn validate_display_list_finite(display_list: &DisplayList) -> Result<(), LayoutAdapterError> {
    for page in &display_list.pages {
        validate_page_geometry_finite(&page.geometry)?;
        for (cmd_idx, cmd) in page.commands.iter().enumerate() {
            validate_draw_command_finite(cmd, page.page_index, cmd_idx)?;
        }
    }
    Ok(())
}

/// Validates that all `f32` dimensions and margins of a [`PageGeometry`] are finite (`SEC-07`).
///
/// # Errors
/// Returns [`LayoutAdapterError::NonFiniteCoordinate`] or [`LayoutAdapterError::NonPositiveMetric`].
pub fn validate_page_geometry_finite(geom: &PageGeometry) -> Result<(), LayoutAdapterError> {
    check_finite(geom.width_pt, "PageGeometry", "width_pt")?;
    check_finite(geom.height_pt, "PageGeometry", "height_pt")?;
    if geom.width_pt <= 0.0 {
        return Err(LayoutAdapterError::NonPositiveMetric {
            context: "PageGeometry".to_owned(),
            field: "width_pt",
        });
    }
    if geom.height_pt <= 0.0 {
        return Err(LayoutAdapterError::NonPositiveMetric {
            context: "PageGeometry".to_owned(),
            field: "height_pt",
        });
    }
    check_finite(geom.margins.top, "PageGeometry", "margins.top")?;
    check_finite(geom.margins.right, "PageGeometry", "margins.right")?;
    check_finite(geom.margins.bottom, "PageGeometry", "margins.bottom")?;
    check_finite(geom.margins.left, "PageGeometry", "margins.left")?;
    check_finite(geom.header_height_pt, "PageGeometry", "header_height_pt")?;
    check_finite(geom.footer_height_pt, "PageGeometry", "footer_height_pt")?;
    Ok(())
}

/// Validates that all `f32` coordinates, sizes, and glyph offsets in a single
/// [`DrawCommand`] are finite (`SEC-07`).
///
/// # Errors
/// Returns [`LayoutAdapterError::NonFiniteCoordinate`] if any `f32` is `NaN` or infinite.
pub fn validate_draw_command_finite(
    cmd: &DrawCommand,
    page_index: usize,
    cmd_index: usize,
) -> Result<(), LayoutAdapterError> {
    let ctx = format!("page[{page_index}].commands[{cmd_index}]");
    match cmd {
        DrawCommand::GlyphRun {
            font_size_pt,
            origin_x,
            origin_y,
            bounds,
            glyphs,
            ..
        } => {
            check_finite(*font_size_pt, &ctx, "font_size_pt")?;
            check_finite(*origin_x, &ctx, "origin_x")?;
            check_finite(*origin_y, &ctx, "origin_y")?;
            check_rect_finite(*bounds, &ctx)?;
            for g in glyphs {
                check_finite(g.x_advance, &ctx, "glyph.x_advance")?;
                check_finite(g.y_advance, &ctx, "glyph.y_advance")?;
                check_finite(g.x_offset, &ctx, "glyph.x_offset")?;
                check_finite(g.y_offset, &ctx, "glyph.y_offset")?;
            }
        }
        DrawCommand::Rect {
            rect,
            stroke_width_pt,
            corner_radius_pt,
            ..
        } => {
            check_rect_finite(*rect, &ctx)?;
            check_finite(*stroke_width_pt, &ctx, "stroke_width_pt")?;
            check_finite(*corner_radius_pt, &ctx, "corner_radius_pt")?;
        }
        DrawCommand::Line {
            x1,
            y1,
            x2,
            y2,
            width_pt,
            ..
        } => {
            check_finite(*x1, &ctx, "x1")?;
            check_finite(*y1, &ctx, "y1")?;
            check_finite(*x2, &ctx, "x2")?;
            check_finite(*y2, &ctx, "y2")?;
            check_finite(*width_pt, &ctx, "width_pt")?;
        }
        DrawCommand::Image {
            bounds, opacity, ..
        } => {
            check_rect_finite(*bounds, &ctx)?;
            check_finite(*opacity, &ctx, "opacity")?;
        }
        DrawCommand::SvgPayload { bounds, .. } => {
            check_rect_finite(*bounds, &ctx)?;
        }
        DrawCommand::MathBox {
            bounds,
            font_size_pt,
            ..
        } => {
            check_rect_finite(*bounds, &ctx)?;
            check_finite(*font_size_pt, &ctx, "font_size_pt")?;
        }
    }
    Ok(())
}

fn validate_layout_config(cfg: &LayoutConfig) -> Result<(), LayoutAdapterError> {
    check_finite(cfg.line_height_multiplier, "LayoutConfig", "line_height_multiplier")?;
    if cfg.line_height_multiplier <= 0.0 {
        return Err(LayoutAdapterError::NonPositiveMetric {
            context: "LayoutConfig".to_owned(),
            field: "line_height_multiplier",
        });
    }
    check_finite(cfg.paragraph_spacing_pt, "LayoutConfig", "paragraph_spacing_pt")?;
    check_finite(
        cfg.heading_spacing_before_pt,
        "LayoutConfig",
        "heading_spacing_before_pt",
    )?;
    check_finite(
        cfg.heading_spacing_after_pt,
        "LayoutConfig",
        "heading_spacing_after_pt",
    )?;
    Ok(())
}

fn check_finite(val: f32, context: &str, field: &'static str) -> Result<(), LayoutAdapterError> {
    if val.is_finite() {
        Ok(())
    } else {
        Err(LayoutAdapterError::NonFiniteCoordinate {
            context: context.to_owned(),
            field,
        })
    }
}

fn check_rect_finite(rect: RectF, context: &str) -> Result<(), LayoutAdapterError> {
    check_finite(rect.x, context, "rect.x")?;
    check_finite(rect.y, context, "rect.y")?;
    check_finite(rect.width, context, "rect.width")?;
    check_finite(rect.height, context, "rect.height")?;
    Ok(())
}

fn sanitize_dimension(val: f32, fallback: f32) -> f32 {
    if val.is_finite() && val > 0.0 {
        val
    } else {
        fallback
    }
}

fn parse_hex_color(raw: &str) -> Option<ColorRgba> {
    let hex = raw.trim().trim_start_matches('#');
    if hex.len() != 6 || !hex.bytes().all(|b| b.is_ascii_hexdigit()) {
        return None;
    }
    let r = u8::from_str_radix(&hex[0..2], 16).ok()?;
    let g = u8::from_str_radix(&hex[2..4], 16).ok()?;
    let b = u8::from_str_radix(&hex[4..6], 16).ok()?;
    Some(ColorRgba { r, g, b, a: 255 })
}

fn format_citation(keys: &[String], prenote: Option<&str>, postnote: Option<&str>) -> String {
    let mut out = String::from("[");
    if let Some(pre) = prenote
        && !pre.trim().is_empty()
    {
        out.push_str(pre.trim());
        out.push(' ');
    }
    out.push_str(&keys.join(", "));
    if let Some(post) = postnote
        && !post.trim().is_empty()
    {
        out.push_str(", ");
        out.push_str(post.trim());
    }
    out.push(']');
    out
}

#[cfg(test)]
mod tests {
    use std::cell::Cell;

    use texsync_ir::schema::{
        DocumentMode, IrDocument, IrNode, IrNodeKind, RawTex, TextStyle as IrTextStyle,
    };

    use super::*;
    use crate::page_engine::{FallbackMetricsShaper, ShapedRun};

    struct CountingShaper {
        inner: FallbackMetricsShaper,
        calls: Cell<usize>,
    }

    impl CountingShaper {
        fn new() -> Self {
            Self {
                inner: FallbackMetricsShaper,
                calls: Cell::new(0),
            }
        }

        fn call_count(&self) -> usize {
            self.calls.get()
        }
    }

    impl TextShaper for CountingShaper {
        fn shape_line(
            &self,
            text: &str,
            font_family: &str,
            font_size_pt: f32,
            bold: bool,
        ) -> ShapedRun {
            self.calls.set(self.calls.get() + 1);
            self.inner.shape_line(text, font_family, font_size_pt, bold)
        }
    }

    #[test]
    fn maps_beamer_and_article_modes_to_expected_page_geometries() {
        let adapter = CanonicalLayoutAdapter::default();

        let beamer = IrDocument::new("deck-1", DocumentMode::Beamer16x9);
        let beamer_geom = adapter.page_geometry_for(&beamer);
        assert!(beamer_geom.is_slide());
        assert!((beamer_geom.width_pt - 960.0).abs() < 0.01);
        assert!((beamer_geom.height_pt - 540.0).abs() < 0.01);

        let article_a4 = IrDocument::new("paper-1", DocumentMode::Article);
        let a4_geom = adapter.page_geometry_for(&article_a4);
        assert!(!a4_geom.is_slide());
        assert!((a4_geom.width_pt - 595.28).abs() < 0.01);

        let mut report_letter = IrDocument::new("report-1", DocumentMode::Report);
        report_letter.class_options.push("letterpaper".to_owned());
        let letter_geom = adapter.page_geometry_for(&report_letter);
        assert!((letter_geom.width_pt - 612.0).abs() < 0.01);
        assert!((letter_geom.height_pt - 792.0).abs() < 0.01);
    }

    #[test]
    fn lays_out_all_canonical_ir_variants_including_raw_tex_badge() {
        let mut doc = IrDocument::new("full-paper", DocumentMode::Article);
        doc.title = Some("TeXSync Canonical Layout".to_owned());
        doc.push_node(IrNode::new(
            "h1",
            IrNodeKind::Heading {
                level: 1,
                title: "Introduction".to_owned(),
                numbered: true,
                label: Some("sec:intro".to_owned()),
            },
        ));
        doc.push_node(IrNode::new(
            "p1",
            IrNodeKind::Paragraph {
                children: vec![
                    IrNode::new(
                        "tr1",
                        IrNodeKind::TextRun {
                            text: "Canonical IR drives layout directly.".to_owned(),
                            style: IrTextStyle {
                                bold: true,
                                color_hex: Some("1A73E8".to_owned()),
                                ..IrTextStyle::default()
                            },
                        },
                    ),
                    IrNode::new(
                        "mi1",
                        IrNodeKind::MathInline {
                            tex: r"\alpha + \beta".to_owned(),
                            omml: Some("<m:oMath/>".to_owned()),
                        },
                    ),
                    IrNode::new(
                        "cit1",
                        IrNodeKind::Citation {
                            keys: vec!["knuth1984".to_owned()],
                            prenote: Some("see".to_owned()),
                            postnote: Some("p. 42".to_owned()),
                            command: "cite".to_owned(),
                        },
                    ),
                ],
            },
        ));
        doc.push_node(IrNode::new(
            "mb1",
            IrNodeKind::MathBlock {
                tex: r"E = mc^2".to_owned(),
                numbered: true,
                environment: Some("equation".to_owned()),
                label: Some("eq:einstein".to_owned()),
                omml: None,
            },
        ));
        doc.push_node(IrNode::new(
            "fig1",
            IrNodeKind::Figure {
                path: "assets/arch.png".to_owned(),
                options: Some("width=0.8\\textwidth".to_owned()),
                caption: Some("Architecture diagram".to_owned()),
                label: Some("fig:arch".to_owned()),
                width_emu: Some(2_540_000),
                height_emu: Some(1_270_000),
            },
        ));
        doc.push_node(IrNode::new(
            "tbl1",
            IrNodeKind::Table {
                caption: Some("Benchmarks".to_owned()),
                label: None,
                column_spec: Some("lr".to_owned()),
                headers: vec!["Metric".to_owned(), "Value".to_owned()],
                rows: vec![vec!["Wrap".to_owned(), "O(W)".to_owned()]],
            },
        ));
        doc.push_node(IrNode::new(
            "raw1",
            IrNodeKind::RawTex(
                RawTex::new(r"\begin{tikzpicture}\draw (0,0) -- (1,1);\end{tikzpicture}")
                    .with_macro_or_env("tikzpicture"),
            ),
        ));

        let adapter = CanonicalLayoutAdapter::default();
        let output = adapter
            .layout_with_registry(&doc)
            .expect("canonical layout must succeed");

        assert!(output.display_list.page_count() >= 1);
        assert!(output.node_registry.resolve_layout_id("h1").is_some());
        assert!(output.node_registry.resolve_layout_id("raw1").is_some());

        let raw_layout_id = output
            .node_registry
            .resolve_layout_id("raw1")
            .expect("raw1 registered");
        let raw_has_source = output.display_list.pages.iter().any(|p| {
            p.commands.iter().any(|cmd| {
                matches!(
                    cmd,
                    DrawCommand::GlyphRun { node_id, text, .. }
                        if *node_id == raw_layout_id && text.contains("tikzpicture")
                )
            })
        });
        assert!(raw_has_source, "RawTex badge must preserve verbatim source");
    }

    #[test]
    fn lays_out_beamer_slide_frames_onto_separate_slides() {
        let mut doc = IrDocument::new("beamer-deck", DocumentMode::Beamer16x9);
        doc.push_node(IrNode::new(
            "slide-1",
            IrNodeKind::SlideFrame {
                title: Some("Opening Slide".to_owned()),
                subtitle: Some("P0.2 Architecture".to_owned()),
                options: Some("fragile".to_owned()),
                children: vec![IrNode::new(
                    "s1-p1",
                    IrNodeKind::Paragraph {
                        children: vec![IrNode::new(
                            "s1-t1",
                            IrNodeKind::TextRun {
                                text: "Single canonical IR".to_owned(),
                                style: IrTextStyle::default(),
                            },
                        )],
                    },
                )],
            },
        ));
        doc.push_node(IrNode::new(
            "slide-2",
            IrNodeKind::SlideFrame {
                title: Some("Second Slide".to_owned()),
                subtitle: None,
                options: None,
                children: vec![IrNode::new(
                    "s2-m1",
                    IrNodeKind::MathBlock {
                        tex: r"\sum_{i=1}^n i".to_owned(),
                        numbered: false,
                        environment: None,
                        label: None,
                        omml: None,
                    },
                )],
            },
        ));

        let adapter = CanonicalLayoutAdapter::default();
        let output = adapter
            .layout_with_registry(&doc)
            .expect("beamer layout must succeed");
        assert_eq!(output.display_list.page_count(), 2);
        assert!(output.display_list.pages[0].geometry.is_slide());
        assert!(output.display_list.pages[1].geometry.is_slide());
    }

    #[test]
    fn wrap_text_linear_executes_in_o_w_shaper_calls() {
        let shaper = CountingShaper::new();
        let words: Vec<String> = (0..120).map(|i| format!("word{i}")).collect();
        let paragraph = words.join(" ");

        let lines = wrap_text_linear(&shaper, &paragraph, "Helvetica", 11.0, false, 200.0)
            .expect("wrap_text_linear must succeed");

        assert!(lines.len() > 5);
        // Exactly 1 call for space measurement + 120 calls for the 120 words = 121 calls (strictly O(W)).
        assert_eq!(shaper.call_count(), 121);
        let rejoined: String = lines.join(" ");
        assert_eq!(rejoined, paragraph);
    }

    #[test]
    fn sec07_rejects_nan_and_infinite_coordinates_before_pdf() {
        let mut dl = DisplayList::new("Corrupted", 1);
        let mut page = DisplayPage::new(0, PageGeometry::word_a4());
        page.commands.push(DrawCommand::Line {
            node_id: NodeId(1),
            x1: 10.0,
            y1: f32::NAN,
            x2: 100.0,
            y2: 20.0,
            color: ColorRgba::BLACK,
            width_pt: 1.0,
        });
        dl.pages.push(page);

        let err = validate_display_list_finite(&dl).expect_err("NaN must fail SEC-07");
        assert!(matches!(
            err,
            LayoutAdapterError::NonFiniteCoordinate { field: "y1", .. }
        ));

        let shaper = FallbackMetricsShaper;
        let wrap_err = wrap_text_linear(&shaper, "hello", "Helvetica", 11.0, false, f32::INFINITY)
            .expect_err("Infinite max_width_pt must fail SEC-07");
        assert!(matches!(
            wrap_err,
            LayoutAdapterError::NonFiniteCoordinate {
                field: "max_width_pt",
                ..
            }
        ));
    }
}
