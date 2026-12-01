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

//! Incremental LaTeX lexer, parser, and diff-based patch engine.
//!
//! Runs out of the box in pure Rust (`std` only) and optionally integrates
//! `tree-sitter` + `tree-sitter-latex` behind the `tree-sitter` Cargo feature.

use std::fmt;

use texsync_ir::{
    DocumentMode, IrDocument, IrNode, IrNodeKind, RawTex, SpanAnchor, TextStyle,
};

/// A single byte-range text replacement applied to the LaTeX source buffer.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TextEdit {
    /// Inclusive UTF-8 byte offset where the replacement begins.
    pub start_byte: usize,
    /// Exclusive UTF-8 byte offset where the replaced range ends in the old buffer.
    pub old_end_byte: usize,
    /// Replacement UTF-8 text.
    pub new_text: String,
}

impl TextEdit {
    /// Creates a new [`TextEdit`].
    #[must_use]
    pub fn new(start_byte: usize, old_end_byte: usize, new_text: impl Into<String>) -> Self {
        Self {
            start_byte,
            old_end_byte,
            new_text: new_text.into(),
        }
    }

    /// Creates a pure insertion at `offset`.
    #[must_use]
    pub fn insertion(offset: usize, text: impl Into<String>) -> Self {
        Self::new(offset, offset, text)
    }

    /// Creates a pure deletion of `[start, end)`.
    #[must_use]
    pub fn deletion(start: usize, end: usize) -> Self {
        Self::new(start, end, String::new())
    }

    /// Signed change in byte length caused by this edit.
    #[must_use]
    pub fn byte_delta(&self) -> isize {
        let removed = self.old_end_byte.saturating_sub(self.start_byte) as isize;
        let inserted = self.new_text.len() as isize;
        inserted - removed
    }
}

/// Structural IR patch operation emitted by [`IncrementalLatexEngine::apply_edit`].
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum PatchOp {
    /// Document mode or `\documentclass` options changed.
    UpdateMode {
        mode: DocumentMode,
        class_options: Vec<String>,
    },
    /// Verbatim preamble commands changed.
    UpdatePreamble { preamble: Vec<RawTex> },
    /// A new top-level IR node was inserted at `index`.
    Insert { index: usize, node: IrNode },
    /// The top-level IR node at `index` was replaced.
    Replace { index: usize, node: IrNode },
    /// The top-level IR node at `index` was removed.
    Remove { index: usize, node_id: String },
}

/// Result of applying a [`TextEdit`] incrementally to [`IncrementalLatexEngine`].
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct IncrementalPatch {
    /// New logical revision after applying the edit.
    pub revision: u64,
    /// Original text edit that produced this patch.
    pub edit: TextEdit,
    /// Span in the updated source buffer that was reparsed.
    pub reparsed_range: SpanAnchor,
    /// Ordered list of IR mutations needed to synchronize downstream views.
    pub ops: Vec<PatchOp>,
    /// `true` when the optional `tree-sitter` incremental CST backend was active.
    pub used_tree_sitter: bool,
}

impl IncrementalPatch {
    /// Returns `true` when no IR-level changes occurred.
    #[must_use]
    pub fn is_empty(&self) -> bool {
        self.ops.is_empty()
    }
}

/// Errors returned when applying invalid edits to [`IncrementalLatexEngine`].
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ParseError {
    /// `start_byte > old_end_byte` or `old_end_byte > source.len()`.
    EditOutOfBounds {
        start_byte: usize,
        old_end_byte: usize,
        source_len: usize,
    },
    /// `start_byte` or `old_end_byte` does not lie on a UTF-8 character boundary.
    InvalidUtf8Boundary { offset: usize },
}

impl fmt::Display for ParseError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::EditOutOfBounds {
                start_byte,
                old_end_byte,
                source_len,
            } => write!(
                f,
                "edit range [{start_byte}, {old_end_byte}) is out of bounds for source length {source_len}"
            ),
            Self::InvalidUtf8Boundary { offset } => {
                write!(f, "byte offset {offset} is not on a UTF-8 char boundary")
            }
        }
    }
}

impl std::error::Error for ParseError {}

/// Incremental LaTeX parsing engine maintaining the source buffer, IR document,
/// and optional `tree-sitter-latex` syntax tree.
pub struct IncrementalLatexEngine {
    source: String,
    document: IrDocument,
    revision: u64,
    #[cfg(feature = "tree-sitter")]
    ts_parser: tree_sitter::Parser,
    #[cfg(feature = "tree-sitter")]
    ts_tree: Option<tree_sitter::Tree>,
}

impl fmt::Debug for IncrementalLatexEngine {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("IncrementalLatexEngine")
            .field("source_len", &self.source.len())
            .field("document_id", &self.document.id)
            .field("revision", &self.revision)
            .finish()
    }
}

impl IncrementalLatexEngine {
    /// Initializes an incremental engine by parsing `source` into an [`IrDocument`].
    #[must_use]
    pub fn new(doc_id: impl Into<String>, source: impl Into<String>) -> Self {
        let doc_id = doc_id.into();
        let source = source.into();
        let document = Self::parse_full(&doc_id, &source);

        #[cfg(feature = "tree-sitter")]
        let (ts_parser, ts_tree) = {
            let mut parser = tree_sitter::Parser::new();
            let _ = parser.set_language(&tree_sitter_latex::LANGUAGE.into());
            let tree = parser.parse(&source, None);
            (parser, tree)
        };

        Self {
            source,
            document,
            revision: 0,
            #[cfg(feature = "tree-sitter")]
            ts_parser,
            #[cfg(feature = "tree-sitter")]
            ts_tree,
        }
    }

    /// Parses a complete LaTeX source string into a lossless [`IrDocument`].
    #[must_use]
    pub fn parse_full(doc_id: impl Into<String>, source: &str) -> IrDocument {
        let mut parser = PureLatexParser::new(doc_id.into(), source);
        parser.parse_document()
    }

    /// Returns the current LaTeX source buffer.
    #[must_use]
    pub fn source(&self) -> &str {
        &self.source
    }

    /// Returns the current lossless [`IrDocument`].
    #[must_use]
    pub fn document(&self) -> &IrDocument {
        &self.document
    }

    /// Returns the current logical revision counter.
    #[must_use]
    pub const fn revision(&self) -> u64 {
        self.revision
    }

    /// Applies a [`TextEdit`] incrementally, updating the internal source buffer,
    /// optional `tree-sitter` tree, and [`IrDocument`], returning the minimal [`IncrementalPatch`].
    pub fn apply_edit(&mut self, edit: TextEdit) -> Result<IncrementalPatch, ParseError> {
        let source_len = self.source.len();
        if edit.start_byte > edit.old_end_byte || edit.old_end_byte > source_len {
            return Err(ParseError::EditOutOfBounds {
                start_byte: edit.start_byte,
                old_end_byte: edit.old_end_byte,
                source_len,
            });
        }
        if !self.source.is_char_boundary(edit.start_byte) {
            return Err(ParseError::InvalidUtf8Boundary {
                offset: edit.start_byte,
            });
        }
        if !self.source.is_char_boundary(edit.old_end_byte) {
            return Err(ParseError::InvalidUtf8Boundary {
                offset: edit.old_end_byte,
            });
        }

        let old_index = LineIndex::new(&self.source);
        let new_end_byte = edit.start_byte + edit.new_text.len();

        #[cfg(feature = "tree-sitter")]
        let ts_input_edit = {
            let start_position = old_index.ts_point(edit.start_byte);
            let old_end_position = old_index.ts_point(edit.old_end_byte);
            (start_position, old_end_position)
        };

        // Mutate the source buffer in place.
        self.source
            .replace_range(edit.start_byte..edit.old_end_byte, &edit.new_text);

        let new_index = LineIndex::new(&self.source);

        #[cfg(feature = "tree-sitter")]
        let used_tree_sitter = {
            let new_end_position = new_index.ts_point(new_end_byte);
            let input_edit = tree_sitter::InputEdit {
                start_byte: edit.start_byte,
                old_end_byte: edit.old_end_byte,
                new_end_byte,
                start_position: ts_input_edit.0,
                old_end_position: ts_input_edit.1,
                new_end_position,
            };
            if let Some(tree) = &mut self.ts_tree {
                tree.edit(&input_edit);
            }
            self.ts_tree = self.ts_parser.parse(&self.source, self.ts_tree.as_ref());
            self.ts_tree.is_some()
        };

        #[cfg(not(feature = "tree-sitter"))]
        let used_tree_sitter = {
            let _ = old_index;
            false
        };

        let mut next_doc = Self::parse_full(&self.document.id, &self.source);
        let delta = edit.byte_delta();

        // Preserve stable node IDs for nodes outside the edited span that stayed structurally equal.
        preserve_unchanged_node_ids(&self.document.nodes, &mut next_doc.nodes, &edit, delta);

        let ops = diff_documents(&self.document, &next_doc);

        self.revision = self.revision.saturating_add(1);
        next_doc.manifest.revision = self.revision;
        next_doc.refresh_manifest();
        self.document = next_doc;

        let reparsed_range = new_index.span(edit.start_byte, new_end_byte.min(self.source.len()));

        Ok(IncrementalPatch {
            revision: self.revision,
            edit,
            reparsed_range,
            ops,
            used_tree_sitter,
        })
    }
}

fn preserve_unchanged_node_ids(
    old_nodes: &[IrNode],
    new_nodes: &mut [IrNode],
    edit: &TextEdit,
    delta: isize,
) {
    for old_node in old_nodes {
        let Some(old_span) = old_node.span else {
            continue;
        };
        if old_span.end <= edit.start_byte {
            if let Some(matched) = new_nodes
                .iter_mut()
                .find(|n| n.span == Some(old_span) && n.kind == old_node.kind)
            {
                matched.id = old_node.id.clone();
            }
        } else if old_span.start >= edit.old_end_byte {
            let shifted = old_span.shifted(delta);
            if let Some(matched) = new_nodes
                .iter_mut()
                .find(|n| {
                    n.span
                        .is_some_and(|s| s.start == shifted.start && s.end == shifted.end)
                        && n.kind == old_node.kind
                })
            {
                matched.id = old_node.id.clone();
            }
        }
    }
}

fn diff_documents(old_doc: &IrDocument, new_doc: &IrDocument) -> Vec<PatchOp> {
    let mut ops = Vec::new();
    if old_doc.mode != new_doc.mode || old_doc.class_options != new_doc.class_options {
        ops.push(PatchOp::UpdateMode {
            mode: new_doc.mode,
            class_options: new_doc.class_options.clone(),
        });
    }
    if old_doc.preamble != new_doc.preamble {
        ops.push(PatchOp::UpdatePreamble {
            preamble: new_doc.preamble.clone(),
        });
    }

    let common_len = old_doc.nodes.len().min(new_doc.nodes.len());
    for idx in 0..common_len {
        if old_doc.nodes[idx].kind != new_doc.nodes[idx].kind {
            ops.push(PatchOp::Replace {
                index: idx,
                node: new_doc.nodes[idx].clone(),
            });
        }
    }
    if new_doc.nodes.len() > old_doc.nodes.len() {
        for (idx, node) in new_doc.nodes.iter().enumerate().skip(common_len) {
            ops.push(PatchOp::Insert {
                index: idx,
                node: node.clone(),
            });
        }
    } else if old_doc.nodes.len() > new_doc.nodes.len() {
        for (idx, node) in old_doc.nodes.iter().enumerate().skip(common_len).rev() {
            ops.push(PatchOp::Remove {
                index: idx,
                node_id: node.id.clone(),
            });
        }
    }
    ops
}

/// Fast newline offset index for mapping byte offsets to 1-based `(line, column)`.
struct LineIndex {
    line_starts: Vec<usize>,
}

impl LineIndex {
    fn new(src: &str) -> Self {
        let mut line_starts = vec![0];
        for (idx, byte) in src.bytes().enumerate() {
            if byte == b'\n' {
                line_starts.push(idx + 1);
            }
        }
        Self { line_starts }
    }

    fn line_col(&self, offset: usize) -> (u32, u32) {
        let line_idx = match self.line_starts.binary_search(&offset) {
            Ok(i) => i,
            Err(i) => i.saturating_sub(1),
        };
        let col = offset.saturating_sub(self.line_starts[line_idx]);
        ((line_idx + 1) as u32, (col + 1) as u32)
    }

    fn span(&self, start: usize, end: usize) -> SpanAnchor {
        let (line, column) = self.line_col(start);
        SpanAnchor::with_position(start, end, line, column)
    }

    #[cfg(feature = "tree-sitter")]
    fn ts_point(&self, offset: usize) -> tree_sitter::Point {
        let (line, col) = self.line_col(offset);
        tree_sitter::Point {
            row: line.saturating_sub(1) as usize,
            column: col.saturating_sub(1) as usize,
        }
    }
}

/// Pure-Rust recursive-descent LaTeX parser designed for lossless round-trip.
struct PureLatexParser<'a> {
    doc_id: String,
    src: &'a str,
    index: LineIndex,
    next_id: usize,
}

impl<'a> PureLatexParser<'a> {
    fn new(doc_id: String, src: &'a str) -> Self {
        Self {
            doc_id,
            src,
            index: LineIndex::new(src),
            next_id: 0,
        }
    }

    fn alloc_id(&mut self, prefix: &str) -> String {
        self.next_id += 1;
        format!("{prefix}-{}", self.next_id)
    }

    fn parse_document(&mut self) -> IrDocument {
        let mut doc = IrDocument::new(self.doc_id.clone(), DocumentMode::Article);

        let begin_doc_marker = "\\begin{document}";
        let end_doc_marker = "\\end{document}";

        let (preamble_range, body_range) = if let Some(begin_pos) = self.src.find(begin_doc_marker)
        {
            let body_start = begin_pos + begin_doc_marker.len();
            let body_end = self.src[body_start..]
                .find(end_doc_marker)
                .map_or(self.src.len(), |rel| body_start + rel);
            (Some(0..begin_pos), body_start..body_end)
        } else {
            (None, 0..self.src.len())
        };

        if let Some(range) = preamble_range {
            self.parse_preamble(range.start, range.end, &mut doc);
        }

        let nodes = self.parse_block_range(body_range.start, body_range.end);
        for node in nodes {
            doc.push_node(node);
        }
        doc.refresh_manifest();
        doc
    }

    fn parse_preamble(&mut self, start: usize, end: usize, doc: &mut IrDocument) {
        let mut pos = start;
        while pos < end {
            pos = skip_whitespace(self.src, pos, end);
            if pos >= end {
                break;
            }
            if self.src.as_bytes()[pos] == b'%' {
                let line_end = find_line_end(self.src, pos, end);
                let span = self.index.span(pos, line_end);
                doc.preamble
                    .push(RawTex::with_span(&self.src[pos..line_end], span));
                pos = line_end;
                continue;
            }

            if self.src.as_bytes()[pos] == b'\\' {
                let cmd_start = pos;
                let (cmd_name, after_cmd) = read_command_name(self.src, pos, end);
                match cmd_name {
                    "documentclass" => {
                        let (opts, after_opts) = read_optional_brackets(self.src, after_cmd, end);
                        if let Some((class_name, after_class)) =
                            read_braced_group(self.src, after_opts, end)
                        {
                            if let Some(mode) = DocumentMode::from_latex_class(class_name) {
                                doc.mode = mode;
                            }
                            if let Some(opt_str) = opts {
                                doc.class_options = opt_str
                                    .split(',')
                                    .map(|s| s.trim().to_string())
                                    .filter(|s| !s.is_empty())
                                    .collect();
                            }
                            pos = after_class;
                            continue;
                        }
                    }
                    "title" => {
                        if let Some((title, after_arg)) = read_braced_group(self.src, after_cmd, end)
                        {
                            doc.title = Some(title.to_string());
                            pos = after_arg;
                            continue;
                        }
                    }
                    "author" => {
                        if let Some((author, after_arg)) =
                            read_braced_group(self.src, after_cmd, end)
                        {
                            doc.author = Some(author.to_string());
                            pos = after_arg;
                            continue;
                        }
                    }
                    "date" => {
                        if let Some((date, after_arg)) = read_braced_group(self.src, after_cmd, end)
                        {
                            doc.date = Some(date.to_string());
                            pos = after_arg;
                            continue;
                        }
                    }
                    _ => {}
                }

                // Preserve any other preamble command (\usepackage, \newcommand, \usetheme, \tikzset, etc.) verbatim.
                let stmt_end = consume_raw_command_statement(self.src, cmd_start, end);
                let span = self.index.span(cmd_start, stmt_end);
                let raw = RawTex::with_span(&self.src[cmd_start..stmt_end], span)
                    .with_macro_or_env(format!("\\{cmd_name}"));
                doc.preamble.push(raw);
                pos = stmt_end;
                continue;
            }

            let line_end = find_line_end(self.src, pos, end);
            let snippet = self.src[pos..line_end].trim_end();
            if !snippet.is_empty() {
                let span = self.index.span(pos, pos + snippet.len());
                doc.preamble.push(RawTex::with_span(snippet, span));
            }
            pos = line_end;
        }
    }

    fn parse_block_range(&mut self, start: usize, end: usize) -> Vec<IrNode> {
        let mut nodes = Vec::new();
        let mut pos = start;

        while pos < end {
            pos = skip_whitespace(self.src, pos, end);
            if pos >= end {
                break;
            }

            let rest = &self.src[pos..end];

            // Preserve standalone comment lines verbatim as RawTex.
            if rest.starts_with('%') {
                let line_end = find_line_end(self.src, pos, end);
                let trimmed = self.src[pos..line_end].trim_end_matches(['\r', '\n']);
                let span = self.index.span(pos, pos + trimmed.len());
                let raw = RawTex::with_span(trimmed, span).with_macro_or_env("%");
                nodes.push(IrNode::new(self.alloc_id("raw"), IrNodeKind::RawTex(raw)).with_span(span));
                pos = line_end;
                continue;
            }

            // Display math: \[ ... \]
            if rest.starts_with("\\[") {
                if let Some(close_rel) = rest[2..].find("\\]") {
                    let math_start = pos + 2;
                    let math_end = pos + 2 + close_rel;
                    let block_end = math_end + 2;
                    let tex = self.src[math_start..math_end].trim().to_string();
                    let span = self.index.span(pos, block_end);
                    nodes.push(
                        IrNode::new(
                            self.alloc_id("math"),
                            IrNodeKind::MathBlock {
                                tex,
                                numbered: false,
                                environment: None,
                                label: None,
                                omml: None,
                            },
                        )
                        .with_span(span),
                    );
                    pos = block_end;
                    continue;
                }
            }

            // Display math: $$ ... $$
            if rest.starts_with("$$") {
                if let Some(close_rel) = rest[2..].find("$$") {
                    let math_start = pos + 2;
                    let math_end = pos + 2 + close_rel;
                    let block_end = math_end + 2;
                    let tex = self.src[math_start..math_end].trim().to_string();
                    let span = self.index.span(pos, block_end);
                    nodes.push(
                        IrNode::new(
                            self.alloc_id("math"),
                            IrNodeKind::MathBlock {
                                tex,
                                numbered: false,
                                environment: None,
                                label: None,
                                omml: None,
                            },
                        )
                        .with_span(span),
                    );
                    pos = block_end;
                    continue;
                }
            }

            // Environments: \begin{env} ... \end{env}
            if rest.starts_with("\\begin{") {
                if let Some((node, next_pos)) = self.try_parse_environment(pos, end) {
                    nodes.push(node);
                    pos = next_pos;
                    continue;
                }
            }

            // Block commands starting with backslash
            if rest.starts_with('\\') {
                let (cmd_name, after_cmd) = read_command_name(self.src, pos, end);
                if let Some(level) = heading_level(cmd_name) {
                    if let Some((node, next_pos)) =
                        self.try_parse_heading(pos, after_cmd, end, level)
                    {
                        nodes.push(node);
                        pos = next_pos;
                        continue;
                    }
                }

                if cmd_name == "includegraphics" {
                    if let Some((node, next_pos)) =
                        self.try_parse_standalone_includegraphics(pos, after_cmd, end)
                    {
                        nodes.push(node);
                        pos = next_pos;
                        continue;
                    }
                }

                // Unrecognized block-level macro (e.g., \newcommand, \tikz, \def, \maketitle, etc.)
                if !is_inline_command(cmd_name) {
                    let stmt_end = consume_raw_command_statement(self.src, pos, end);
                    let raw_src = &self.src[pos..stmt_end];
                    let span = self.index.span(pos, stmt_end);
                    let raw = RawTex::with_span(raw_src, span)
                        .with_macro_or_env(format!("\\{cmd_name}"));
                    nodes.push(
                        IrNode::new(self.alloc_id("raw"), IrNodeKind::RawTex(raw)).with_span(span),
                    );
                    pos = stmt_end;
                    continue;
                }
            }

            // Otherwise, consume a paragraph until a blank line or block construct.
            let para_end = find_paragraph_end(self.src, pos, end);
            let raw_para = self.src[pos..para_end].trim();
            if !raw_para.is_empty() {
                let children = self.parse_inline_range(pos, para_end);
                let span = self.index.span(pos, para_end);
                nodes.push(
                    IrNode::new(self.alloc_id("para"), IrNodeKind::Paragraph { children })
                        .with_span(span),
                );
            }
            pos = para_end.max(pos + 1);
        }

        nodes
    }

    fn try_parse_heading(
        &mut self,
        start: usize,
        after_cmd: usize,
        end: usize,
        level: u8,
    ) -> Option<(IrNode, usize)> {
        let mut cursor = after_cmd;
        let numbered = if cursor < end && self.src.as_bytes()[cursor] == b'*' {
            cursor += 1;
            false
        } else {
            true
        };
        let (title, after_title) = read_braced_group(self.src, cursor, end)?;
        let mut final_end = after_title;

        // Check for an immediately following \label{...}.
        let probe = skip_inline_whitespace(self.src, after_title, end);
        let mut label = None;
        if self.src[probe..end].starts_with("\\label") {
            let (_, after_label_cmd) = read_command_name(self.src, probe, end);
            if let Some((lbl, after_lbl)) = read_braced_group(self.src, after_label_cmd, end) {
                label = Some(lbl.to_string());
                final_end = after_lbl;
            }
        }

        let span = self.index.span(start, final_end);
        let node = IrNode::new(
            self.alloc_id("sec"),
            IrNodeKind::Heading {
                level,
                title: title.trim().to_string(),
                numbered,
                label,
            },
        )
        .with_span(span);
        Some((node, final_end))
    }

    fn try_parse_standalone_includegraphics(
        &mut self,
        start: usize,
        after_cmd: usize,
        end: usize,
    ) -> Option<(IrNode, usize)> {
        let (options, after_opts) = read_optional_brackets(self.src, after_cmd, end);
        let (path, after_path) = read_braced_group(self.src, after_opts, end)?;
        let span = self.index.span(start, after_path);
        let node = IrNode::new(
            self.alloc_id("fig"),
            IrNodeKind::Figure {
                path: path.trim().to_string(),
                options: options.map(|s| s.trim().to_string()),
                caption: None,
                label: None,
                width_emu: None,
                height_emu: None,
            },
        )
        .with_span(span);
        Some((node, after_path))
    }

    fn try_parse_environment(&mut self, start: usize, end: usize) -> Option<(IrNode, usize)> {
        let (_, after_begin) = read_command_name(self.src, start, end);
        let (env_name, after_env_name) = read_braced_group(self.src, after_begin, end)?;
        let (body_start, body_end, env_end) =
            find_matching_environment_end(self.src, env_name, after_env_name, end)?;

        let full_span = self.index.span(start, env_end);

        match env_name {
            "frame" => {
                let (options, after_opts) =
                    read_optional_brackets(self.src, body_start, body_end);
                let (mut title, after_title) =
                    match read_braced_group(self.src, after_opts, body_end) {
                        Some((t, next)) => (Some(t.trim().to_string()), next),
                        None => (None, after_opts),
                    };
                let (mut subtitle, inner_start) =
                    match read_braced_group(self.src, after_title, body_end) {
                        Some((st, next)) => (Some(st.trim().to_string()), next),
                        None => (None, after_title),
                    };

                // Also inspect \frametitle{...} / \framesubtitle{...} inside the frame body.
                let mut content_start = inner_start;
                loop {
                    let probe = skip_whitespace(self.src, content_start, body_end);
                    if self.src[probe..body_end].starts_with("\\frametitle") {
                        let (_, after_cmd) = read_command_name(self.src, probe, body_end);
                        if let Some((t, next)) = read_braced_group(self.src, after_cmd, body_end) {
                            title = Some(t.trim().to_string());
                            content_start = next;
                            continue;
                        }
                    }
                    if self.src[probe..body_end].starts_with("\\framesubtitle") {
                        let (_, after_cmd) = read_command_name(self.src, probe, body_end);
                        if let Some((st, next)) = read_braced_group(self.src, after_cmd, body_end) {
                            subtitle = Some(st.trim().to_string());
                            content_start = next;
                            continue;
                        }
                    }
                    break;
                }

                let children = self.parse_block_range(content_start, body_end);
                let node = IrNode::new(
                    self.alloc_id("frame"),
                    IrNodeKind::SlideFrame {
                        title,
                        subtitle,
                        options: options.map(|s| s.trim().to_string()),
                        children,
                    },
                )
                .with_span(full_span);
                Some((node, env_end))
            }
            "equation" | "equation*" | "align" | "align*" | "gather" | "gather*" => {
                let numbered = !env_name.ends_with('*');
                let raw_body = &self.src[body_start..body_end];
                let (clean_tex, label) = extract_label(raw_body);
                let node = IrNode::new(
                    self.alloc_id("math"),
                    IrNodeKind::MathBlock {
                        tex: clean_tex,
                        numbered,
                        environment: Some(env_name.to_string()),
                        label,
                        omml: None,
                    },
                )
                .with_span(full_span);
                Some((node, env_end))
            }
            "figure" => {
                let body = &self.src[body_start..body_end];
                if let Some((options, path)) = extract_includegraphics(body) {
                    let caption = extract_single_arg(body, "\\caption");
                    let label = extract_single_arg(body, "\\label");
                    let node = IrNode::new(
                        self.alloc_id("fig"),
                        IrNodeKind::Figure {
                            path,
                            options,
                            caption,
                            label,
                            width_emu: None,
                            height_emu: None,
                        },
                    )
                    .with_span(full_span);
                    return Some((node, env_end));
                }
                // Fallback to RawTex when figure has custom contents (e.g. tikzpicture).
                let raw = RawTex::with_span(&self.src[start..env_end], full_span)
                    .with_macro_or_env(env_name);
                Some((
                    IrNode::new(self.alloc_id("raw"), IrNodeKind::RawTex(raw)).with_span(full_span),
                    env_end,
                ))
            }
            "table" => {
                let body = &self.src[body_start..body_end];
                if let Some((column_spec, headers, rows)) = extract_tabular(body) {
                    let caption = extract_single_arg(body, "\\caption");
                    let label = extract_single_arg(body, "\\label");
                    let node = IrNode::new(
                        self.alloc_id("tbl"),
                        IrNodeKind::Table {
                            caption,
                            label,
                            column_spec: Some(column_spec),
                            headers,
                            rows,
                        },
                    )
                    .with_span(full_span);
                    return Some((node, env_end));
                }
                let raw = RawTex::with_span(&self.src[start..env_end], full_span)
                    .with_macro_or_env(env_name);
                Some((
                    IrNode::new(self.alloc_id("raw"), IrNodeKind::RawTex(raw)).with_span(full_span),
                    env_end,
                ))
            }
            _ => {
                // Unrecognized environment (e.g. tikzpicture, lstlisting, customenv) -> RawTex verbatim.
                let raw = RawTex::with_span(&self.src[start..env_end], full_span)
                    .with_macro_or_env(env_name);
                Some((
                    IrNode::new(self.alloc_id("raw"), IrNodeKind::RawTex(raw)).with_span(full_span),
                    env_end,
                ))
            }
        }
    }

    fn parse_inline_range(&mut self, start: usize, end: usize) -> Vec<IrNode> {
        let mut children = Vec::new();
        let mut pos = start;
        let mut text_start = pos;

        while pos < end {
            let rest = &self.src[pos..end];

            // Inline math: $...$
            if rest.starts_with('$') && !rest.starts_with("$$") {
                if let Some(close_rel) = find_unescaped_char(&rest[1..], '$') {
                    self.flush_plain_text(&mut children, text_start, pos);
                    let math_start = pos + 1;
                    let math_end = pos + 1 + close_rel;
                    let next_pos = math_end + 1;
                    let span = self.index.span(pos, next_pos);
                    children.push(
                        IrNode::new(
                            self.alloc_id("mi"),
                            IrNodeKind::MathInline {
                                tex: self.src[math_start..math_end].to_string(),
                                omml: None,
                            },
                        )
                        .with_span(span),
                    );
                    pos = next_pos;
                    text_start = pos;
                    continue;
                }
            }

            // Inline math: \( ... \)
            if rest.starts_with("\\(") {
                if let Some(close_rel) = rest[2..].find("\\)") {
                    self.flush_plain_text(&mut children, text_start, pos);
                    let math_start = pos + 2;
                    let math_end = pos + 2 + close_rel;
                    let next_pos = math_end + 2;
                    let span = self.index.span(pos, next_pos);
                    children.push(
                        IrNode::new(
                            self.alloc_id("mi"),
                            IrNodeKind::MathInline {
                                tex: self.src[math_start..math_end].to_string(),
                                omml: None,
                            },
                        )
                        .with_span(span),
                    );
                    pos = next_pos;
                    text_start = pos;
                    continue;
                }
            }

            // Backslash inline commands
            if rest.starts_with('\\') {
                // Escaped single punctuation like \%, \$, \_ stays part of text.
                let (cmd_name, after_cmd) = read_command_name(self.src, pos, end);
                if cmd_name.is_empty() {
                    pos = next_char_boundary(self.src, pos + 1, end);
                    continue;
                }

                // Inline citations: \cite, \citep, \citet, \autocite
                if matches!(cmd_name, "cite" | "citep" | "citet" | "autocite") {
                    let (first_opt, after_first) = read_optional_brackets(self.src, after_cmd, end);
                    let (second_opt, after_second) =
                        read_optional_brackets(self.src, after_first, end);
                    if let Some((keys_raw, after_keys)) =
                        read_braced_group(self.src, after_second, end)
                    {
                        self.flush_plain_text(&mut children, text_start, pos);
                        let (prenote, postnote) = match (first_opt, second_opt) {
                            (Some(pre), Some(post)) => {
                                (Some(pre.to_string()), Some(post.to_string()))
                            }
                            (Some(post), None) => (None, Some(post.to_string())),
                            _ => (None, None),
                        };
                        let keys = keys_raw
                            .split(',')
                            .map(|k| k.trim().to_string())
                            .filter(|k| !k.is_empty())
                            .collect();
                        let span = self.index.span(pos, after_keys);
                        children.push(
                            IrNode::new(
                                self.alloc_id("cite"),
                                IrNodeKind::Citation {
                                    keys,
                                    prenote,
                                    postnote,
                                    command: cmd_name.to_string(),
                                },
                            )
                            .with_span(span),
                        );
                        pos = after_keys;
                        text_start = pos;
                        continue;
                    }
                }

                // Inline formatting commands
                if let Some(style) = inline_style_for_command(cmd_name) {
                    if let Some((inner, after_inner)) = read_braced_group(self.src, after_cmd, end)
                    {
                        self.flush_plain_text(&mut children, text_start, pos);
                        let span = self.index.span(pos, after_inner);
                        children.push(
                            IrNode::new(
                                self.alloc_id("run"),
                                IrNodeKind::TextRun {
                                    text: inner.to_string(),
                                    style,
                                },
                            )
                            .with_span(span),
                        );
                        pos = after_inner;
                        text_start = pos;
                        continue;
                    }
                }

                // Inline \includegraphics
                if cmd_name == "includegraphics" {
                    if let Some((node, next_pos)) =
                        self.try_parse_standalone_includegraphics(pos, after_cmd, end)
                    {
                        self.flush_plain_text(&mut children, text_start, pos);
                        children.push(node);
                        pos = next_pos;
                        text_start = pos;
                        continue;
                    }
                }

                // Any unrecognized inline macro (e.g. \tikz..., \mycustom{...}) -> RawTex verbatim.
                self.flush_plain_text(&mut children, text_start, pos);
                let stmt_end = consume_raw_command_statement(self.src, pos, end);
                let span = self.index.span(pos, stmt_end);
                let raw = RawTex::with_span(&self.src[pos..stmt_end], span)
                    .with_macro_or_env(format!("\\{cmd_name}"));
                children.push(
                    IrNode::new(self.alloc_id("raw"), IrNodeKind::RawTex(raw)).with_span(span),
                );
                pos = stmt_end;
                text_start = pos;
                continue;
            }

            pos = next_char_boundary(self.src, pos, end);
        }

        self.flush_plain_text(&mut children, text_start, end);
        children
    }

    fn flush_plain_text(&mut self, children: &mut Vec<IrNode>, start: usize, end: usize) {
        if start >= end {
            return;
        }
        let slice = &self.src[start..end];
        if slice.is_empty() {
            return;
        }
        let span = self.index.span(start, end);
        children.push(
            IrNode::new(
                self.alloc_id("run"),
                IrNodeKind::TextRun {
                    text: slice.to_string(),
                    style: TextStyle::default(),
                },
            )
            .with_span(span),
        );
    }
}

fn heading_level(cmd: &str) -> Option<u8> {
    match cmd {
        "chapter" => Some(0),
        "section" => Some(1),
        "subsection" => Some(2),
        "subsubsection" => Some(3),
        _ => None,
    }
}

fn inline_style_for_command(cmd: &str) -> Option<TextStyle> {
    let mut style = TextStyle::default();
    match cmd {
        "textbf" => style.bold = true,
        "textit" | "emph" => style.italic = true,
        "underline" => style.underline = true,
        "texttt" => style.monospace = true,
        _ => return None,
    }
    Some(style)
}

fn is_inline_command(cmd: &str) -> bool {
    matches!(
        cmd,
        "textbf" | "textit" | "emph" | "underline" | "texttt" | "cite" | "citep" | "citet" | "autocite"
    )
}

fn skip_whitespace(src: &str, mut pos: usize, end: usize) -> usize {
    let bytes = src.as_bytes();
    while pos < end && bytes[pos].is_ascii_whitespace() {
        pos += 1;
    }
    pos
}

fn skip_inline_whitespace(src: &str, mut pos: usize, end: usize) -> usize {
    let bytes = src.as_bytes();
    while pos < end && matches!(bytes[pos], b' ' | b'\t') {
        pos += 1;
    }
    pos
}

fn find_line_end(src: &str, pos: usize, end: usize) -> usize {
    match src[pos..end].find('\n') {
        Some(rel) => pos + rel + 1,
        None => end,
    }
}

fn next_char_boundary(src: &str, pos: usize, end: usize) -> usize {
    if pos >= end {
        return end;
    }
    let ch_len = src[pos..end]
        .chars()
        .next()
        .map_or(1, char::len_utf8);
    (pos + ch_len).min(end)
}

fn read_command_name(src: &str, pos: usize, end: usize) -> (&str, usize) {
    if pos >= end || src.as_bytes()[pos] != b'\\' {
        return ("", pos);
    }
    let mut cursor = pos + 1;
    let bytes = src.as_bytes();
    while cursor < end && (bytes[cursor].is_ascii_alphabetic() || bytes[cursor] == b'@') {
        cursor += 1;
    }
    (&src[pos + 1..cursor], cursor)
}

fn read_optional_brackets(src: &str, pos: usize, end: usize) -> (Option<&str>, usize) {
    let start = skip_inline_whitespace(src, pos, end);
    if start >= end || src.as_bytes()[start] != b'[' {
        return (None, pos);
    }
    let bytes = src.as_bytes();
    let mut depth = 0usize;
    let mut cursor = start;
    while cursor < end {
        match bytes[cursor] {
            b'\\' if cursor + 1 < end => {
                cursor += 2;
                continue;
            }
            b'[' => depth += 1,
            b']' => {
                depth = depth.saturating_sub(1);
                if depth == 0 {
                    return (Some(&src[start + 1..cursor]), cursor + 1);
                }
            }
            _ => {}
        }
        cursor += 1;
    }
    (None, pos)
}

fn read_braced_group(src: &str, pos: usize, end: usize) -> Option<(&str, usize)> {
    let start = skip_inline_whitespace(src, pos, end);
    if start >= end || src.as_bytes()[start] != b'{' {
        return None;
    }
    let bytes = src.as_bytes();
    let mut depth = 0usize;
    let mut cursor = start;
    while cursor < end {
        match bytes[cursor] {
            b'\\' if cursor + 1 < end => {
                cursor += 2;
                continue;
            }
            b'{' => depth += 1,
            b'}' => {
                depth = depth.saturating_sub(1);
                if depth == 0 {
                    return Some((&src[start + 1..cursor], cursor + 1));
                }
            }
            _ => {}
        }
        cursor += 1;
    }
    None
}

fn consume_raw_command_statement(src: &str, start: usize, end: usize) -> usize {
    let (cmd_name, mut cursor) = read_command_name(src, start, end);
    if cursor < end && src.as_bytes()[cursor] == b'*' {
        cursor += 1;
    }

    // Special case: `\tikz ... ;` runs up to its terminating semicolon.
    if cmd_name == "tikz" {
        if let Some(semi_rel) = src[cursor..end].find(';') {
            return cursor + semi_rel + 1;
        }
        return find_line_end(src, start, end).min(end);
    }

    // Consume any contiguous optional `[...]` and braced `{...}` arguments.
    let mut consumed_arg = false;
    loop {
        let probe = skip_inline_whitespace(src, cursor, end);
        if probe >= end {
            break;
        }
        match src.as_bytes()[probe] {
            b'[' => {
                let (opt, next) = read_optional_brackets(src, probe, end);
                if opt.is_some() {
                    cursor = next;
                    consumed_arg = true;
                    continue;
                }
                break;
            }
            b'{' => {
                if let Some((_, next)) = read_braced_group(src, probe, end) {
                    cursor = next;
                    consumed_arg = true;
                    continue;
                }
                break;
            }
            _ => break,
        }
    }

    if !consumed_arg && matches!(cmd_name, "def" | "edef" | "gdef" | "xdef") {
        return find_line_end(src, start, end).min(end);
    }

    cursor
}

fn find_matching_environment_end(
    src: &str,
    env_name: &str,
    body_start: usize,
    end: usize,
) -> Option<(usize, usize, usize)> {
    let open_tag = format!("\\begin{{{env_name}}}");
    let close_tag = format!("\\end{{{env_name}}}");
    let mut depth = 1usize;
    let mut cursor = body_start;

    while cursor < end {
        let rest = &src[cursor..end];
        if rest.starts_with(&open_tag) {
            depth += 1;
            cursor += open_tag.len();
            continue;
        }
        if rest.starts_with(&close_tag) {
            depth -= 1;
            if depth == 0 {
                return Some((body_start, cursor, cursor + close_tag.len()));
            }
            cursor += close_tag.len();
            continue;
        }
        cursor = next_char_boundary(src, cursor, end);
    }
    None
}

fn find_paragraph_end(src: &str, start: usize, end: usize) -> usize {
    let mut pos = start;
    while pos < end {
        let line_end = find_line_end(src, pos, end);
        let next_pos = line_end;
        if next_pos >= end {
            return end;
        }
        let next_line_end = find_line_end(src, next_pos, end);
        let next_trimmed = src[next_pos..next_line_end].trim();
        if next_trimmed.is_empty()
            || next_trimmed.starts_with("\\begin{")
            || next_trimmed.starts_with("\\[")
            || next_trimmed.starts_with("$$")
            || next_trimmed.starts_with("\\section")
            || next_trimmed.starts_with("\\subsection")
            || next_trimmed.starts_with("\\subsubsection")
            || next_trimmed.starts_with("\\chapter")
            || next_trimmed.starts_with("\\newcommand")
            || next_trimmed.starts_with("\\renewcommand")
            || next_trimmed.starts_with("\\tikz")
            || next_trimmed.starts_with('%')
        {
            return pos + src[pos..line_end].trim_end_matches(['\r', '\n']).len();
        }
        pos = next_pos;
    }
    end
}

fn find_unescaped_char(s: &str, target: char) -> Option<usize> {
    let mut escaped = false;
    for (idx, ch) in s.char_indices() {
        if escaped {
            escaped = false;
            continue;
        }
        if ch == '\\' {
            escaped = true;
            continue;
        }
        if ch == target {
            return Some(idx);
        }
    }
    None
}

fn extract_label(body: &str) -> (String, Option<String>) {
    if let Some(pos) = body.find("\\label") {
        let (_, after_cmd) = read_command_name(body, pos, body.len());
        if let Some((lbl, after_lbl)) = read_braced_group(body, after_cmd, body.len()) {
            let mut cleaned = String::with_capacity(body.len());
            cleaned.push_str(&body[..pos]);
            cleaned.push_str(&body[after_lbl..]);
            return (cleaned.trim().to_string(), Some(lbl.trim().to_string()));
        }
    }
    (body.trim().to_string(), None)
}

fn extract_single_arg(body: &str, command: &str) -> Option<String> {
    let pos = body.find(command)?;
    let (_, after_cmd) = read_command_name(body, pos, body.len());
    let (arg, _) = read_braced_group(body, after_cmd, body.len())?;
    Some(arg.trim().to_string())
}

fn extract_includegraphics(body: &str) -> Option<(Option<String>, String)> {
    let pos = body.find("\\includegraphics")?;
    let (_, after_cmd) = read_command_name(body, pos, body.len());
    let (opts, after_opts) = read_optional_brackets(body, after_cmd, body.len());
    let (path, _) = read_braced_group(body, after_opts, body.len())?;
    Some((opts.map(|s| s.trim().to_string()), path.trim().to_string()))
}

fn extract_tabular(body: &str) -> Option<(String, Vec<String>, Vec<Vec<String>>)> {
    let begin_pos = body.find("\\begin{tabular}")?;
    let after_begin = begin_pos + "\\begin{tabular}".len();
    let (spec, content_start) = read_braced_group(body, after_begin, body.len())?;
    let end_rel = body[content_start..].find("\\end{tabular}")?;
    let content = &body[content_start..content_start + end_rel];

    let mut all_rows: Vec<Vec<String>> = Vec::new();
    for raw_row in content.split("\\\\") {
        let cleaned = raw_row
            .replace("\\hline", "")
            .replace("\\toprule", "")
            .replace("\\midrule", "")
            .replace("\\bottomrule", "");
        let trimmed = cleaned.trim();
        if trimmed.is_empty() {
            continue;
        }
        let cells: Vec<String> = trimmed
            .split('&')
            .map(|c| c.trim().to_string())
            .collect();
        if !cells.is_empty() {
            all_rows.push(cells);
        }
    }

    let headers = if !all_rows.is_empty() {
        all_rows.remove(0)
    } else {
        Vec::new()
    };

    Some((spec.trim().to_string(), headers, all_rows))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_beamer_frames_math_figures_citations_and_raw_tex() {
        let src = r#"\documentclass[aspectratio=169]{beamer}
\newcommand{\R}{\mathbb{R}}
\begin{document}
\begin{frame}[t]{Overview}
We prove $x \in \R$ using \cite[Thm. 2]{knuth1984}.
\[
E = mc^2
\]
\includegraphics[width=0.6\textwidth]{diagram.png}
\begin{tikzpicture}
  \draw (0,0) -- (2,1);
\end{tikzpicture}
\end{frame}
\end{document}
"#;

        let doc = IncrementalLatexEngine::parse_full("deck-1", src);
        assert_eq!(doc.mode, DocumentMode::Beamer16x9);
        assert_eq!(doc.class_options, vec!["aspectratio=169"]);
        assert_eq!(doc.preamble.len(), 1);
        assert_eq!(doc.preamble[0].source, "\\newcommand{\\R}{\\mathbb{R}}");

        assert_eq!(doc.nodes.len(), 1);
        let IrNodeKind::SlideFrame {
            title,
            options,
            children,
            ..
        } = &doc.nodes[0].kind
        else {
            panic!("expected SlideFrame");
        };
        assert_eq!(title.as_deref(), Some("Overview"));
        assert_eq!(options.as_deref(), Some("t"));
        assert!(children.iter().any(|n| matches!(n.kind, IrNodeKind::MathBlock { .. })));
        assert!(children.iter().any(|n| matches!(n.kind, IrNodeKind::Figure { .. })));
        assert!(children.iter().any(|n| matches!(n.kind, IrNodeKind::RawTex(_))));
    }

    #[test]
    fn incremental_edit_updates_only_changed_section_and_preserves_untouched_id() {
        let src = "\\documentclass{article}\n\\begin{document}\n\\section{Intro}\n\nFirst paragraph.\n\n\\section{Results}\n\\end{document}\n";
        let mut engine = IncrementalLatexEngine::new("doc-inc", src);
        let original_results_id = engine.document().nodes[2].id.clone();

        let target = "Intro";
        let start = src.find(target).expect("Intro must exist");
        let patch = engine
            .apply_edit(TextEdit::new(start, start + target.len(), "Introduction"))
            .expect("edit must succeed");

        assert_eq!(patch.revision, 1);
        assert!(!patch.is_empty());
        assert_eq!(engine.document().nodes[2].id, original_results_id);
        match &engine.document().nodes[0].kind {
            IrNodeKind::Heading { title, .. } => assert_eq!(title, "Introduction"),
            _ => panic!("expected Heading"),
        }
    }
}

#[cfg(all(test, feature = "tree-sitter"))]
mod tree_sitter_backend_tests {
    use super::*;

    #[test]
    fn grammar_loads_and_incrementally_reparses_latex() {
        let source = "\\documentclass{article}\n\\begin{document}\n\\section{Intro}\n\\begin{verbatim}\na_b\n\\end{verbatim}\n\\end{document}\n";
        let mut engine = IncrementalLatexEngine::new("native-cst", source);
        let initial = engine.ts_tree.as_ref().expect("native LaTeX CST");
        assert!(!initial.root_node().has_error(), "{}", initial.root_node().to_sexp());
        let start = source.find("Intro").unwrap();
        let patch = engine.apply_edit(TextEdit::new(start, start + 5, "Introduction")).unwrap();
        assert!(patch.used_tree_sitter);
        let updated = engine.ts_tree.as_ref().expect("updated native CST");
        assert_eq!(updated.root_node().end_byte(), engine.source().len());
        assert!(!updated.root_node().has_error(), "{}", updated.root_node().to_sexp());
    }
}
