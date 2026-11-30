// SPDX-License-Identifier: Apache-2.0
//! Coordinates in PDF points, with a one-based page and an upper-left origin.
use std::collections::{BTreeMap, BTreeSet};
use std::io::{self, BufRead, BufReader, Read};
use std::ops::Range;

use flate2::read::GzDecoder;

const MAX_DECODED: u64 = 64 * 1024 * 1024;
const PORTABLE_PT_PER_SP: f64 = 72. / (72.27 * 65536.);

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct PdfHighlightRect {
    pub page: u32,
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
}

impl PdfHighlightRect {
    fn right(self) -> f32 {
        self.x + self.width
    }
    fn bottom(self) -> f32 {
        self.y + self.height
    }

    fn intersects(self, other: Self) -> bool {
        self.page == other.page
            && self.x < other.right()
            && self.right() > other.x
            && self.y < other.bottom()
            && self.bottom() > other.y
    }

    fn distance(self, x: f32, y: f32) -> f32 {
        let dx = (self.x - x).max(x - self.right()).max(0.);
        let dy = (self.y - y).max(y - self.bottom()).max(0.);
        dx.hypot(dy)
    }
}

#[derive(Clone, Copy)]
struct Entry {
    tag: u32,
    line: u32,
    column: u32,
    rect: PdfHighlightRect,
    baseline: f32,
    point: bool,
}

struct Page {
    entries: Vec<Entry>,
    // Each bin references the boxes that intersect its vertical range.
    bands: BTreeMap<i32, Vec<usize>>,
}

pub struct SyncTexIndex {
    inputs: BTreeMap<u32, String>,
    pages: BTreeMap<u32, Page>,
    lines: BTreeMap<(u32, u32), Vec<Entry>>,
}

pub struct Match<'a> {
    pub file: &'a str,
    pub line: u32,
    pub column: u32,
    pub last_line: u32,
    pub exact: bool,
    pub rects: Vec<PdfHighlightRect>,
}

const BAND: f32 = 32.;
fn band(y: f32) -> i32 {
    (y / BAND).floor() as i32
}

impl SyncTexIndex {
    pub fn parse(bytes: &[u8]) -> io::Result<Self> {
        let reader: Box<dyn Read> = if bytes.starts_with(&[0x1f, 0x8b]) {
            Box::new(GzDecoder::new(bytes))
        } else {
            Box::new(bytes)
        };
        let entries = BufReader::new(reader.take(MAX_DECODED + 1));
        let invalid = || io::Error::new(io::ErrorKind::InvalidData, "Invalid SyncTeX file");
        let mut inputs = BTreeMap::new();
        let mut records = BTreeMap::<u32, Vec<Entry>>::new();
        let (mut page, mut unit, mut mag, mut x, mut y) = (0, 1., 1000., 0., 0.);
        let (mut post, mut post_mag, mut post_x, mut post_y) = (false, 1., 0., 0.);
        let mut length = 0;
        let mut horizontal = Vec::<f32>::new();
        for row in entries.lines() {
            let row = row?;
            length += row.len() as u64 + 1;
            if length > MAX_DECODED
                || (length == row.len() as u64 + 1 && !row.starts_with("SyncTeX Version:"))
            {
                return Err(invalid());
            }
            if let Some((tag, name)) = row
                .strip_prefix("Input:")
                .and_then(|row| row.split_once(':'))
                && let Ok(tag) = tag.parse()
            {
                inputs.insert(tag, normalize(name));
            } else if let Some(value) = row.strip_prefix("Unit:") {
                unit = number(value).filter(|&n| n > 0.).ok_or_else(invalid)?;
            } else if let Some(value) = row.strip_prefix("Magnification:") {
                let value = number(value).filter(|&n| n > 0.).ok_or_else(invalid)?;
                if post {
                    post_mag = value;
                } else {
                    mag = value;
                }
            } else if let Some(value) = row.strip_prefix("X Offset:") {
                if post {
                    post_x = dimension(value).ok_or_else(invalid)?;
                } else {
                    x = number(value).ok_or_else(invalid)?;
                }
            } else if let Some(value) = row.strip_prefix("Y Offset:") {
                if post {
                    post_y = dimension(value).ok_or_else(invalid)?;
                } else {
                    y = number(value).ok_or_else(invalid)?;
                }
            } else if row.starts_with("Post scriptum:") {
                post = true;
            } else if let Some(value) = row.strip_prefix('{') {
                page = value.parse().unwrap_or(0);
            } else if row.starts_with('}') {
                page = 0;
                horizontal.clear();
            } else if page > 0 {
                let scale = unit * mag / 1000. * PORTABLE_PT_PER_SP;
                match row.as_bytes().first() {
                    Some(b')') => {
                        horizontal.pop();
                    }
                    Some(b'(' | b'h' | b'x' | b'$' | b'g' | b'k') => {
                        let Some(mut item) = entry(&row, page, scale, x, y) else {
                            continue;
                        };
                        match row.as_bytes()[0] {
                            b'(' => horizontal.push(item.rect.x),
                            b'x' | b'$' => {
                                if let Some(cursor) = horizontal.last_mut() {
                                    let end = item.rect.x;
                                    let width = end - *cursor;
                                    if (0.5..=300.).contains(&width) {
                                        item.rect.x = *cursor;
                                        item.rect.width = width;
                                    }
                                    *cursor = end;
                                }
                            }
                            b'h' | b'g' | b'k' => {
                                if let Some(cursor) = horizontal.last_mut() {
                                    *cursor = item.rect.x
                                        + if row.starts_with('h') {
                                            item.rect.width
                                        } else {
                                            0.
                                        };
                                }
                            }
                            _ => unreachable!(),
                        }
                        if !matches!(row.as_bytes()[0], b'g' | b'k')
                            && (item.point || item.rect.height > 1.)
                        {
                            records.entry(page).or_default().push(item);
                        }
                    }
                    _ => {}
                }
            }
        }
        if inputs.is_empty()
            || !(0.01..=100.).contains(&post_mag)
            || post_x.abs() > 32768.
            || post_y.abs() > 32768.
        {
            return Err(invalid());
        }

        let mut pages = BTreeMap::new();
        let mut lines = BTreeMap::<_, Vec<Entry>>::new();
        for (number, mut entries) in records {
            // TeX wraps a row in boxes that can extend to the entire line width.
            let mut baseline_entries = BTreeMap::<i32, Vec<Entry>>::new();
            for entry in &entries {
                baseline_entries
                    .entry(entry.baseline.round() as i32)
                    .or_default()
                    .push(*entry);
            }
            entries.retain(|entry| {
                inputs.contains_key(&entry.tag)
                    && (entry.point
                        || !baseline_entries
                            .get(&(entry.baseline.round() as i32))
                            .is_some_and(|items| {
                                items.iter().take(512).any(|child| {
                                    child.tag == entry.tag
                                        && child.rect.x >= entry.rect.x
                                        && child.rect.right() <= entry.rect.right()
                                        && ((child.point && child.line != entry.line)
                                            || (entry.rect.height <= 24.
                                                && entry.rect.width > 100.
                                                && !child.point
                                                && child.rect.width * 3. < entry.rect.width
                                                && child.line == entry.line))
                                })
                            }))
            });
            let mut bands = BTreeMap::<_, Vec<_>>::new();
            for (index, entry) in entries.iter_mut().enumerate() {
                let scale = post_mag as f32;
                let rect = &mut entry.rect;
                rect.x = rect.x * scale + post_x as f32;
                rect.y = rect.y * scale + post_y as f32;
                rect.width *= scale;
                rect.height *= scale;
                entry.baseline = entry.baseline * scale + post_y as f32;
                let first = band(rect.y);
                for key in first..=band(rect.bottom()).min(first.saturating_add(1024)) {
                    bands.entry(key).or_default().push(index);
                }
                lines
                    .entry((entry.tag, entry.line))
                    .or_default()
                    .push(*entry);
            }
            pages.insert(number, Page { entries, bands });
        }
        Ok(Self {
            inputs,
            pages,
            lines,
        })
    }

    pub fn forward_sync(&self, file: &str, line: u32, column: u32) -> Option<Match<'_>> {
        self.forward_sync_in_block(file, line, column, None)
    }

    pub fn forward_sync_in_block(
        &self,
        file: &str,
        line: u32,
        column: u32,
        block: Option<(u32, u32)>,
    ) -> Option<Match<'_>> {
        let key = normalize(file);
        let (tag, file) = self
            .inputs
            .iter()
            .find(|(_, name)| same_path(name, &key))
            .or_else(|| {
                let mut candidates = self
                    .inputs
                    .iter()
                    .filter(|(_, name)| has_suffix(name, &key) || has_suffix(&key, name));
                let candidate = candidates.next()?;
                candidates.next().is_none().then_some(candidate)
            })?;
        let (resolved, entries) = self
            .lines
            .get(&(*tag, line))
            .map(|entries| (line, entries))
            .or_else(|| {
                let (first, last) = block?;
                self.lines
                    .range((*tag, first)..=(*tag, last))
                    .min_by_key(|((_, at), _)| at.abs_diff(line))
                    .map(|((_, at), entries)| (*at, entries))
            })
            .or_else(|| {
                (1..=3)
                    .flat_map(|delta| [line.checked_sub(delta), line.checked_add(delta)])
                    .flatten()
                    .find_map(|at| self.lines.get(&(*tag, at)).map(|entries| (at, entries)))
            })?;
        let nearest_column = entries
            .iter()
            .filter(|entry| entry.column > 0)
            .map(|entry| entry.column.abs_diff(column))
            .min();
        let candidates: Vec<_> = entries
            .iter()
            .filter(|entry| {
                column == 0
                    || entry.column == 0
                    || nearest_column == Some(entry.column.abs_diff(column))
            })
            .copied()
            .collect();
        Some(Match {
            file,
            line: resolved,
            column,
            last_line: resolved,
            exact: resolved == line,
            rects: paintable(&candidates),
        })
    }

    pub fn reverse_sync(
        &self,
        page: u32,
        x: f32,
        y: f32,
        selection: Option<PdfHighlightRect>,
    ) -> Option<Match<'_>> {
        let sheet = self.pages.get(&page)?;
        let (first, last) = selection.map_or((band(y), band(y)), |rect| {
            (band(rect.y), band(rect.bottom()))
        });
        let candidates: BTreeSet<_> = sheet
            .bands
            .range(first..=last)
            .flat_map(|(_, list)| list.iter().copied())
            .collect();
        let mut hits: Vec<_> = candidates
            .into_iter()
            .filter_map(|index| {
                let entry = sheet.entries[index];
                selection
                    .map_or(entry.rect.distance(x, y) == 0., |rect| {
                        entry.rect.intersects(rect)
                    })
                    .then_some(entry)
            })
            .collect();
        let exact = !hits.is_empty();
        let score = |entry: &Entry| {
            (
                entry.rect.distance(x, y),
                entry.rect.width * entry.rect.height,
                entry.point,
            )
        };
        let compare = |a: &Entry, b: &Entry| {
            let (ad, aa, ap) = score(a);
            let (bd, ba, bp) = score(b);
            ad.total_cmp(&bd)
                .then_with(|| aa.total_cmp(&ba))
                .then_with(|| ap.cmp(&bp))
        };
        let target = if exact {
            *hits.iter().min_by(|a, b| compare(a, b))?
        } else {
            let entry = *sheet.entries.iter().min_by(|a, b| compare(a, b))?;
            if entry.rect.distance(x, y) > 36. {
                return None;
            }
            hits.push(entry);
            entry
        };
        if selection.is_none() {
            hits = sheet
                .entries
                .iter()
                .filter(|entry| {
                    entry.tag == target.tag
                        && entry.line == target.line
                        && (entry.baseline - target.baseline).abs() <= 4.
                })
                .copied()
                .collect();
        } else {
            hits.retain(|entry| entry.tag == target.tag);
        }
        let line = hits.iter().map(|entry| entry.line).min()?;
        let last_line = hits.iter().map(|entry| entry.line).max()?;
        Some(Match {
            file: self.inputs.get(&target.tag)?,
            line,
            column: target.column,
            last_line,
            exact,
            rects: paintable(&hits),
        })
    }

    // The existing visual prose editor needs its baseline samples in Windows DIPs.
    pub(super) fn baseline_samples(
        &self,
        input: &str,
        max_line: u32,
    ) -> impl Iterator<Item = (u32, u32, f32, f32)> + '_ {
        let input = normalize(input);
        self.pages.values().flat_map(move |page| {
            page.entries.iter().filter_map({
                let input = input.clone();
                move |entry| {
                    (entry.line <= max_line && self.matches_file(entry.tag, &input)).then_some((
                        entry.rect.page - 1,
                        entry.line,
                        entry.rect.x * (4. / 3.),
                        entry.baseline * (4. / 3.),
                    ))
                }
            })
        })
    }

    fn matches_file(&self, tag: u32, file: &str) -> bool {
        self.inputs
            .get(&tag)
            .is_some_and(|name| same_path(name, file) || has_suffix(name, file))
    }
}

fn normalize(name: &str) -> String {
    name.trim()
        .replace('\\', "/")
        .trim_start_matches("./")
        .to_owned()
}

fn same_path(left: &str, right: &str) -> bool {
    if cfg!(windows) {
        left.eq_ignore_ascii_case(right)
    } else {
        left == right
    }
}

fn has_suffix(path: &str, tail: &str) -> bool {
    let Some(start) = path.len().checked_sub(tail.len()) else {
        return false;
    };
    start > 0
        && path.as_bytes()[start - 1] == b'/'
        && path
            .get(start..)
            .is_some_and(|suffix| same_path(suffix, tail))
}

pub fn matches_input(file: &str, input: &str) -> bool {
    let (file, input) = (normalize(file), normalize(input));
    same_path(&file, &input) || has_suffix(&file, &input)
}

fn number(value: &str) -> Option<f64> {
    value
        .trim()
        .parse::<f64>()
        .ok()
        .filter(|n| n.is_finite() && n.abs() <= 1e10)
}

fn dimension(value: &str) -> Option<f64> {
    let value = value.trim();
    for (suffix, factor) in [
        ("bp", 1.),
        ("pt", 72. / 72.27),
        ("sp", PORTABLE_PT_PER_SP),
        ("in", 72.),
        ("cm", 72. / 2.54),
        ("mm", 72. / 25.4),
    ] {
        if let Some(value) = value.strip_suffix(suffix) {
            return Some(number(value)? * factor);
        }
    }
    number(value).map(|value| value * PORTABLE_PT_PER_SP)
}

fn entry(row: &str, page: u32, scale: f64, x: f64, y: f64) -> Option<Entry> {
    let kind = *row.as_bytes().first()?;
    if !matches!(kind, b'(' | b'h' | b'x' | b'$' | b'g' | b'k') {
        return None;
    }
    let mut parts = row[1..].split(':');
    let mut link = parts.next()?.split(',');
    let tag = link.next()?.parse().ok()?;
    let line = link.next()?.parse().ok().filter(|&line| line > 0)?;
    let column = link
        .next()
        .and_then(|value| value.parse().ok())
        .unwrap_or(0);
    let mut position = parts.next()?.split(',');
    let px = (number(position.next()?)? + x) * scale;
    let py = (number(position.next()?)? + y) * scale;
    let point = matches!(kind, b'x' | b'$');
    let (width, height, depth) = if point {
        (4., 7., 2.)
    } else if matches!(kind, b'g' | b'k') {
        (0., 0., 0.)
    } else {
        let mut size = parts.next()?.split(',');
        (
            number(size.next()?)? * scale,
            number(size.next()?)? * scale,
            number(size.next()?)? * scale,
        )
    };
    if (!point && kind != b'(' && !matches!(kind, b'g' | b'k') && width.abs() < 0.1)
        || [px, py, width, height, depth]
            .iter()
            .any(|v| v.abs() > 32768.)
    {
        return None;
    }
    let rect = PdfHighlightRect {
        page,
        x: (px + width.min(0.)) as f32,
        y: (py - height.max(0.)) as f32,
        width: width.abs().max(1.) as f32,
        height: (height.max(0.) + depth.max(0.)).max(1.) as f32,
    };
    Some(Entry {
        tag,
        line,
        column,
        rect,
        baseline: py as f32,
        point,
    })
}

fn paintable(entries: &[Entry]) -> Vec<PdfHighlightRect> {
    let boxes: BTreeSet<_> = entries
        .iter()
        .filter(|item| !item.point)
        .map(|item| (item.rect.page, item.tag, item.line))
        .collect();
    let rects: Vec<_> = entries
        .iter()
        .filter(|item| !item.point || !boxes.contains(&(item.rect.page, item.tag, item.line)))
        .map(|item| item.rect)
        .collect();
    merge_adjacent_rects(&rects)
}

pub fn merge_adjacent_rects(rects: &[PdfHighlightRect]) -> Vec<PdfHighlightRect> {
    let mut ordered = rects.to_vec();
    ordered.sort_by(|a, b| {
        a.page
            .cmp(&b.page)
            .then(a.y.total_cmp(&b.y))
            .then(a.x.total_cmp(&b.x))
    });
    let mut merged: Vec<PdfHighlightRect> = Vec::new();
    for rect in ordered {
        if let Some(last) = merged.last_mut()
            && last.page == rect.page
            && (last.y - rect.y).abs() <= 3.5
            && (last.bottom() - rect.bottom()).abs() <= 4.
            && rect.x <= last.right() + 6.
            && last.x <= rect.right() + 6.
        {
            let right = last.right().max(rect.right());
            let bottom = last.bottom().max(rect.bottom());
            last.x = last.x.min(rect.x);
            last.y = last.y.min(rect.y);
            last.width = right - last.x;
            last.height = bottom - last.y;
        } else {
            merged.push(rect);
        }
    }
    merged
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum NodeKind {
    Paragraph,
    Heading,
    MathInline,
    MathBlock,
    Figure,
    Table,
    Citation,
    ListItem,
    Footnote,
    SlideFrame,
}

/// The compiler may be rendering source that the semantic document cannot currently import.
pub fn source_block(
    source: &str,
    line: u32,
    column: u32,
    last_line: u32,
) -> Option<(Range<usize>, NodeKind)> {
    use super::syntax::{argument, commands, environment, group};
    let starts: Vec<_> = std::iter::once(0)
        .chain(source.match_indices('\n').map(|(at, _)| at + 1))
        .collect();
    let first = line.checked_sub(1)? as usize;
    let last = last_line.checked_sub(1)? as usize;
    let start = *starts.get(first)?;
    let end = starts.get(last + 1).map_or(source.len(), |&at| at - 1);
    if start > end {
        return None;
    }
    let at = source[start..end]
        .char_indices()
        .nth(column.saturating_sub(1) as usize)
        .map_or(start, |(i, _)| start + i);
    let contains = |range: &Range<usize>| {
        if column <= 1 {
            range.start < end && range.end > start
        } else {
            range.contains(&at)
        }
    };
    let mut nesting = Vec::new();
    let mut blocks = Vec::new();
    for command in commands(source) {
        let name = command.name.trim_end_matches('*');
        if let Some(env) = environment(source, &command) {
            if name == "begin" {
                nesting.push((env.trim_end_matches('*'), command.span.start));
            } else if let Some(index) = nesting
                .iter()
                .rposition(|(name, _)| *name == env.trim_end_matches('*'))
            {
                let (env, from) = nesting[index];
                nesting.truncate(index);
                let kind = match env {
                    "equation" | "align" | "alignat" | "gather" | "multline" | "displaymath" => {
                        NodeKind::MathBlock
                    }
                    "math" => NodeKind::MathInline,
                    "figure" => NodeKind::Figure,
                    "table" | "tabular" | "tabularx" | "longtable" => NodeKind::Table,
                    "frame" => NodeKind::SlideFrame,
                    _ => continue,
                };
                if let Some(span) = group(source, command.span.end, b'{', b'}') {
                    blocks.push((from..span.end + 1, kind));
                }
            }
            continue;
        }
        let kind = match name {
            "chapter" | "section" | "subsection" | "subsubsection" | "paragraph" => {
                NodeKind::Heading
            }
            "includegraphics" => NodeKind::Figure,
            "cite" | "citep" | "citet" | "autocite" | "textcite" | "parencite" => {
                NodeKind::Citation
            }
            "item" => NodeKind::ListItem,
            "footnote" => NodeKind::Footnote,
            _ => continue,
        };
        if let Some(span) = argument(source, command.span.end) {
            blocks.push((command.span.start..span.end + 1, kind));
        } else if kind == NodeKind::ListItem {
            let end = source[command.span.end..]
                .find('\n')
                .map_or(source.len(), |offset| command.span.end + offset);
            blocks.push((command.span.start..end, kind));
        }
    }
    let best = blocks
        .into_iter()
        .filter(|(range, _)| {
            contains(range) && (first == last || range.start <= start && range.end >= end)
        })
        .min_by_key(|(range, kind)| {
            let priority = match kind {
                NodeKind::Heading
                | NodeKind::MathBlock
                | NodeKind::Figure
                | NodeKind::Table
                | NodeKind::SlideFrame => 0,
                _ => 1,
            };
            (if column <= 1 { priority } else { 0 }, range.len())
        });
    if best.is_some() {
        return best;
    }
    let breaks = |line: &str| {
        let line = line.trim();
        line.is_empty()
            || line.starts_with(r"\begin{")
            || line.starts_with(r"\end{")
            || line.starts_with(r"\section")
    };
    let mut first = first;
    let mut last = last;
    while first > 0 && !breaks(&source[starts[first - 1]..starts[first]]) {
        first -= 1;
    }
    while last + 1 < starts.len()
        && !breaks(&source[starts[last + 1]..starts.get(last + 2).copied().unwrap_or(source.len())])
    {
        last += 1;
    }
    let from = starts[first];
    let to = starts.get(last + 1).copied().unwrap_or(source.len());
    let part = source[from..to].trim_end();
    Some((from..from + part.len(), NodeKind::Paragraph))
}

#[cfg(test)]
mod tests {
    use super::*;
    use flate2::{Compression, write::GzEncoder};
    use std::io::Write;

    fn fixture() -> SyncTexIndex {
        let mut gzip = GzEncoder::new(Vec::new(), Compression::default());
        gzip.write_all(b"SyncTeX Version:1\nInput:1:./main.tex\nInput:2:./chapters/a.tex\nUnit:1\nMagnification:1000\nX Offset:0\nY Offset:0\nContent:\n{1\n(1,8:65782,1315640:657820,197346,65782\n(1,8:789384,1315640:657820,197346,65782\n(2,3:789384,2631280:657820,197346,65782\n}1\n{2\n(1,8:65782,1315640:657820,197346,65782\n}2\nPostamble:\nPost scriptum:\nX Offset:2bp\n").unwrap();
        SyncTexIndex::parse(&gzip.finish().unwrap()).unwrap()
    }

    #[test]
    fn forward_sync_reads_gzip_and_converts_to_pdf_points() {
        let index = fixture();
        let hit = index.forward_sync("main.tex", 9, 1).unwrap();
        assert_eq!(hit.line, 8);
        assert!(!hit.exact);
        assert_eq!(hit.rects.len(), 2);
        assert!((hit.rects[0].x - 3.).abs() < 0.001);
        assert!((hit.rects[0].y - 17.).abs() < 0.001);
    }

    #[test]
    fn reverse_sync_uses_page_and_source_file() {
        let index = fixture();
        let point = index.reverse_sync(1, 16., 39., None).unwrap();
        assert_eq!((point.file, point.line), ("chapters/a.tex", 3));
        let rect = PdfHighlightRect {
            page: 2,
            x: 1.,
            y: 16.,
            width: 24.,
            height: 5.,
        };
        assert_eq!(index.reverse_sync(2, 8., 19., Some(rect)).unwrap().line, 8);
        assert!(index.reverse_sync(2, 200., 200., None).is_none());
    }

    #[test]
    fn merge_adjacent_rects_uses_leftmost_origin_and_keeps_pages_separate() {
        let index = fixture();
        let hit = index.forward_sync("main.tex", 8, 0).unwrap();
        assert_eq!(hit.rects.len(), 2);
        assert!((hit.rects[0].width - 21.).abs() < 0.001);
    }

    #[test]
    fn paragraphs_use_word_records_when_the_enclosing_box_names_the_next_line() {
        let index = SyncTexIndex::parse(b"SyncTeX Version:1\nInput:1:./main.tex\nContent:\n{1\n(1,4:8799518,8865054:22609920,455111,127431\nh1,3:8799518,8865054:983040,0,0\nx1,3:12089066,8865054\ng1,3:12307519,8865054\nx1,3:13654651,8865054\n)\n(1,6:18830283,10306846:2548391,566233,0\nx1,6:19314066,10306846\n)\n}1\n").unwrap();
        assert_eq!(index.reverse_sync(1, 160., 132., None).unwrap().line, 3);
        assert_eq!(
            index
                .forward_sync_in_block("main.tex", 5, 1, Some((4, 6)))
                .unwrap()
                .line,
            6
        );
    }

    #[test]
    fn source_block_preserves_utf8_and_resolves_the_full_environment() {
        let source = "Texto.\n\n\\begin{equation}\né = x\n\\end{equation}\n\nOtro.";
        let (span, kind) = source_block(source, 4, 1, 4).unwrap();
        assert_eq!(kind, NodeKind::MathBlock);
        assert_eq!(&source[span], "\\begin{equation}\né = x\n\\end{equation}");
    }
}
