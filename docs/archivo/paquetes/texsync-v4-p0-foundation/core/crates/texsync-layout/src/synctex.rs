// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Pure-Rust SyncTeX text (`.synctex`) parser and bidirectional search index.
//!
//! Parses standard SyncTeX v1 text streams:
//! - Header metadata (`SyncTeX Version`, `Input:<tag>:<path>`, `Magnification`, `Unit`,
//!   `X Offset`, `Y Offset`)
//! - Page blocks (`{<page>` ... `}<page>`)
//! - Geometry nodes (`h`, `v`, `x`, `k`, `g`) with `(x, y, w, h)` coordinates and
//!   source `(input_tag, line)` mappings
//!
//! Provides bidirectional resolution:
//! - [`SyncTexIndex::forward_search`]: `(file, line) -> Option<SyncTexPdfTarget>`
//! - [`SyncTexIndex::reverse_search`]: `(page, x_pt, y_pt) -> Option<SyncTexSourceTarget>`

use std::collections::BTreeMap;
use std::fmt;

/// TeX scaled points per typographical point (`1 pt = 65536 sp`).
const SCALED_POINTS_PER_PT: f64 = 65_536.0;

/// Maximum line distance tolerated by [`SyncTexIndex::forward_search`] when an
/// exact source line has no direct SyncTeX node.
const FORWARD_NEAREST_LINE_WINDOW: u32 = 2;

/// Kind of SyncTeX geometry record parsed inside a page block.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub enum SyncTexNodeKind {
    /// Horizontal box (`h`)
    HBox,
    /// Vertical box (`v`)
    VBox,
    /// Current / void point (`x`)
    Current,
    /// Kern record (`k`)
    Kern,
    /// Glue record (`g`)
    Glue,
}

/// Parsed SyncTeX node anchored to a PDF page and a source file line.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct SyncTexNode {
    /// Record kind (`h`, `v`, `x`, `k`, `g`).
    pub kind: SyncTexNodeKind,
    /// 1-based PDF page number.
    pub page: u32,
    /// Source file tag referencing `Input:<tag>:<path>`.
    pub input_tag: u32,
    /// 1-based source line number.
    pub line: u32,
    /// Optional 1-based source column number.
    pub column: Option<u32>,
    /// Left X coordinate in PDF points.
    pub x_pt: f64,
    /// Baseline Y coordinate in PDF points (origin at top of page).
    pub y_pt: f64,
    /// Width in PDF points (`0.0` for point/glue nodes).
    pub width_pt: f64,
    /// Height above baseline in PDF points (`0.0` for point/kern/glue nodes).
    pub height_pt: f64,
    /// Depth below baseline in PDF points (`0.0` if omitted).
    pub depth_pt: f64,
}

impl SyncTexNode {
    /// Returns the vertical top edge (`y_pt - height_pt`) in PDF points.
    #[must_use]
    pub fn top_pt(&self) -> f64 {
        self.y_pt - self.height_pt
    }

    /// Returns the vertical bottom edge (`y_pt + depth_pt`) in PDF points.
    #[must_use]
    pub fn bottom_pt(&self) -> f64 {
        self.y_pt + self.depth_pt
    }

    /// Returns the right edge (`x_pt + width_pt`) in PDF points.
    #[must_use]
    pub fn right_pt(&self) -> f64 {
        self.x_pt + self.width_pt
    }

    /// Returns `true` when `(x_pt, y_pt)` lies inside this node's bounding box.
    #[must_use]
    pub fn contains_point(&self, x_pt: f64, y_pt: f64) -> bool {
        let min_x = self.x_pt.min(self.right_pt());
        let max_x = self.x_pt.max(self.right_pt());
        let min_y = self.top_pt().min(self.bottom_pt());
        let max_y = self.top_pt().max(self.bottom_pt());
        x_pt >= min_x && x_pt <= max_x && y_pt >= min_y && y_pt <= max_y
    }

    /// Returns the squared Euclidean distance from `(x_pt, y_pt)` to this node's box.
    #[must_use]
    pub fn distance_sq_to_point(&self, x_pt: f64, y_pt: f64) -> f64 {
        let min_x = self.x_pt.min(self.right_pt());
        let max_x = self.x_pt.max(self.right_pt());
        let min_y = self.top_pt().min(self.bottom_pt());
        let max_y = self.top_pt().max(self.bottom_pt());

        let dx = if x_pt < min_x {
            min_x - x_pt
        } else if x_pt > max_x {
            x_pt - max_x
        } else {
            0.0
        };
        let dy = if y_pt < min_y {
            min_y - y_pt
        } else if y_pt > max_y {
            y_pt - max_y
        } else {
            0.0
        };
        dx * dx + dy * dy
    }

    /// Bounding box area in square points (used to prefer tighter boxes on overlap).
    #[must_use]
    pub fn area_pt_sq(&self) -> f64 {
        self.width_pt.abs() * (self.height_pt + self.depth_pt).abs()
    }
}

/// Forward-search result mapping a source `(file, line)` to a PDF rectangle.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct SyncTexPdfTarget {
    /// 1-based PDF page number.
    pub page: u32,
    /// Left X coordinate in PDF points.
    pub x_pt: f64,
    /// Top Y coordinate in PDF points.
    pub y_pt: f64,
    /// Bounding box width in PDF points.
    pub width_pt: f64,
    /// Bounding box height in PDF points.
    pub height_pt: f64,
    /// Resolved source line that matched (exact or nearest within window).
    pub matched_line: u32,
}

/// Reverse-search result mapping a PDF `(page, x_pt, y_pt)` click back to TeX source.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct SyncTexSourceTarget {
    /// Source file path from the matching `Input:` record.
    pub file: String,
    /// 1-based source line number.
    pub line: u32,
    /// Optional 1-based source column number.
    pub column: Option<u32>,
    /// Euclidean distance in points from the queried point (`0.0` if inside box).
    pub distance_pt: f64,
}

/// Errors produced when parsing a `.synctex` text stream.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SyncTexError {
    /// Input text did not contain a valid `SyncTeX Version:` header.
    MissingHeader,
    /// Header metadata contained an invalid numeric value.
    InvalidHeaderValue {
        /// Header key name.
        field: &'static str,
        /// Raw value text.
        value: String,
    },
}

impl fmt::Display for SyncTexError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::MissingHeader => write!(f, "missing `SyncTeX Version:` header"),
            Self::InvalidHeaderValue { field, value } => {
                write!(f, "invalid SyncTeX header `{field}` value: `{value}`")
            }
        }
    }
}

impl std::error::Error for SyncTexError {}

/// In-memory index of a parsed `.synctex` document supporting forward and reverse search.
#[derive(Debug, Clone, PartialEq)]
pub struct SyncTexIndex {
    /// SyncTeX format version (typically `1`).
    pub version: u32,
    /// Magnification factor (typically `1000`).
    pub magnification: f64,
    /// Unit multiplier (typically `1`).
    pub unit: f64,
    /// Horizontal offset in raw SyncTeX units.
    pub x_offset: f64,
    /// Vertical offset in raw SyncTeX units.
    pub y_offset: f64,
    /// Map from `Input:<tag>` to source file path.
    pub inputs: BTreeMap<u32, String>,
    /// All parsed geometry nodes in page order.
    pub nodes: Vec<SyncTexNode>,
}

impl SyncTexIndex {
    /// Parses a plain-text `.synctex` file into a [`SyncTexIndex`].
    ///
    /// # Errors
    ///
    /// Returns [`SyncTexError::MissingHeader`] if no `SyncTeX Version:` line is found,
    /// or [`SyncTexError::InvalidHeaderValue`] if a numeric header field is malformed.
    pub fn parse(content: &str) -> Result<Self, SyncTexError> {
        let mut version: Option<u32> = None;
        let mut magnification = 1000.0_f64;
        let mut unit = 1.0_f64;
        let mut x_offset = 0.0_f64;
        let mut y_offset = 0.0_f64;
        let mut inputs = BTreeMap::new();
        let mut nodes = Vec::new();

        let mut current_page: Option<u32> = None;
        let mut last_x_raw = 0.0_f64;
        let mut last_y_raw = 0.0_f64;
        let mut in_content = false;

        for raw_line in content.lines() {
            let line = raw_line.trim();
            if line.is_empty() {
                continue;
            }

            if let Some(val) = line.strip_prefix("SyncTeX Version:") {
                let parsed = val.trim().parse::<u32>().map_err(|_| {
                    SyncTexError::InvalidHeaderValue {
                        field: "SyncTeX Version",
                        value: val.trim().to_string(),
                    }
                })?;
                version = Some(parsed);
                continue;
            }

            if let Some(rest) = line.strip_prefix("Input:") {
                if let Some((tag_str, path)) = rest.split_once(':') {
                    if let Ok(tag) = tag_str.trim().parse::<u32>() {
                        inputs.insert(tag, path.trim().to_string());
                    }
                }
                continue;
            }

            if let Some(val) = line.strip_prefix("Magnification:") {
                magnification = val.trim().parse::<f64>().map_err(|_| {
                    SyncTexError::InvalidHeaderValue {
                        field: "Magnification",
                        value: val.trim().to_string(),
                    }
                })?;
                continue;
            }

            if let Some(val) = line.strip_prefix("Unit:") {
                unit = val.trim().parse::<f64>().map_err(|_| {
                    SyncTexError::InvalidHeaderValue {
                        field: "Unit",
                        value: val.trim().to_string(),
                    }
                })?;
                continue;
            }

            if let Some(val) = line.strip_prefix("X Offset:") {
                x_offset = val.trim().parse::<f64>().map_err(|_| {
                    SyncTexError::InvalidHeaderValue {
                        field: "X Offset",
                        value: val.trim().to_string(),
                    }
                })?;
                continue;
            }

            if let Some(val) = line.strip_prefix("Y Offset:") {
                y_offset = val.trim().parse::<f64>().map_err(|_| {
                    SyncTexError::InvalidHeaderValue {
                        field: "Y Offset",
                        value: val.trim().to_string(),
                    }
                })?;
                continue;
            }

            if line == "Content:" {
                in_content = true;
                continue;
            }

            if line == "Postamble:" {
                break;
            }

            // Page start `{<page>`
            if let Some(page_str) = line.strip_prefix('{') {
                if let Ok(page) = page_str.trim().parse::<u32>() {
                    current_page = Some(page);
                    in_content = true;
                }
                continue;
            }

            // Page end `}<page>`
            if line.starts_with('}') {
                current_page = None;
                continue;
            }

            if !in_content {
                continue;
            }

            let Some(page) = current_page else {
                continue;
            };

            let scale = (unit * magnification) / (1000.0 * SCALED_POINTS_PER_PT);
            if let Some(node) = parse_node_line(
                line,
                page,
                scale,
                x_offset,
                y_offset,
                &mut last_x_raw,
                &mut last_y_raw,
            ) {
                nodes.push(node);
            }
        }

        let version = version.ok_or(SyncTexError::MissingHeader)?;
        Ok(Self {
            version,
            magnification,
            unit,
            x_offset,
            y_offset,
            inputs,
            nodes,
        })
    }

    /// Resolves a source `(file, line)` to a PDF target rectangle.
    ///
    /// Prefers exact line matches; if none exist, falls back to the nearest line
    /// within [`FORWARD_NEAREST_LINE_WINDOW`] lines in the same file.
    #[must_use]
    pub fn forward_search(&self, file: &str, line: u32) -> Option<SyncTexPdfTarget> {
        let matching_tags = self.resolve_input_tags(file);
        if matching_tags.is_empty() {
            return None;
        }

        let mut exact: Vec<&SyncTexNode> = self
            .nodes
            .iter()
            .filter(|n| matching_tags.contains(&n.input_tag) && n.line == line)
            .collect();

        let matched_line = if exact.is_empty() {
            // Look for nearest line in the same file within the small tolerance window.
            let best_line = self
                .nodes
                .iter()
                .filter(|n| matching_tags.contains(&n.input_tag))
                .map(|n| (n.line.abs_diff(line), n.line))
                .filter(|&(dist, _)| dist <= FORWARD_NEAREST_LINE_WINDOW)
                .min_by_key(|&(dist, l)| (dist, l))
                .map(|(_, l)| l)?;

            exact = self
                .nodes
                .iter()
                .filter(|n| matching_tags.contains(&n.input_tag) && n.line == best_line)
                .collect();
            best_line
        } else {
            line
        };

        let first = *exact.first()?;
        let page = first.page;

        // Aggregate bounding box across nodes on the primary matched page.
        let mut min_x = f64::INFINITY;
        let mut max_x = f64::NEG_INFINITY;
        let mut min_y = f64::INFINITY;
        let mut max_y = f64::NEG_INFINITY;

        for node in exact.into_iter().filter(|n| n.page == page) {
            min_x = min_x.min(node.x_pt).min(node.right_pt());
            max_x = max_x.max(node.x_pt).max(node.right_pt());
            min_y = min_y.min(node.top_pt()).min(node.bottom_pt());
            max_y = max_y.max(node.top_pt()).max(node.bottom_pt());
        }

        Some(SyncTexPdfTarget {
            page,
            x_pt: min_x,
            y_pt: min_y,
            width_pt: (max_x - min_x).max(0.0),
            height_pt: (max_y - min_y).max(0.0),
            matched_line,
        })
    }

    /// Resolves a PDF click `(page, x_pt, y_pt)` back to the best-matching source file and line.
    ///
    /// Prefers the tightest node whose bounding box contains `(x_pt, y_pt)`; otherwise
    /// selects the node with the smallest Euclidean distance to `(x_pt, y_pt)`.
    #[must_use]
    pub fn reverse_search(
        &self,
        page: u32,
        x_pt: f64,
        y_pt: f64,
    ) -> Option<SyncTexSourceTarget> {
        let mut best_containing: Option<(&SyncTexNode, f64)> = None;
        let mut best_nearest: Option<(&SyncTexNode, f64)> = None;

        for node in self.nodes.iter().filter(|n| n.page == page) {
            if !self.inputs.contains_key(&node.input_tag) {
                continue;
            }
            if node.contains_point(x_pt, y_pt) {
                let area = node.area_pt_sq();
                let replace = match best_containing {
                    None => true,
                    Some((_, best_area)) => area < best_area,
                };
                if replace {
                    best_containing = Some((node, area));
                }
            } else {
                let dist_sq = node.distance_sq_to_point(x_pt, y_pt);
                let replace = match best_nearest {
                    None => true,
                    Some((_, best_dist)) => dist_sq < best_dist,
                };
                if replace {
                    best_nearest = Some((node, dist_sq));
                }
            }
        }

        let (chosen, distance_pt) = if let Some((node, _)) = best_containing {
            (node, 0.0)
        } else {
            let (node, dist_sq) = best_nearest?;
            (node, dist_sq.sqrt())
        };

        let file = self.inputs.get(&chosen.input_tag)?.clone();
        Some(SyncTexSourceTarget {
            file,
            line: chosen.line,
            column: chosen.column,
            distance_pt,
        })
    }

    /// Returns the number of parsed geometry nodes.
    #[must_use]
    pub fn node_count(&self) -> usize {
        self.nodes.len()
    }

    fn resolve_input_tags(&self, query_file: &str) -> Vec<u32> {
        let norm_query = normalize_path(query_file);
        if norm_query.is_empty() {
            return Vec::new();
        }

        // 1. Exact normalized match.
        let exact: Vec<u32> = self
            .inputs
            .iter()
            .filter(|(_, path)| normalize_path(path) == norm_query)
            .map(|(&tag, _)| tag)
            .collect();
        if !exact.is_empty() {
            return exact;
        }

        // 2. Path suffix match (e.g. "sections/intro.tex" matches "/proj/sections/intro.tex").
        let suffix = format!("/{norm_query}");
        let suffix_matches: Vec<u32> = self
            .inputs
            .iter()
            .filter(|(_, path)| {
                let norm = normalize_path(path);
                norm.ends_with(&suffix)
                    || (norm_query.ends_with(&format!("/{norm}")) && !norm.is_empty())
            })
            .map(|(&tag, _)| tag)
            .collect();
        if !suffix_matches.is_empty() {
            return suffix_matches;
        }

        // 3. Basename fallback if query has no directory component.
        if !norm_query.contains('/') {
            return self
                .inputs
                .iter()
                .filter(|(_, path)| {
                    normalize_path(path)
                        .rsplit('/')
                        .next()
                        .is_some_and(|base| base == norm_query)
                })
                .map(|(&tag, _)| tag)
                .collect();
        }

        Vec::new()
    }
}

fn normalize_path(raw: &str) -> String {
    let replaced = raw.trim().replace('\\', "/");
    let mut parts: Vec<&str> = Vec::new();
    for segment in replaced.split('/') {
        match segment {
            "" | "." => {}
            ".." => {
                let _ = parts.pop();
            }
            other => parts.push(other),
        }
    }
    parts.join("/")
}

fn parse_node_line(
    line: &str,
    page: u32,
    scale: f64,
    x_offset: f64,
    y_offset: f64,
    last_x_raw: &mut f64,
    last_y_raw: &mut f64,
) -> Option<SyncTexNode> {
    let mut chars = line.chars();
    let prefix = chars.next()?;
    let kind = match prefix {
        'h' => SyncTexNodeKind::HBox,
        'v' => SyncTexNodeKind::VBox,
        'x' => SyncTexNodeKind::Current,
        'k' => SyncTexNodeKind::Kern,
        'g' => SyncTexNodeKind::Glue,
        _ => return None,
    };

    let body = chars.as_str();
    let mut sections = body.split(':');
    let link_part = sections.next()?;
    let coords_part = sections.next()?;
    let dims_part = sections.next();

    let (input_tag, src_line, column) = parse_link_part(link_part)?;
    let (x_raw, y_raw) = parse_coords_part(coords_part, *last_x_raw, *last_y_raw)?;
    *last_x_raw = x_raw;
    *last_y_raw = y_raw;

    let (w_raw, h_raw, d_raw) = match dims_part {
        Some(dims) => parse_dims_part(dims, kind),
        None => (0.0, 0.0, 0.0),
    };

    Some(SyncTexNode {
        kind,
        page,
        input_tag,
        line: src_line,
        column,
        x_pt: (x_raw + x_offset) * scale,
        y_pt: (y_raw + y_offset) * scale,
        width_pt: w_raw * scale,
        height_pt: h_raw * scale,
        depth_pt: d_raw * scale,
    })
}

fn parse_link_part(part: &str) -> Option<(u32, u32, Option<u32>)> {
    let mut nums = part.split(',');
    let tag = nums.next()?.trim().parse::<u32>().ok()?;
    let line = nums.next()?.trim().parse::<u32>().ok()?;
    let col = nums.next().and_then(|c| c.trim().parse::<u32>().ok());
    Some((tag, line, col))
}

fn parse_coords_part(part: &str, prev_x: f64, prev_y: f64) -> Option<(f64, f64)> {
    let (x_str, y_str) = part.split_once(',')?;
    let x = parse_coord_value(x_str.trim(), prev_x)?;
    let y = parse_coord_value(y_str.trim(), prev_y)?;
    Some((x, y))
}

fn parse_coord_value(token: &str, prev: f64) -> Option<f64> {
    if token == "=" {
        Some(prev)
    } else {
        token.parse::<f64>().ok()
    }
}

fn parse_dims_part(part: &str, kind: SyncTexNodeKind) -> (f64, f64, f64) {
    let mut nums = part.split(',');
    let w = nums
        .next()
        .and_then(|s| s.trim().parse::<f64>().ok())
        .unwrap_or(0.0);
    if kind == SyncTexNodeKind::Kern {
        return (w, 0.0, 0.0);
    }
    let h = nums
        .next()
        .and_then(|s| s.trim().parse::<f64>().ok())
        .unwrap_or(0.0);
    let d = nums
        .next()
        .and_then(|s| s.trim().parse::<f64>().ok())
        .unwrap_or(0.0);
    (w, h, d)
}

#[cfg(test)]
mod tests {
    use super::*;

    // Realistic SyncTeX v1 fixture using standard scaled points (1 pt = 65536 sp):
    // - 72 pt  = 4_718_592 sp
    // - 100 pt = 6_553_600 sp
    // - 200 pt = 13_107_200 sp
    // - 12 pt  = 786_432 sp
    // - 3 pt   = 196_608 sp
    // - 150 pt = 9_830_400 sp
    // - 300 pt = 19_660_800 sp
    const REAL_SYNCTEX_FIXTURE: &str = "\
SyncTeX Version:1
Input:1:/workspace/paper/main.tex
Input:2:/workspace/paper/sections/intro.tex
Output:main.pdf
Magnification:1000
Unit:1
X Offset:0
Y Offset:0
Content:
!120
{1
[1,10:4718592,6553600:19660800,786432,196608
h1,12:4718592,6553600:13107200,786432,196608
x1,12,5:4718592,6553600
k1,12:17825792,=:655360
g1,12:18481152,=
v2,24:4718592,13107200:19660800,1572864,0
h2,25:4718592,13107200:9830400,786432,196608
]
}1
{2
h2,40:4718592,6553600:13107200,786432,196608
x2,42:4718592,9830400
}2
Postamble:
Count:8
";

    fn approx_eq(a: f64, b: f64) -> bool {
        (a - b).abs() < 1e-6
    }

    #[test]
    fn parses_header_inputs_pages_and_all_five_node_kinds() {
        let index = SyncTexIndex::parse(REAL_SYNCTEX_FIXTURE).expect("fixture must parse");

        assert_eq!(index.version, 1);
        assert_eq!(index.inputs.len(), 2);
        assert_eq!(
            index.inputs.get(&1).map(String::as_str),
            Some("/workspace/paper/main.tex")
        );
        assert_eq!(
            index.inputs.get(&2).map(String::as_str),
            Some("/workspace/paper/sections/intro.tex")
        );
        assert_eq!(index.node_count(), 8);

        // Verify all 5 required node kinds are captured.
        assert!(index.nodes.iter().any(|n| n.kind == SyncTexNodeKind::HBox));
        assert!(index.nodes.iter().any(|n| n.kind == SyncTexNodeKind::VBox));
        assert!(index.nodes.iter().any(|n| n.kind == SyncTexNodeKind::Current));
        assert!(index.nodes.iter().any(|n| n.kind == SyncTexNodeKind::Kern));
        assert!(index.nodes.iter().any(|n| n.kind == SyncTexNodeKind::Glue));

        // Verify repeated '=' Y coordinate resolution on kern node (line 12).
        let kern = index
            .nodes
            .iter()
            .find(|n| n.kind == SyncTexNodeKind::Kern)
            .expect("kern node must exist");
        assert!(approx_eq(kern.y_pt, 100.0));
        assert!(approx_eq(kern.width_pt, 10.0));
    }

    #[test]
    fn forward_search_resolves_exact_and_relative_paths() {
        let index = SyncTexIndex::parse(REAL_SYNCTEX_FIXTURE).expect("fixture must parse");

        // Exact path on page 1, line 12 (h + x + k + g nodes aggregate x in [72, 282]).
        let target = index
            .forward_search("/workspace/paper/main.tex", 12)
            .expect("main.tex line 12 must resolve");
        assert_eq!(target.page, 1);
        assert_eq!(target.matched_line, 12);
        assert!(approx_eq(target.x_pt, 72.0));
        assert!(approx_eq(target.y_pt, 88.0)); // baseline 100 - height 12
        assert!(approx_eq(target.width_pt, 210.0)); // 282 - 72
        assert!(approx_eq(target.height_pt, 15.0)); // height 12 + depth 3

        // Relative Windows-style path on page 2, line 40.
        let p2 = index
            .forward_search("sections\\intro.tex", 40)
            .expect("relative path must resolve");
        assert_eq!(p2.page, 2);
        assert_eq!(p2.matched_line, 40);
        assert!(approx_eq(p2.x_pt, 72.0));
        assert!(approx_eq(p2.width_pt, 200.0));

        // Nearest-line fallback within +/-2 lines (line 41 -> line 40).
        let near = index
            .forward_search("intro.tex", 41)
            .expect("nearby line should resolve");
        assert_eq!(near.page, 2);
        assert_eq!(near.matched_line, 40);

        // Far-away line returns None.
        assert!(index.forward_search("intro.tex", 999).is_none());
        // Unknown file returns None.
        assert!(index.forward_search("nonexistent.tex", 12).is_none());
    }

    #[test]
    fn reverse_search_prefers_tightest_containing_box_and_handles_nearest() {
        let index = SyncTexIndex::parse(REAL_SYNCTEX_FIXTURE).expect("fixture must parse");

        // Click at (120, 195) on page 1 lies inside both v(line 24, w=300, h=24)
        // and h(line 25, w=150, h=12, d=3). Tightest box is line 25.
        let hit = index
            .reverse_search(1, 120.0, 195.0)
            .expect("click inside box must match");
        assert_eq!(hit.file, "/workspace/paper/sections/intro.tex");
        assert_eq!(hit.line, 25);
        assert!(approx_eq(hit.distance_pt, 0.0));

        // Click at (250, 180) on page 1 lies only inside v(line 24, w=300, y in [176, 200]).
        let outer = index
            .reverse_search(1, 250.0, 180.0)
            .expect("click in outer vbox must match line 24");
        assert_eq!(outer.line, 24);
        assert!(approx_eq(outer.distance_pt, 0.0));

        // Click slightly outside page 2 line 42 point (72, 150) -> nearest match.
        let nearest = index
            .reverse_search(2, 75.0, 154.0)
            .expect("nearest node on page 2 must match");
        assert_eq!(nearest.file, "/workspace/paper/sections/intro.tex");
        assert_eq!(nearest.line, 42);
        assert!(approx_eq(nearest.distance_pt, 5.0));

        // Empty/non-existent page returns None.
        assert!(index.reverse_search(99, 72.0, 100.0).is_none());
    }

    #[test]
    fn parse_rejects_missing_header() {
        let err = SyncTexIndex::parse("Input:1:main.tex\n{1\n}1")
            .expect_err("missing SyncTeX Version header must fail");
        assert_eq!(err, SyncTexError::MissingHeader);
    }
}
