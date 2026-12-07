// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Office Math Markup Language (OMML) serializer (`ast_to_omml`) and depth-bounded
//! parser (`omml_to_ast`).
//!
//! Emits valid OOXML Office Math elements (`m:oMath`, `m:f`, `m:rad`, `m:sSub`,
//! `m:sSup`, `m:sSubSup`, `m:nary`, `m:m`, `m:d`, `m:acc`, `m:r`) and parses
//! them back into [`MathAst`] using a zero-dependency recursive-descent XML parser
//! enforcing [`MAX_XML_DEPTH`] (`128`).

use crate::ast::{AccentKind, MathAst, MathError, MatrixStyle};

/// Official OOXML Math namespace URI.
pub const OMML_NAMESPACE: &str = "http://schemas.openxmlformats.org/officeDocument/2006/math";

/// Maximum permitted XML element nesting depth in OMML parsing.
pub const MAX_XML_DEPTH: usize = 128;

const OPAQUE_COMMENT_MARKER: &str = "texsync:opaque";

/// Converts a [`MathAst`] into a valid `<m:oMath>` XML element.
#[must_use]
pub fn ast_to_omml(ast: &MathAst) -> String {
    let mut out = String::new();
    out.push_str("<m:oMath xmlns:m=\"");
    out.push_str(OMML_NAMESPACE);
    out.push_str("\">");
    emit_omml_node(ast, &mut out);
    out.push_str("</m:oMath>");
    out
}

/// Converts a [`MathAst`] into a display-math `<m:oMathPara>` XML element.
#[must_use]
pub fn ast_to_omml_para(ast: &MathAst) -> String {
    let mut out = String::new();
    out.push_str("<m:oMathPara xmlns:m=\"");
    out.push_str(OMML_NAMESPACE);
    out.push_str("\"><m:oMath>");
    emit_omml_node(ast, &mut out);
    out.push_str("</m:oMath></m:oMathPara>");
    out
}

/// Converts a [`MathAst`] into `<m:oMath>...</m:oMath>` without redeclaring `xmlns:m`
/// (ideal for embedding inside a WordprocessingML `w:document` or PresentationML `a14:m`).
#[must_use]
pub fn ast_to_omml_fragment(ast: &MathAst) -> String {
    let mut out = String::new();
    out.push_str("<m:oMath>");
    emit_omml_node(ast, &mut out);
    out.push_str("</m:oMath>");
    out
}

/// Parses an OMML XML string (`<m:oMath>` or `<m:oMathPara>`) into a [`MathAst`].
///
/// # Errors
/// Returns [`MathError::RecursionLimitExceeded`] if XML nesting exceeds [`MAX_XML_DEPTH`],
/// [`MathError::InvalidOmml`] on malformed XML, or [`MathError::UnexpectedEof`] on truncation.
pub fn omml_to_ast(xml: &str) -> Result<MathAst, MathError> {
    let mut parser = XmlParser::new(xml);
    let root = parser.parse_element()?;
    match local_name(&root.name) {
        "oMath" => Ok(omml_children_to_ast(&root.children)),
        "oMathPara" => {
            for child in &root.children {
                if let XmlNode::Element(el) = child {
                    if local_name(&el.name) == "oMath" {
                        return Ok(omml_children_to_ast(&el.children));
                    }
                }
            }
            Ok(MathAst::Row(Vec::new()))
        }
        other => Err(MathError::InvalidOmml {
            message: format!("expected m:oMath or m:oMathPara root, found {other}"),
            position: 0,
        }),
    }
}

fn emit_omml_node(ast: &MathAst, out: &mut String) {
    match ast {
        MathAst::Row(items) => {
            for item in items {
                emit_omml_node(item, out);
            }
        }
        MathAst::Ident(ident) => {
            out.push_str("<m:r><m:t>");
            push_xml_escaped(ident, out);
            out.push_str("</m:t></m:r>");
        }
        MathAst::Number(num) => {
            out.push_str("<m:r><m:t>");
            push_xml_escaped(num, out);
            out.push_str("</m:t></m:r>");
        }
        MathAst::Operator(op) => {
            out.push_str("<m:r><m:t>");
            push_xml_escaped(op, out);
            out.push_str("</m:t></m:r>");
        }
        MathAst::Frac { num, den } => {
            out.push_str("<m:f><m:num>");
            emit_omml_node(num, out);
            out.push_str("</m:num><m:den>");
            emit_omml_node(den, out);
            out.push_str("</m:den></m:f>");
        }
        MathAst::Sqrt { radicand, index } => {
            out.push_str("<m:rad>");
            if let Some(idx) = index {
                out.push_str("<m:radPr><m:degHide m:val=\"0\"/></m:radPr><m:deg>");
                emit_omml_node(idx, out);
                out.push_str("</m:deg>");
            } else {
                out.push_str("<m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/>");
            }
            out.push_str("<m:e>");
            emit_omml_node(radicand, out);
            out.push_str("</m:e></m:rad>");
        }
        MathAst::Script { base, sub, sup } => match (sub, sup) {
            (Some(s), Some(p)) => {
                out.push_str("<m:sSubSup><m:e>");
                emit_omml_node(base, out);
                out.push_str("</m:e><m:sub>");
                emit_omml_node(s, out);
                out.push_str("</m:sub><m:sup>");
                emit_omml_node(p, out);
                out.push_str("</m:sup></m:sSubSup>");
            }
            (Some(s), None) => {
                out.push_str("<m:sSub><m:e>");
                emit_omml_node(base, out);
                out.push_str("</m:e><m:sub>");
                emit_omml_node(s, out);
                out.push_str("</m:sub></m:sSub>");
            }
            (None, Some(p)) => {
                out.push_str("<m:sSup><m:e>");
                emit_omml_node(base, out);
                out.push_str("</m:e><m:sup>");
                emit_omml_node(p, out);
                out.push_str("</m:sup></m:sSup>");
            }
            (None, None) => emit_omml_node(base, out),
        },
        MathAst::Nary {
            op,
            lower,
            upper,
            body,
        } => {
            out.push_str("<m:nary><m:naryPr><m:chr m:val=\"");
            push_xml_escaped(op, out);
            out.push_str("\"/><m:limLoc m:val=\"undOvr\"/>");
            if lower.is_none() {
                out.push_str("<m:subHide m:val=\"1\"/>");
            }
            if upper.is_none() {
                out.push_str("<m:supHide m:val=\"1\"/>");
            }
            out.push_str("</m:naryPr>");
            if let Some(l) = lower {
                out.push_str("<m:sub>");
                emit_omml_node(l, out);
                out.push_str("</m:sub>");
            } else {
                out.push_str("<m:sub/>");
            }
            if let Some(u) = upper {
                out.push_str("<m:sup>");
                emit_omml_node(u, out);
                out.push_str("</m:sup>");
            } else {
                out.push_str("<m:sup/>");
            }
            out.push_str("<m:e>");
            emit_omml_node(body, out);
            out.push_str("</m:e></m:nary>");
        }
        MathAst::Delimited { left, right, body } => {
            out.push_str("<m:d><m:dPr><m:begChr m:val=\"");
            push_xml_escaped(left, out);
            out.push_str("\"/><m:endChr m:val=\"");
            push_xml_escaped(right, out);
            out.push_str("\"/></m:dPr><m:e>");
            emit_omml_node(body, out);
            out.push_str("</m:e></m:d>");
        }
        MathAst::Matrix { style, rows } => {
            if let Some((left, right)) = style.delimiters() {
                out.push_str("<m:d><m:dPr><m:begChr m:val=\"");
                push_xml_escaped(left, out);
                out.push_str("\"/><m:endChr m:val=\"");
                push_xml_escaped(right, out);
                out.push_str("\"/></m:dPr><m:e>");
                emit_omml_matrix(rows, out);
                out.push_str("</m:e></m:d>");
            } else {
                emit_omml_matrix(rows, out);
            }
        }
        MathAst::Cases(branches) => {
            out.push_str(
                "<m:d><m:dPr><m:begChr m:val=\"{\"/><m:endChr m:val=\"\"/></m:dPr><m:e><m:m>",
            );
            for (val, cond) in branches {
                out.push_str("<m:mr><m:e>");
                emit_omml_node(val, out);
                out.push_str("</m:e>");
                if let Some(c) = cond {
                    out.push_str("<m:e>");
                    emit_omml_node(c, out);
                    out.push_str("</m:e>");
                }
                out.push_str("</m:mr>");
            }
            out.push_str("</m:m></m:e></m:d>");
        }
        MathAst::Accent { kind, base } => {
            out.push_str("<m:acc><m:accPr><m:chr m:val=\"");
            push_xml_escaped(kind.omml_char(), out);
            out.push_str("\"/></m:accPr><m:e>");
            emit_omml_node(base, out);
            out.push_str("</m:e></m:acc>");
        }
        MathAst::Text(text) => {
            out.push_str("<m:r><m:rPr><m:nor/></m:rPr><m:t xml:space=\"preserve\">");
            push_xml_escaped(text, out);
            out.push_str("</m:t></m:r>");
        }
        MathAst::OpaqueTex(raw) => {
            out.push_str("<m:r><!--");
            out.push_str(OPAQUE_COMMENT_MARKER);
            out.push_str("--><m:rPr><m:nor/></m:rPr><m:t xml:space=\"preserve\">");
            push_xml_escaped(raw, out);
            out.push_str("</m:t></m:r>");
        }
    }
}

fn emit_omml_matrix(rows: &[Vec<MathAst>], out: &mut String) {
    out.push_str("<m:m>");
    for row in rows {
        out.push_str("<m:mr>");
        for cell in row {
            out.push_str("<m:e>");
            emit_omml_node(cell, out);
            out.push_str("</m:e>");
        }
        out.push_str("</m:mr>");
    }
    out.push_str("</m:m>");
}

pub(crate) fn push_xml_escaped(s: &str, out: &mut String) {
    for ch in s.chars() {
        match ch {
            '&' => out.push_str("&amp;"),
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '"' => out.push_str("&quot;"),
            '\'' => out.push_str("&apos;"),
            _ => out.push(ch),
        }
    }
}

fn xml_unescape(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut chars = s.char_indices().peekable();
    while let Some((idx, ch)) = chars.next() {
        if ch == '&' {
            let rest = &s[idx + 1..];
            if let Some(semi) = rest.find(';') {
                let entity = &rest[..semi];
                let decoded = match entity {
                    "amp" => Some('&'),
                    "lt" => Some('<'),
                    "gt" => Some('>'),
                    "quot" => Some('"'),
                    "apos" => Some('\''),
                    _ if entity.starts_with("#x") || entity.starts_with("#X") => {
                        u32::from_str_radix(&entity[2..], 16)
                            .ok()
                            .and_then(char::from_u32)
                    }
                    _ if entity.starts_with('#') => entity[1..]
                        .parse::<u32>()
                        .ok()
                        .and_then(char::from_u32),
                    _ => None,
                };
                if let Some(c) = decoded {
                    out.push(c);
                    let target = idx + 1 + semi;
                    while let Some(&(next_idx, _)) = chars.peek() {
                        chars.next();
                        if next_idx >= target {
                            break;
                        }
                    }
                    continue;
                }
            }
        }
        out.push(ch);
    }
    out
}

// ---------------------------------------------------------------------------
// Minimal zero-dependency XML DOM for OMML parsing (depth-bounded)
// ---------------------------------------------------------------------------

#[derive(Debug)]
enum XmlNode {
    Element(XmlElement),
    Text(String),
    Comment(String),
}

#[derive(Debug)]
struct XmlElement {
    name: String,
    attrs: Vec<(String, String)>,
    children: Vec<XmlNode>,
}

impl XmlElement {
    fn attr_local(&self, name: &str) -> Option<&str> {
        self.attrs
            .iter()
            .find(|(k, _)| local_name(k) == name)
            .map(|(_, v)| v.as_str())
    }

    fn child_el(&self, local: &str) -> Option<&XmlElement> {
        self.children.iter().find_map(|n| match n {
            XmlNode::Element(el) if local_name(&el.name) == local => Some(el),
            _ => None,
        })
    }

    fn child_els<'a>(&'a self, local: &'a str) -> impl Iterator<Item = &'a XmlElement> {
        self.children.iter().filter_map(move |n| match n {
            XmlNode::Element(el) if local_name(&el.name) == local => Some(el),
            _ => None,
        })
    }

    fn text_content(&self) -> String {
        let mut out = String::new();
        for c in &self.children {
            if let XmlNode::Text(t) = c {
                out.push_str(t);
            }
        }
        out
    }

    fn has_comment(&self, marker: &str) -> bool {
        self.children
            .iter()
            .any(|n| matches!(n, XmlNode::Comment(c) if c.trim() == marker))
    }
}

fn local_name(name: &str) -> &str {
    name.rsplit_once(':').map_or(name, |(_, l)| l)
}

struct XmlParser<'a> {
    src: &'a str,
    pos: usize,
    depth: usize,
}

impl<'a> XmlParser<'a> {
    fn new(src: &'a str) -> Self {
        Self {
            src,
            pos: 0,
            depth: 0,
        }
    }

    fn rest(&self) -> &'a str {
        &self.src[self.pos..]
    }

    fn skip_ws(&mut self) {
        while let Some(ch) = self.rest().chars().next() {
            if ch.is_whitespace() {
                self.pos += ch.len_utf8();
            } else {
                break;
            }
        }
    }

    fn skip_prolog_and_comments(&mut self) -> Result<(), MathError> {
        loop {
            self.skip_ws();
            if self.rest().starts_with("<?") {
                let end = self.rest().find("?>").ok_or_else(|| MathError::UnexpectedEof {
                    context: "XML declaration".to_string(),
                })?;
                self.pos += end + 2;
            } else if self.rest().starts_with("<!--") {
                let end = self.rest().find("-->").ok_or_else(|| MathError::UnexpectedEof {
                    context: "XML comment".to_string(),
                })?;
                self.pos += end + 3;
            } else {
                break;
            }
        }
        Ok(())
    }

    fn parse_element(&mut self) -> Result<XmlElement, MathError> {
        if self.depth >= MAX_XML_DEPTH {
            return Err(MathError::RecursionLimitExceeded);
        }
        self.depth += 1;
        let result = self.parse_element_inner();
        self.depth = self.depth.saturating_sub(1);
        result
    }

    fn parse_element_inner(&mut self) -> Result<XmlElement, MathError> {
        self.skip_prolog_and_comments()?;
        if !self.rest().starts_with('<') || self.rest().starts_with("</") {
            return Err(MathError::InvalidOmml {
                message: "expected opening XML tag".to_string(),
                position: self.pos,
            });
        }
        self.pos += 1;
        let name = self.parse_name()?;
        let mut attrs = Vec::new();
        loop {
            self.skip_ws();
            if self.rest().starts_with("/>") {
                self.pos += 2;
                return Ok(XmlElement {
                    name,
                    attrs,
                    children: Vec::new(),
                });
            }
            if self.rest().starts_with('>') {
                self.pos += 1;
                break;
            }
            if self.rest().is_empty() {
                return Err(MathError::UnexpectedEof {
                    context: format!("opening tag <{name}>"),
                });
            }
            let attr_name = self.parse_name()?;
            self.skip_ws();
            if !self.rest().starts_with('=') {
                return Err(MathError::InvalidOmml {
                    message: format!("expected '=' after attribute {attr_name}"),
                    position: self.pos,
                });
            }
            self.pos += 1;
            self.skip_ws();
            let attr_val = self.parse_attr_value()?;
            attrs.push((attr_name, attr_val));
        }

        let mut children = Vec::new();
        loop {
            if self.rest().is_empty() {
                return Err(MathError::UnexpectedEof {
                    context: format!("element <{name}>"),
                });
            }
            if self.rest().starts_with("</") {
                self.pos += 2;
                let close_name = self.parse_name()?;
                self.skip_ws();
                if !self.rest().starts_with('>') {
                    return Err(MathError::InvalidOmml {
                        message: format!("expected '>' in closing tag </{close_name}>"),
                        position: self.pos,
                    });
                }
                self.pos += 1;
                if close_name != name {
                    return Err(MathError::InvalidOmml {
                        message: format!("mismatched closing tag </{close_name}> for <{name}>"),
                        position: self.pos,
                    });
                }
                break;
            }
            if self.rest().starts_with("<!--") {
                self.pos += 4;
                let end = self.rest().find("-->").ok_or_else(|| MathError::UnexpectedEof {
                    context: "XML comment".to_string(),
                })?;
                let comment = self.rest()[..end].to_string();
                self.pos += end + 3;
                children.push(XmlNode::Comment(comment));
            } else if self.rest().starts_with('<') {
                let child = self.parse_element()?;
                children.push(XmlNode::Element(child));
            } else {
                let next_tag = self.rest().find('<').unwrap_or(self.rest().len());
                let raw_text = &self.rest()[..next_tag];
                self.pos += next_tag;
                if !raw_text.is_empty() {
                    children.push(XmlNode::Text(xml_unescape(raw_text)));
                }
            }
        }

        Ok(XmlElement {
            name,
            attrs,
            children,
        })
    }

    fn parse_name(&mut self) -> Result<String, MathError> {
        let start = self.pos;
        while let Some(ch) = self.rest().chars().next() {
            if ch.is_alphanumeric() || matches!(ch, '_' | '-' | ':' | '.') {
                self.pos += ch.len_utf8();
            } else {
                break;
            }
        }
        if self.pos == start {
            return Err(MathError::InvalidOmml {
                message: "expected XML name".to_string(),
                position: self.pos,
            });
        }
        Ok(self.src[start..self.pos].to_string())
    }

    fn parse_attr_value(&mut self) -> Result<String, MathError> {
        let quote = self
            .rest()
            .chars()
            .next()
            .filter(|c| *c == '"' || *c == '\'')
            .ok_or_else(|| MathError::InvalidOmml {
                message: "expected quoted attribute value".to_string(),
                position: self.pos,
            })?;
        self.pos += 1;
        let start = self.pos;
        let end = self.rest().find(quote).ok_or_else(|| MathError::UnexpectedEof {
            context: "attribute value".to_string(),
        })?;
        let val = xml_unescape(&self.src[start..start + end]);
        self.pos += end + 1;
        Ok(val)
    }
}

// ---------------------------------------------------------------------------
// OMML DOM -> MathAst conversion
// ---------------------------------------------------------------------------

fn omml_children_to_ast(children: &[XmlNode]) -> MathAst {
    let mut items = Vec::new();
    for node in children {
        if let XmlNode::Element(el) = node {
            let ast = omml_element_to_ast(el);
            if !ast.is_empty() {
                items.push(ast);
            }
        }
    }
    MathAst::from_items(items)
}

fn omml_element_to_ast(el: &XmlElement) -> MathAst {
    match local_name(&el.name) {
        "r" => parse_omml_run(el),
        "f" => {
            let num = el
                .child_el("num")
                .map_or_else(|| MathAst::Row(Vec::new()), |e| omml_children_to_ast(&e.children));
            let den = el
                .child_el("den")
                .map_or_else(|| MathAst::Row(Vec::new()), |e| omml_children_to_ast(&e.children));
            MathAst::Frac {
                num: Box::new(num),
                den: Box::new(den),
            }
        }
        "rad" => {
            let deg_hidden = el
                .child_el("radPr")
                .and_then(|pr| pr.child_el("degHide"))
                .and_then(|d| d.attr_local("val"))
                .is_some_and(|v| v == "1" || v == "true" || v == "on");
            let index = if deg_hidden {
                None
            } else {
                el.child_el("deg").and_then(|d| {
                    let ast = omml_children_to_ast(&d.children);
                    if ast.is_empty() {
                        None
                    } else {
                        Some(Box::new(ast))
                    }
                })
            };
            let radicand = el
                .child_el("e")
                .map_or_else(|| MathAst::Row(Vec::new()), |e| omml_children_to_ast(&e.children));
            MathAst::Sqrt {
                radicand: Box::new(radicand),
                index,
            }
        }
        "sSubSup" => {
            let base = el
                .child_el("e")
                .map_or_else(|| MathAst::Row(Vec::new()), |e| omml_children_to_ast(&e.children));
            let sub = el
                .child_el("sub")
                .map(|e| Box::new(omml_children_to_ast(&e.children)));
            let sup = el
                .child_el("sup")
                .map(|e| Box::new(omml_children_to_ast(&e.children)));
            MathAst::Script {
                base: Box::new(base),
                sub,
                sup,
            }
        }
        "sSub" => {
            let base = el
                .child_el("e")
                .map_or_else(|| MathAst::Row(Vec::new()), |e| omml_children_to_ast(&e.children));
            let sub = el
                .child_el("sub")
                .map(|e| Box::new(omml_children_to_ast(&e.children)));
            MathAst::Script {
                base: Box::new(base),
                sub,
                sup: None,
            }
        }
        "sSup" => {
            let base = el
                .child_el("e")
                .map_or_else(|| MathAst::Row(Vec::new()), |e| omml_children_to_ast(&e.children));
            let sup = el
                .child_el("sup")
                .map(|e| Box::new(omml_children_to_ast(&e.children)));
            MathAst::Script {
                base: Box::new(base),
                sub: None,
                sup,
            }
        }
        "nary" => {
            let pr = el.child_el("naryPr");
            let op = pr
                .and_then(|p| p.child_el("chr"))
                .and_then(|c| c.attr_local("val"))
                .unwrap_or("∫")
                .to_string();
            let sub_hide = pr
                .and_then(|p| p.child_el("subHide"))
                .and_then(|h| h.attr_local("val"))
                .is_some_and(|v| v == "1" || v == "true");
            let sup_hide = pr
                .and_then(|p| p.child_el("supHide"))
                .and_then(|h| h.attr_local("val"))
                .is_some_and(|v| v == "1" || v == "true");

            let lower = if sub_hide {
                None
            } else {
                el.child_el("sub").and_then(|s| {
                    let ast = omml_children_to_ast(&s.children);
                    if ast.is_empty() {
                        None
                    } else {
                        Some(Box::new(ast))
                    }
                })
            };
            let upper = if sup_hide {
                None
            } else {
                el.child_el("sup").and_then(|s| {
                    let ast = omml_children_to_ast(&s.children);
                    if ast.is_empty() {
                        None
                    } else {
                        Some(Box::new(ast))
                    }
                })
            };
            let body = el
                .child_el("e")
                .map_or_else(|| MathAst::Row(Vec::new()), |e| omml_children_to_ast(&e.children));
            MathAst::Nary {
                op,
                lower,
                upper,
                body: Box::new(body),
            }
        }
        "d" => {
            let pr = el.child_el("dPr");
            let left = pr
                .and_then(|p| p.child_el("begChr"))
                .and_then(|c| c.attr_local("val"))
                .unwrap_or("(")
                .to_string();
            let right = pr
                .and_then(|p| p.child_el("endChr"))
                .and_then(|c| c.attr_local("val"))
                .unwrap_or(")")
                .to_string();

            let body = el
                .child_el("e")
                .map_or_else(|| MathAst::Row(Vec::new()), |e| omml_children_to_ast(&e.children));

            // Reconstruct `Cases` when `{` + empty right delimiter wraps a matrix.
            if left == "{" && right.is_empty() {
                if let MathAst::Matrix { rows, .. } = body {
                    let branches = rows
                        .into_iter()
                        .map(|mut row| {
                            let val = if row.is_empty() {
                                MathAst::Row(Vec::new())
                            } else {
                                row.remove(0)
                            };
                            let cond = if row.is_empty() {
                                None
                            } else {
                                Some(row.remove(0))
                            };
                            (val, cond)
                        })
                        .collect();
                    return MathAst::Cases(branches);
                }
            }

            // Reconstruct delimited Matrix (`pmatrix`, `bmatrix`, `Bmatrix`, `vmatrix`, `Vmatrix`).
            if let Some(style) = MatrixStyle::from_delimiters(&left, &right) {
                if let MathAst::Matrix { rows, .. } = body {
                    return MathAst::Matrix { style, rows };
                }
            }

            MathAst::Delimited {
                left,
                right,
                body: Box::new(body),
            }
        }
        "m" => {
            let rows = el
                .child_els("mr")
                .map(|mr| {
                    mr.child_els("e")
                        .map(|cell| omml_children_to_ast(&cell.children))
                        .collect::<Vec<_>>()
                })
                .collect::<Vec<_>>();
            MathAst::Matrix {
                style: MatrixStyle::Plain,
                rows,
            }
        }
        "acc" => {
            let ch = el
                .child_el("accPr")
                .and_then(|p| p.child_el("chr"))
                .and_then(|c| c.attr_local("val"))
                .unwrap_or("\u{0302}");
            let kind = AccentKind::from_omml_char(ch).unwrap_or(AccentKind::Hat);
            let base = el
                .child_el("e")
                .map_or_else(|| MathAst::Row(Vec::new()), |e| omml_children_to_ast(&e.children));
            MathAst::Accent {
                kind,
                base: Box::new(base),
            }
        }
        "e" | "oMath" => omml_children_to_ast(&el.children),
        _ => MathAst::Row(Vec::new()),
    }
}

fn parse_omml_run(el: &XmlElement) -> MathAst {
    let text = el
        .child_el("t")
        .map(XmlElement::text_content)
        .unwrap_or_default();
    if text.is_empty() {
        return MathAst::Row(Vec::new());
    }
    if el.has_comment(OPAQUE_COMMENT_MARKER) {
        return MathAst::OpaqueTex(text);
    }
    let is_normal_text = el
        .child_el("rPr")
        .is_some_and(|pr| pr.child_el("nor").is_some());
    if is_normal_text {
        return MathAst::Text(text);
    }
    classify_math_run(&text)
}

fn classify_math_run(text: &str) -> MathAst {
    if text.chars().all(|c| c.is_ascii_digit() || c == '.')
        && text.chars().any(|c| c.is_ascii_digit())
    {
        return MathAst::Number(text.to_string());
    }
    if crate::latex_parser::unicode_ident_to_latex(text).is_some()
        || text.chars().all(char::is_alphabetic)
    {
        return MathAst::Ident(text.to_string());
    }
    MathAst::Operator(text.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_200_nested_omml_tags_with_recursion_limit_exceeded() {
        let depth = 200;
        let mut xml = String::from("<m:oMath>");
        for _ in 0..depth {
            xml.push_str("<m:e>");
        }
        xml.push_str("<m:r><m:t>x</m:t></m:r>");
        for _ in 0..depth {
            xml.push_str("</m:e>");
        }
        xml.push_str("</m:oMath>");

        assert_eq!(omml_to_ast(&xml), Err(MathError::RecursionLimitExceeded));
    }
}
