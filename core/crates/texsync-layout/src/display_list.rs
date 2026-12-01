// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Core vector display list primitives, dynamic page geometry, and hit-testing.

use std::fmt;

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

/// Stable identifier linking rendered commands back to their originating IR node.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct NodeId(pub u64);

impl fmt::Display for NodeId {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "node#{}", self.0)
    }
}

/// 8-bit sRGBA color value.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct ColorRgba {
    pub r: u8,
    pub g: u8,
    pub b: u8,
    pub a: u8,
}

impl ColorRgba {
    pub const BLACK: Self = Self { r: 20, g: 20, b: 24, a: 255 };
    pub const WHITE: Self = Self { r: 255, g: 255, b: 255, a: 255 };
    pub const MUTED_GRAY: Self = Self { r: 100, g: 108, b: 120, a: 255 };
    pub const LIGHT_BORDER: Self = Self { r: 210, g: 216, b: 224, a: 255 };
    pub const SOFT_SURFACE: Self = Self { r: 245, g: 247, b: 250, a: 255 };
    pub const ACCENT_BLUE: Self = Self { r: 26, g: 115, b: 232, a: 255 };

    /// Converts RGB channels into normalized `[0.0, 1.0]` PDF color components.
    #[must_use]
    pub fn to_pdf_rgb(self) -> (f32, f32, f32) {
        (
            f32::from(self.r) / 255.0,
            f32::from(self.g) / 255.0,
            f32::from(self.b) / 255.0,
        )
    }
}

/// Axis-aligned rectangle in top-left page points (`pt`, 1 pt = 1/72 inch).
#[derive(Debug, Clone, Copy, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct RectF {
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
}

impl RectF {
    #[must_use]
    pub const fn new(x: f32, y: f32, width: f32, height: f32) -> Self {
        Self { x, y, width, height }
    }

    #[must_use]
    pub fn right(self) -> f32 {
        self.x + self.width
    }

    #[must_use]
    pub fn bottom(self) -> f32 {
        self.y + self.height
    }

    /// Returns `true` if point `(px, py)` lies inside or on the boundary of the rectangle.
    #[must_use]
    pub fn contains(self, px: f32, py: f32) -> bool {
        px >= self.x && px <= self.right() && py >= self.y && py <= self.bottom()
    }
}

/// Page margins in points (`pt`).
#[derive(Debug, Clone, Copy, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct Margins {
    pub top: f32,
    pub right: f32,
    pub bottom: f32,
    pub left: f32,
}

impl Margins {
    #[must_use]
    pub const fn uniform(pt: f32) -> Self {
        Self { top: pt, right: pt, bottom: pt, left: pt }
    }

    /// Standard 1-inch (72 pt) Word document margins.
    #[must_use]
    pub const fn word_normal() -> Self {
        Self::uniform(72.0)
    }

    /// Narrow 0.5-inch (36 pt) Word document margins.
    #[must_use]
    pub const fn word_narrow() -> Self {
        Self::uniform(36.0)
    }

    /// Default presentation slide margins (40 pt horizontal, 32 pt vertical).
    #[must_use]
    pub const fn slide_default() -> Self {
        Self { top: 32.0, right: 40.0, bottom: 32.0, left: 40.0 }
    }
}

/// Supported standard and custom page presets.
#[derive(Debug, Clone, Copy, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum PagePreset {
    /// ISO A4 portrait (`595.28 x 841.89 pt`).
    WordA4,
    /// US Letter portrait (`612.0 x 792.0 pt`).
    WordLetter,
    /// PowerPoint Widescreen 16:9 (`13.333 x 7.5 in` = `960.0 x 540.0 pt`).
    PowerPoint16x9Wide,
    /// PowerPoint Standard 16:9 (`10.0 x 5.625 in` = `720.0 x 405.0 pt`).
    PowerPoint16x9Standard,
    /// Arbitrary custom dimensions in points.
    Custom { width_pt: f32, height_pt: f32 },
}

/// Dynamic page dimensions, margins, and header/footer regions in points.
#[derive(Debug, Clone, Copy, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct PageGeometry {
    pub preset: PagePreset,
    pub width_pt: f32,
    pub height_pt: f32,
    pub margins: Margins,
    pub header_height_pt: f32,
    pub footer_height_pt: f32,
}

impl PageGeometry {
    #[must_use]
    pub const fn word_a4() -> Self {
        Self::word_a4_with_margins(Margins::word_normal())
    }

    #[must_use]
    pub const fn word_a4_with_margins(margins: Margins) -> Self {
        Self {
            preset: PagePreset::WordA4,
            width_pt: 595.28,
            height_pt: 841.89,
            margins,
            header_height_pt: 24.0,
            footer_height_pt: 24.0,
        }
    }

    #[must_use]
    pub const fn word_letter() -> Self {
        Self::word_letter_with_margins(Margins::word_normal())
    }

    #[must_use]
    pub const fn word_letter_with_margins(margins: Margins) -> Self {
        Self {
            preset: PagePreset::WordLetter,
            width_pt: 612.0,
            height_pt: 792.0,
            margins,
            header_height_pt: 24.0,
            footer_height_pt: 24.0,
        }
    }

    /// PowerPoint 16:9 widescreen (`960 x 540 pt`).
    #[must_use]
    pub const fn powerpoint_16_9_960() -> Self {
        Self {
            preset: PagePreset::PowerPoint16x9Wide,
            width_pt: 960.0,
            height_pt: 540.0,
            margins: Margins::slide_default(),
            header_height_pt: 0.0,
            footer_height_pt: 20.0,
        }
    }

    /// PowerPoint 16:9 compact (`720 x 405 pt`).
    #[must_use]
    pub const fn powerpoint_16_9_720() -> Self {
        Self {
            preset: PagePreset::PowerPoint16x9Standard,
            width_pt: 720.0,
            height_pt: 405.0,
            margins: Margins::slide_default(),
            header_height_pt: 0.0,
            footer_height_pt: 18.0,
        }
    }

    #[must_use]
    pub const fn custom(width_pt: f32, height_pt: f32, margins: Margins) -> Self {
        Self {
            preset: PagePreset::Custom { width_pt, height_pt },
            width_pt,
            height_pt,
            margins,
            header_height_pt: 0.0,
            footer_height_pt: 0.0,
        }
    }

    /// Returns `true` when this geometry represents a presentation slide.
    #[must_use]
    pub const fn is_slide(&self) -> bool {
        matches!(
            self.preset,
            PagePreset::PowerPoint16x9Wide | PagePreset::PowerPoint16x9Standard
        )
    }

    /// Computes the writable content area inside the page margins.
    #[must_use]
    pub fn content_rect(&self) -> RectF {
        let width = (self.width_pt - self.margins.left - self.margins.right).max(1.0);
        let height = (self.height_pt - self.margins.top - self.margins.bottom).max(1.0);
        RectF::new(self.margins.left, self.margins.top, width, height)
    }
}

/// A shaped glyph positioned relative to its parent [`DrawCommand::GlyphRun`].
#[derive(Debug, Clone, Copy, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct PositionedGlyph {
    pub glyph_id: u32,
    pub cluster: u32,
    pub x_advance: f32,
    pub y_advance: f32,
    pub x_offset: f32,
    pub y_offset: f32,
}

/// Atomic vector draw command emitted by the layout engine.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum DrawCommand {
    GlyphRun {
        node_id: NodeId,
        text: String,
        font_family: String,
        font_size_pt: f32,
        bold: bool,
        italic: bool,
        color: ColorRgba,
        origin_x: f32,
        origin_y: f32,
        bounds: RectF,
        glyphs: Vec<PositionedGlyph>,
    },
    Rect {
        node_id: NodeId,
        rect: RectF,
        fill: Option<ColorRgba>,
        stroke: Option<ColorRgba>,
        stroke_width_pt: f32,
        corner_radius_pt: f32,
    },
    Line {
        node_id: NodeId,
        x1: f32,
        y1: f32,
        x2: f32,
        y2: f32,
        color: ColorRgba,
        width_pt: f32,
    },
    Image {
        node_id: NodeId,
        asset_uri: String,
        bounds: RectF,
        alt_text: String,
        opacity: f32,
    },
    SvgPayload {
        node_id: NodeId,
        svg_markup: String,
        bounds: RectF,
    },
    MathBox {
        node_id: NodeId,
        latex_source: String,
        omml_preview: Option<String>,
        display_mode: bool,
        bounds: RectF,
        font_size_pt: f32,
        color: ColorRgba,
    },
}

impl DrawCommand {
    /// Returns the IR [`NodeId`] associated with this command.
    #[must_use]
    pub const fn node_id(&self) -> NodeId {
        match self {
            Self::GlyphRun { node_id, .. }
            | Self::Rect { node_id, .. }
            | Self::Line { node_id, .. }
            | Self::Image { node_id, .. }
            | Self::SvgPayload { node_id, .. }
            | Self::MathBox { node_id, .. } => *node_id,
        }
    }

    /// Returns the axis-aligned bounding box used for culling and hit-testing.
    #[must_use]
    pub fn bounds(&self) -> RectF {
        match self {
            Self::GlyphRun { bounds, .. }
            | Self::Image { bounds, .. }
            | Self::SvgPayload { bounds, .. }
            | Self::MathBox { bounds, .. } => *bounds,
            Self::Rect { rect, .. } => *rect,
            Self::Line { x1, y1, x2, y2, width_pt, .. } => {
                let half = (*width_pt * 0.5).max(1.5);
                let min_x = x1.min(*x2) - half;
                let min_y = y1.min(*y2) - half;
                let max_x = x1.max(*x2) + half;
                let max_y = y1.max(*y2) + half;
                RectF::new(min_x, min_y, max_x - min_x, max_y - min_y)
            }
        }
    }
}

/// A single rendered page or slide in a [`DisplayList`].
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct DisplayPage {
    pub page_index: usize,
    pub geometry: PageGeometry,
    pub commands: Vec<DrawCommand>,
}

impl DisplayPage {
    #[must_use]
    pub fn new(page_index: usize, geometry: PageGeometry) -> Self {
        Self {
            page_index,
            geometry,
            commands: Vec::new(),
        }
    }

    /// Performs top-down z-order hit-testing against all draw commands on this page.
    #[must_use]
    pub fn hit_test(&self, x: f32, y: f32) -> Option<NodeId> {
        self.commands
            .iter()
            .rev()
            .find(|cmd| cmd.bounds().contains(x, y))
            .map(DrawCommand::node_id)
    }
}

/// Complete page-oriented vector output of the layout engine.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct DisplayList {
    pub document_title: String,
    pub pages: Vec<DisplayPage>,
    pub revision: u64,
}

impl DisplayList {
    #[must_use]
    pub fn new(document_title: impl Into<String>, revision: u64) -> Self {
        Self {
            document_title: document_title.into(),
            pages: Vec::new(),
            revision,
        }
    }

    /// Performs hit-testing on a specific page index at coordinates `(x, y)` in points.
    #[must_use]
    pub fn hit_test(&self, page: usize, x: f32, y: f32) -> Option<NodeId> {
        self.pages.get(page)?.hit_test(x, y)
    }

    #[must_use]
    pub fn page_count(&self) -> usize {
        self.pages.len()
    }

    #[must_use]
    pub fn total_commands(&self) -> usize {
        self.pages.iter().map(|p| p.commands.len()).sum()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn page_geometries_match_standard_dimensions() {
        let a4 = PageGeometry::word_a4();
        assert!((a4.width_pt - 595.28).abs() < 0.01);
        assert!((a4.height_pt - 841.89).abs() < 0.01);
        assert!(!a4.is_slide());

        let letter = PageGeometry::word_letter();
        assert!((letter.width_pt - 612.0).abs() < 0.01);
        assert!((letter.height_pt - 792.0).abs() < 0.01);

        let wide = PageGeometry::powerpoint_16_9_960();
        assert!((wide.width_pt - 960.0).abs() < 0.01);
        assert!((wide.height_pt - 540.0).abs() < 0.01);
        assert!(wide.is_slide());

        let compact = PageGeometry::powerpoint_16_9_720();
        assert!((compact.width_pt - 720.0).abs() < 0.01);
        assert!((compact.height_pt - 405.0).abs() < 0.01);
        assert!(compact.is_slide());
    }

    #[test]
    fn hit_test_respects_z_order_and_bounds() {
        let mut dl = DisplayList::new("Hit Test", 1);
        let mut page = DisplayPage::new(0, PageGeometry::word_a4());

        page.commands.push(DrawCommand::Rect {
            node_id: NodeId(10),
            rect: RectF::new(50.0, 50.0, 200.0, 100.0),
            fill: Some(ColorRgba::SOFT_SURFACE),
            stroke: None,
            stroke_width_pt: 0.0,
            corner_radius_pt: 4.0,
        });
        page.commands.push(DrawCommand::MathBox {
            node_id: NodeId(20),
            latex_source: "E = mc^2".to_owned(),
            omml_preview: None,
            display_mode: true,
            bounds: RectF::new(80.0, 70.0, 120.0, 40.0),
            font_size_pt: 14.0,
            color: ColorRgba::BLACK,
        });
        dl.pages.push(page);

        // Inside overlapping region: top-most command (MathBox, NodeId(20)) wins.
        assert_eq!(dl.hit_test(0, 100.0, 85.0), Some(NodeId(20)));
        // Inside background Rect only: NodeId(10) wins.
        assert_eq!(dl.hit_test(0, 55.0, 55.0), Some(NodeId(10)));
        // Outside all commands or invalid page index: None.
        assert_eq!(dl.hit_test(0, 10.0, 10.0), None);
        assert_eq!(dl.hit_test(9, 100.0, 85.0), None);
    }
}
