// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Depth-bounded LaTeX math parser (`try_latex_to_ast`, `latex_to_ast`) and
//! canonical LaTeX emitter (`ast_to_latex`).
//!
//! Enforces [`MAX_MATH_DEPTH`] (`64`) to prevent stack overflow on maliciously
//! nested expressions, contains zero `.unwrap()` calls in production code, and
//! preserves unrecognized macros verbatim inside [`MathAst::OpaqueTex`].

use crate::ast::{AccentKind, MathAst, MathError, MatrixStyle};

/// Maximum permitted nesting depth for LaTeX math expressions.
pub const MAX_MATH_DEPTH: usize = 64;

/// Parses a LaTeX math expression into a [`MathAst`], enforcing [`MAX_MATH_DEPTH`].
///
/// Strips optional outer `$...$`, `$$...$$`, `\(...\)`, or `\[...\]` delimiters.
/// Unrecognized macros are preserved verbatim in [`MathAst::OpaqueTex`].
///
/// # Errors
/// Returns [`MathError::RecursionLimitExceeded`] if nesting exceeds [`MAX_MATH_DEPTH`].
pub fn try_latex_to_ast(input: &str) -> Result<MathAst, MathError> {
    let trimmed = strip_math_delimiters(input.trim());
    let mut parser = LatexParser::new(trimmed);
    parser.parse_row_until(&[])
}

/// Convenience parser returning [`MathAst`] and degrading cleanly to
/// [`MathAst::OpaqueTex`] if [`MAX_MATH_DEPTH`] is exceeded.
#[must_use]
pub fn latex_to_ast(input: &str) -> MathAst {
    try_latex_to_ast(input).unwrap_or_else(|_| MathAst::OpaqueTex(input.to_string()))
}

/// Serializes a [`MathAst`] back into canonical LaTeX math syntax.
#[must_use]
pub fn ast_to_latex(ast: &MathAst) -> String {
    let mut out = String::new();
    emit_latex(ast, &mut out);
    out
}

fn strip_math_delimiters(s: &str) -> &str {
    if let Some(inner) = s.strip_prefix("$$").and_then(|x| x.strip_suffix("$$")) {
        return inner.trim();
    }
    if let Some(inner) = s.strip_prefix('$').and_then(|x| x.strip_suffix('$')) {
        return inner.trim();
    }
    if let Some(inner) = s.strip_prefix("\\[").and_then(|x| x.strip_suffix("\\]")) {
        return inner.trim();
    }
    if let Some(inner) = s.strip_prefix("\\(").and_then(|x| x.strip_suffix("\\)")) {
        return inner.trim();
    }
    s
}

/// Maps a LaTeX Greek/identifier command name (without `\`) to its Unicode symbol.
pub(crate) fn latex_ident_to_unicode(name: &str) -> Option<&'static str> {
    match name {
        "alpha" => Some("α"),
        "beta" => Some("β"),
        "gamma" => Some("γ"),
        "delta" => Some("δ"),
        "epsilon" => Some("ϵ"),
        "varepsilon" => Some("ε"),
        "zeta" => Some("ζ"),
        "eta" => Some("η"),
        "theta" => Some("θ"),
        "vartheta" => Some("ϑ"),
        "iota" => Some("ι"),
        "kappa" => Some("κ"),
        "lambda" => Some("λ"),
        "mu" => Some("μ"),
        "nu" => Some("ν"),
        "xi" => Some("ξ"),
        "pi" => Some("π"),
        "varpi" => Some("ϖ"),
        "rho" => Some("ρ"),
        "varrho" => Some("ϱ"),
        "sigma" => Some("σ"),
        "varsigma" => Some("ς"),
        "tau" => Some("τ"),
        "upsilon" => Some("υ"),
        "phi" => Some("ϕ"),
        "varphi" => Some("φ"),
        "chi" => Some("χ"),
        "psi" => Some("ψ"),
        "omega" => Some("ω"),
        "Gamma" => Some("Γ"),
        "Delta" => Some("Δ"),
        "Theta" => Some("Θ"),
        "Lambda" => Some("Λ"),
        "Xi" => Some("Ξ"),
        "Pi" => Some("Π"),
        "Sigma" => Some("Σ"),
        "Upsilon" => Some("Υ"),
        "Phi" => Some("Φ"),
        "Psi" => Some("Ψ"),
        "Omega" => Some("Ω"),
        "infty" => Some("∞"),
        "partial" => Some("∂"),
        "nabla" => Some("∇"),
        "ell" => Some("ℓ"),
        "hbar" => Some("ℏ"),
        _ => None,
    }
}

/// Maps a Unicode Greek/identifier symbol back to its LaTeX command (with `\`).
pub(crate) fn unicode_ident_to_latex(sym: &str) -> Option<&'static str> {
    match sym {
        "α" => Some("\\alpha"),
        "β" => Some("\\beta"),
        "γ" => Some("\\gamma"),
        "δ" => Some("\\delta"),
        "ϵ" => Some("\\epsilon"),
        "ε" => Some("\\varepsilon"),
        "ζ" => Some("\\zeta"),
        "η" => Some("\\eta"),
        "θ" => Some("\\theta"),
        "ϑ" => Some("\\vartheta"),
        "ι" => Some("\\iota"),
        "κ" => Some("\\kappa"),
        "λ" => Some("\\lambda"),
        "μ" => Some("\\mu"),
        "ν" => Some("\\nu"),
        "ξ" => Some("\\xi"),
        "π" => Some("\\pi"),
        "ϖ" => Some("\\varpi"),
        "ρ" => Some("\\rho"),
        "ϱ" => Some("\\varrho"),
        "σ" => Some("\\sigma"),
        "ς" => Some("\\varsigma"),
        "τ" => Some("\\tau"),
        "υ" => Some("\\upsilon"),
        "ϕ" => Some("\\phi"),
        "φ" => Some("\\varphi"),
        "χ" => Some("\\chi"),
        "ψ" => Some("\\psi"),
        "ω" => Some("\\omega"),
        "Γ" => Some("\\Gamma"),
        "Δ" => Some("\\Delta"),
        "Θ" => Some("\\Theta"),
        "Λ" => Some("\\Lambda"),
        "Ξ" => Some("\\Xi"),
        "Π" => Some("\\Pi"),
        "Σ" => Some("\\Sigma"),
        "Υ" => Some("\\Upsilon"),
        "Φ" => Some("\\Phi"),
        "Ψ" => Some("\\Psi"),
        "Ω" => Some("\\Omega"),
        "∞" => Some("\\infty"),
        "∂" => Some("\\partial"),
        "∇" => Some("\\nabla"),
        "ℓ" => Some("\\ell"),
        "ℏ" => Some("\\hbar"),
        _ => None,
    }
}

/// Maps a LaTeX operator/relation command (without `\`) to Unicode.
pub(crate) fn latex_operator_to_unicode(name: &str) -> Option<&'static str> {
    match name {
        "pm" => Some("±"),
        "mp" => Some("∓"),
        "times" => Some("×"),
        "div" => Some("÷"),
        "cdot" => Some("·"),
        "ast" => Some("∗"),
        "star" => Some("⋆"),
        "circ" => Some("∘"),
        "leq" | "le" => Some("≤"),
        "geq" | "ge" => Some("≥"),
        "neq" | "ne" => Some("≠"),
        "approx" => Some("≈"),
        "equiv" => Some("≡"),
        "sim" => Some("∼"),
        "simeq" => Some("≃"),
        "cong" => Some("≅"),
        "propto" => Some("∝"),
        "in" => Some("∈"),
        "notin" => Some("∉"),
        "subset" => Some("⊂"),
        "subseteq" => Some("⊆"),
        "supset" => Some("⊃"),
        "supseteq" => Some("⊇"),
        "cup" => Some("∪"),
        "cap" => Some("∩"),
        "forall" => Some("∀"),
        "exists" => Some("∃"),
        "neg" | "lnot" => Some("¬"),
        "land" | "wedge" => Some("∧"),
        "lor" | "vee" => Some("∨"),
        "to" | "rightarrow" => Some("→"),
        "leftarrow" => Some("←"),
        "leftrightarrow" => Some("↔"),
        "Rightarrow" => Some("⇒"),
        "Leftarrow" => Some("⇐"),
        "Leftrightarrow" | "iff" => Some("⇔"),
        "mapsto" => Some("↦"),
        "dots" | "ldots" => Some("…"),
        "cdots" => Some("⋯"),
        "vdots" => Some("⋮"),
        "ddots" => Some("⋱"),
        _ => None,
    }
}

/// Maps a Unicode operator back to LaTeX (with `\`) when not a plain ASCII operator.
pub(crate) fn unicode_operator_to_latex(op: &str) -> Option<&'static str> {
    match op {
        "±" => Some("\\pm"),
        "∓" => Some("\\mp"),
        "×" => Some("\\times"),
        "÷" => Some("\\div"),
        "·" => Some("\\cdot"),
        "∗" => Some("\\ast"),
        "⋆" => Some("\\star"),
        "∘" => Some("\\circ"),
        "≤" => Some("\\leq"),
        "≥" => Some("\\geq"),
        "≠" => Some("\\neq"),
        "≈" => Some("\\approx"),
        "≡" => Some("\\equiv"),
        "∼" => Some("\\sim"),
        "≃" => Some("\\simeq"),
        "≅" => Some("\\cong"),
        "∝" => Some("\\propto"),
        "∈" => Some("\\in"),
        "∉" => Some("\\notin"),
        "⊂" => Some("\\subset"),
        "⊆" => Some("\\subseteq"),
        "⊃" => Some("\\supset"),
        "⊇" => Some("\\supseteq"),
        "∪" => Some("\\cup"),
        "∩" => Some("\\cap"),
        "∀" => Some("\\forall"),
        "∃" => Some("\\exists"),
        "¬" => Some("\\neg"),
        "∧" => Some("\\land"),
        "∨" => Some("\\lor"),
        "→" => Some("\\to"),
        "←" => Some("\\leftarrow"),
        "↔" => Some("\\leftrightarrow"),
        "⇒" => Some("\\Rightarrow"),
        "⇐" => Some("\\Leftarrow"),
        "⇔" => Some("\\Leftrightarrow"),
        "↦" => Some("\\mapsto"),
        "…" => Some("\\ldots"),
        "⋯" => Some("\\cdots"),
        "⋮" => Some("\\vdots"),
        "⋱" => Some("\\ddots"),
        _ => None,
    }
}

/// Maps a LaTeX n-ary command (without `\`) to its Unicode operator character.
pub(crate) fn latex_nary_to_unicode(name: &str) -> Option<&'static str> {
    match name {
        "sum" => Some("∑"),
        "prod" => Some("∏"),
        "coprod" => Some("∐"),
        "int" => Some("∫"),
        "iint" => Some("∬"),
        "iiint" => Some("∭"),
        "oint" => Some("∮"),
        "bigcup" => Some("⋃"),
        "bigcap" => Some("⋂"),
        "bigoplus" => Some("⨁"),
        "bigotimes" => Some("⨂"),
        _ => None,
    }
}

/// Maps a Unicode n-ary operator back to its LaTeX command (with `\`).
pub(crate) fn unicode_nary_to_latex(op: &str) -> Option<&'static str> {
    match op {
        "∑" => Some("\\sum"),
        "∏" => Some("\\prod"),
        "∐" => Some("\\coprod"),
        "∫" => Some("\\int"),
        "∬" => Some("\\iint"),
        "∭" => Some("\\iiint"),
        "∮" => Some("\\oint"),
        "⋃" => Some("\\bigcup"),
        "⋂" => Some("\\bigcap"),
        "⨁" => Some("\\bigoplus"),
        "⨂" => Some("\\bigotimes"),
        _ => None,
    }
}

/// Standard upright math function names.
fn is_standard_function(name: &str) -> bool {
    matches!(
        name,
        "sin"
            | "cos"
            | "tan"
            | "cot"
            | "sec"
            | "csc"
            | "arcsin"
            | "arccos"
            | "arctan"
            | "sinh"
            | "cosh"
            | "tanh"
            | "log"
            | "ln"
            | "exp"
            | "lim"
            | "sup"
            | "inf"
            | "min"
            | "max"
            | "det"
            | "dim"
            | "ker"
            | "gcd"
            | "arg"
            | "deg"
            | "Pr"
    )
}

struct LatexParser<'a> {
    src: &'a str,
    pos: usize,
    depth: usize,
}

impl<'a> LatexParser<'a> {
    fn new(src: &'a str) -> Self {
        Self {
            src,
            pos: 0,
            depth: 0,
        }
    }

    fn enter_depth(&mut self) -> Result<(), MathError> {
        if self.depth >= MAX_MATH_DEPTH {
            return Err(MathError::RecursionLimitExceeded);
        }
        self.depth += 1;
        Ok(())
    }

    fn leave_depth(&mut self) {
        self.depth = self.depth.saturating_sub(1);
    }

    fn rest(&self) -> &'a str {
        &self.src[self.pos..]
    }

    fn is_eof(&self) -> bool {
        self.pos >= self.src.len()
    }

    fn peek(&self) -> Option<char> {
        self.rest().chars().next()
    }

    fn bump(&mut self) -> Option<char> {
        let ch = self.peek()?;
        self.pos += ch.len_utf8();
        Some(ch)
    }

    fn skip_ws(&mut self) {
        while let Some(ch) = self.peek() {
            if ch.is_whitespace() {
                self.bump();
            } else {
                break;
            }
        }
    }

    fn starts_with(&self, pat: &str) -> bool {
        self.rest().starts_with(pat)
    }

    fn parse_row_until(&mut self, stop_tokens: &[&str]) -> Result<MathAst, MathError> {
        self.enter_depth()?;
        let res = (|| {
            let mut items: Vec<MathAst> = Vec::new();
            loop {
                self.skip_ws();
                if self.is_eof() {
                    break;
                }
                if stop_tokens.iter().any(|tok| self.starts_with(tok)) {
                    break;
                }
                if self.peek() == Some('}') {
                    break;
                }
                let atom = self.parse_atom_with_scripts(stop_tokens)?;
                if !atom.is_empty() {
                    items.push(atom);
                }
            }
            Ok(MathAst::from_items(items))
        })();
        self.leave_depth();
        res
    }

    fn parse_atom_with_scripts(&mut self, stop_tokens: &[&str]) -> Result<MathAst, MathError> {
        let base = self.parse_primary(stop_tokens)?;
        // N-ary operators consume their own limits and body inside `parse_command`.
        if matches!(base, MathAst::Nary { .. }) {
            return Ok(base);
        }
        self.attach_scripts(base)
    }

    fn attach_scripts(&mut self, base: MathAst) -> Result<MathAst, MathError> {
        let mut sub: Option<Box<MathAst>> = None;
        let mut sup: Option<Box<MathAst>> = None;

        loop {
            let saved = self.pos;
            self.skip_ws();
            match self.peek() {
                Some('_') if sub.is_none() => {
                    self.bump();
                    sub = Some(Box::new(self.parse_required_arg()?));
                }
                Some('^') if sup.is_none() => {
                    self.bump();
                    sup = Some(Box::new(self.parse_required_arg()?));
                }
                _ => {
                    self.pos = saved;
                    break;
                }
            }
        }

        if sub.is_some() || sup.is_some() {
            Ok(MathAst::Script {
                base: Box::new(base),
                sub,
                sup,
            })
        } else {
            Ok(base)
        }
    }

    fn parse_required_arg(&mut self) -> Result<MathAst, MathError> {
        self.skip_ws();
        if self.peek() == Some('{') {
            self.bump();
            let inner = self.parse_row_until(&[])?;
            if self.peek() == Some('}') {
                self.bump();
            }
            Ok(inner)
        } else {
            self.parse_primary(&[])
        }
    }

    fn parse_optional_bracket_arg(&mut self) -> Result<Option<MathAst>, MathError> {
        let saved = self.pos;
        self.skip_ws();
        if self.peek() != Some('[') {
            self.pos = saved;
            return Ok(None);
        }
        self.bump();
        let inner = self.parse_row_until(&["]"])?;
        if self.peek() == Some(']') {
            self.bump();
        }
        Ok(Some(inner))
    }

    fn parse_braced_raw(&mut self) -> Result<String, MathError> {
        self.skip_ws();
        if self.peek() != Some('{') {
            return Ok(String::new());
        }
        self.bump();
        let start = self.pos;
        let mut depth = 1usize;
        while let Some(ch) = self.peek() {
            match ch {
                '\\' => {
                    self.bump();
                    self.bump();
                }
                '{' => {
                    depth += 1;
                    if self.depth.saturating_add(depth) > MAX_MATH_DEPTH {
                        return Err(MathError::RecursionLimitExceeded);
                    }
                    self.bump();
                }
                '}' => {
                    depth -= 1;
                    if depth == 0 {
                        let content = self.src[start..self.pos].to_string();
                        self.bump();
                        return Ok(content);
                    }
                    self.bump();
                }
                _ => {
                    self.bump();
                }
            }
        }
        Ok(self.src[start..self.pos].to_string())
    }

    fn parse_primary(&mut self, stop_tokens: &[&str]) -> Result<MathAst, MathError> {
        self.skip_ws();
        let Some(ch) = self.peek() else {
            return Ok(MathAst::Row(Vec::new()));
        };

        match ch {
            '{' => {
                self.bump();
                let inner = self.parse_row_until(&[])?;
                if self.peek() == Some('}') {
                    self.bump();
                }
                Ok(inner)
            }
            '\\' => self.parse_command(stop_tokens),
            c if c.is_ascii_digit() => {
                let start = self.pos;
                while let Some(d) = self.peek() {
                    if d.is_ascii_digit() || d == '.' {
                        self.bump();
                    } else {
                        break;
                    }
                }
                Ok(MathAst::Number(self.src[start..self.pos].to_string()))
            }
            c if c.is_alphabetic() => {
                self.bump();
                Ok(MathAst::Ident(c.to_string()))
            }
            '+' | '-' | '=' | '<' | '>' | '*' | '/' | ',' | ';' | ':' | '!' | '|' => {
                self.bump();
                Ok(MathAst::Operator(ch.to_string()))
            }
            '(' | ')' | '[' | ']' => {
                self.bump();
                Ok(MathAst::Operator(ch.to_string()))
            }
            _ => {
                self.bump();
                Ok(MathAst::Operator(ch.to_string()))
            }
        }
    }

    fn parse_command(&mut self, stop_tokens: &[&str]) -> Result<MathAst, MathError> {
        let cmd_start = self.pos;
        self.bump(); // consume '\'

        let Some(next) = self.peek() else {
            return Ok(MathAst::OpaqueTex("\\".to_string()));
        };

        // Single-character escaped symbols like `\{`, `\}`, `\,`, `\;`, `\ `, `\|`.
        if !next.is_ascii_alphabetic() {
            self.bump();
            return Ok(match next {
                '{' | '}' => MathAst::Operator(next.to_string()),
                '|' => MathAst::Operator("‖".to_string()),
                ',' | ';' | ':' | '!' | ' ' => MathAst::Row(Vec::new()),
                _ => MathAst::OpaqueTex(self.src[cmd_start..self.pos].to_string()),
            });
        }

        let name_start = self.pos;
        while let Some(c) = self.peek() {
            if c.is_ascii_alphabetic() {
                self.bump();
            } else {
                break;
            }
        }
        let name = &self.src[name_start..self.pos];

        match name {
            "frac" | "dfrac" | "tfrac" => {
                self.enter_depth()?;
                let res = (|| {
                    let num = self.parse_required_arg()?;
                    let den = self.parse_required_arg()?;
                    Ok(MathAst::Frac {
                        num: Box::new(num),
                        den: Box::new(den),
                    })
                })();
                self.leave_depth();
                res
            }
            "sqrt" => {
                self.enter_depth()?;
                let res = (|| {
                    let index = self.parse_optional_bracket_arg()?.map(Box::new);
                    let radicand = self.parse_required_arg()?;
                    Ok(MathAst::Sqrt {
                        radicand: Box::new(radicand),
                        index,
                    })
                })();
                self.leave_depth();
                res
            }
            "left" => {
                let left = self.parse_delimiter_token();
                let body = self.parse_row_until(&["\\right"])?;
                let right = if self.starts_with("\\right") {
                    self.pos += "\\right".len();
                    self.parse_delimiter_token()
                } else {
                    String::new()
                };
                Ok(MathAst::Delimited {
                    left,
                    right,
                    body: Box::new(body),
                })
            }
            "begin" => {
                let env = self.parse_braced_raw()?;
                if env == "cases" {
                    self.parse_cases_env()
                } else if let Some(style) = MatrixStyle::from_env_name(&env) {
                    self.parse_matrix_env(&env, style)
                } else {
                    Ok(self.consume_opaque_env(cmd_start, &env))
                }
            }
            "text" | "textrm" | "mbox" => {
                let txt = self.parse_braced_raw()?;
                Ok(MathAst::Text(txt))
            }
            "limits" | "nolimits" | "displaystyle" | "textstyle" | "quad" | "qquad" => {
                Ok(MathAst::Row(Vec::new()))
            }
            _ => {
                if let Some(kind) = AccentKind::from_latex_name(name) {
                    self.enter_depth()?;
                    let res = self.parse_required_arg().map(|base| MathAst::Accent {
                        kind,
                        base: Box::new(base),
                    });
                    self.leave_depth();
                    res
                } else if let Some(op_str) = latex_nary_to_unicode(name) {
                    let op = op_str.to_string();
                    let mut lower: Option<Box<MathAst>> = None;
                    let mut upper: Option<Box<MathAst>> = None;
                    loop {
                        let saved = self.pos;
                        self.skip_ws();
                        if self.starts_with("\\limits") {
                            self.pos += "\\limits".len();
                            continue;
                        }
                        match self.peek() {
                            Some('_') if lower.is_none() => {
                                self.bump();
                                lower = Some(Box::new(self.parse_required_arg()?));
                            }
                            Some('^') if upper.is_none() => {
                                self.bump();
                                upper = Some(Box::new(self.parse_required_arg()?));
                            }
                            _ => {
                                self.pos = saved;
                                break;
                            }
                        }
                    }
                    let body = self.parse_nary_body(stop_tokens)?;
                    Ok(MathAst::Nary {
                        op,
                        lower,
                        upper,
                        body: Box::new(body),
                    })
                } else if let Some(sym) = latex_ident_to_unicode(name) {
                    Ok(MathAst::Ident(sym.to_string()))
                } else if let Some(op) = latex_operator_to_unicode(name) {
                    Ok(MathAst::Operator(op.to_string()))
                } else if is_standard_function(name) {
                    Ok(MathAst::Ident(name.to_string()))
                } else {
                    // Unknown macro: capture optional `[...]` and `{...}` arguments verbatim into OpaqueTex.
                    self.capture_opaque_macro(cmd_start)
                }
            }
        }
    }

    fn parse_nary_body(&mut self, stop_tokens: &[&str]) -> Result<MathAst, MathError> {
        self.enter_depth()?;
        let res = (|| {
            let mut items = Vec::new();
            loop {
                let saved = self.pos;
                self.skip_ws();
                if self.is_eof()
                    || self.peek() == Some('}')
                    || stop_tokens.iter().any(|t| self.starts_with(t))
                {
                    self.pos = saved;
                    break;
                }
                // Stop n-ary body at top-level relational or additive operators when we already have a term.
                if !items.is_empty()
                    && matches!(self.peek(), Some('=') | Some('+') | Some('-') | Some(','))
                {
                    self.pos = saved;
                    break;
                }
                let atom = self.parse_atom_with_scripts(stop_tokens)?;
                if atom.is_empty() {
                    break;
                }
                items.push(atom);
            }
            Ok(MathAst::from_items(items))
        })();
        self.leave_depth();
        res
    }

    fn parse_delimiter_token(&mut self) -> String {
        self.skip_ws();
        match self.peek() {
            Some('.') => {
                self.bump();
                String::new()
            }
            Some('\\') => {
                self.bump();
                if let Some(c) = self.peek() {
                    if !c.is_ascii_alphabetic() {
                        self.bump();
                        return match c {
                            '|' => "‖".to_string(),
                            _ => c.to_string(),
                        };
                    }
                }
                let start = self.pos;
                while let Some(c) = self.peek() {
                    if c.is_ascii_alphabetic() {
                        self.bump();
                    } else {
                        break;
                    }
                }
                match &self.src[start..self.pos] {
                    "langle" => "⟨".to_string(),
                    "rangle" => "⟩".to_string(),
                    "lfloor" => "⌊".to_string(),
                    "rfloor" => "⌋".to_string(),
                    "lceil" => "⌈".to_string(),
                    "rceil" => "⌉".to_string(),
                    "lvert" | "rvert" | "vert" => "|".to_string(),
                    "lVert" | "rVert" | "Vert" => "‖".to_string(),
                    other => format!("\\{other}"),
                }
            }
            Some(c) => {
                self.bump();
                c.to_string()
            }
            None => String::new(),
        }
    }

    fn parse_matrix_env(&mut self, env: &str, style: MatrixStyle) -> Result<MathAst, MathError> {
        self.enter_depth()?;
        let res = (|| {
            let end_tag = format!("\\end{{{env}}}");
            let mut rows: Vec<Vec<MathAst>> = Vec::new();
            let mut current_row: Vec<MathAst> = Vec::new();

            loop {
                let cell = self.parse_row_until(&["&", "\\\\", end_tag.as_str()])?;
                current_row.push(cell);
                self.skip_ws();
                if self.starts_with("&") {
                    self.pos += 1;
                } else if self.starts_with("\\\\") {
                    self.pos += 2;
                    rows.push(std::mem::take(&mut current_row));
                    self.skip_ws();
                    if self.starts_with(end_tag.as_str()) {
                        self.pos += end_tag.len();
                        break;
                    }
                } else if self.starts_with(end_tag.as_str()) {
                    self.pos += end_tag.len();
                    if !(current_row.len() == 1 && current_row[0].is_empty() && !rows.is_empty()) {
                        rows.push(current_row);
                    }
                    break;
                } else {
                    rows.push(current_row);
                    break;
                }
            }

            Ok(MathAst::Matrix { style, rows })
        })();
        self.leave_depth();
        res
    }

    fn parse_cases_env(&mut self) -> Result<MathAst, MathError> {
        self.enter_depth()?;
        let res = (|| {
            let end_tag = "\\end{cases}";
            let mut branches: Vec<(MathAst, Option<MathAst>)> = Vec::new();

            loop {
                let val = self.parse_row_until(&["&", "\\\\", end_tag])?;
                self.skip_ws();
                let cond = if self.starts_with("&") {
                    self.pos += 1;
                    Some(self.parse_row_until(&["\\\\", end_tag])?)
                } else {
                    None
                };
                if !(val.is_empty() && cond.is_none() && !branches.is_empty()) {
                    branches.push((val, cond));
                }
                self.skip_ws();
                if self.starts_with("\\\\") {
                    self.pos += 2;
                    self.skip_ws();
                    if self.starts_with(end_tag) {
                        self.pos += end_tag.len();
                        break;
                    }
                } else if self.starts_with(end_tag) {
                    self.pos += end_tag.len();
                    break;
                } else {
                    break;
                }
            }

            Ok(MathAst::Cases(branches))
        })();
        self.leave_depth();
        res
    }

    fn consume_opaque_env(&mut self, start: usize, env: &str) -> MathAst {
        let end_tag = format!("\\end{{{env}}}");
        if let Some(rel) = self.rest().find(&end_tag) {
            self.pos += rel + end_tag.len();
        } else {
            self.pos = self.src.len();
        }
        MathAst::OpaqueTex(self.src[start..self.pos].to_string())
    }

    fn capture_opaque_macro(&mut self, start: usize) -> Result<MathAst, MathError> {
        // Consume immediately adjacent optional `[...]` and braced `{...}` arguments
        // so macros like `\mathbb{R}` or `\customop[k]{x}{y}` stay intact in one OpaqueTex node.
        loop {
            let saved = self.pos;
            match self.peek() {
                Some('[') => {
                    self.bump();
                    let mut depth = 1usize;
                    while let Some(c) = self.peek() {
                        match c {
                            '[' => {
                                depth += 1;
                                if self.depth.saturating_add(depth) > MAX_MATH_DEPTH {
                                    return Err(MathError::RecursionLimitExceeded);
                                }
                                self.bump();
                            }
                            ']' => {
                                depth -= 1;
                                self.bump();
                                if depth == 0 {
                                    break;
                                }
                            }
                            _ => {
                                self.bump();
                            }
                        }
                    }
                }
                Some('{') => {
                    self.bump();
                    let mut depth = 1usize;
                    while let Some(c) = self.peek() {
                        match c {
                            '\\' => {
                                self.bump();
                                self.bump();
                            }
                            '{' => {
                                depth += 1;
                                if self.depth.saturating_add(depth) > MAX_MATH_DEPTH {
                                    return Err(MathError::RecursionLimitExceeded);
                                }
                                self.bump();
                            }
                            '}' => {
                                depth -= 1;
                                self.bump();
                                if depth == 0 {
                                    break;
                                }
                            }
                            _ => {
                                self.bump();
                            }
                        }
                    }
                }
                _ => {
                    self.pos = saved;
                    break;
                }
            }
        }
        Ok(MathAst::OpaqueTex(self.src[start..self.pos].to_string()))
    }
}

fn emit_latex(ast: &MathAst, out: &mut String) {
    match ast {
        MathAst::Row(items) => {
            for (i, item) in items.iter().enumerate() {
                if i > 0 && needs_space_between(&items[i - 1], item, out) {
                    out.push(' ');
                }
                emit_latex(item, out);
            }
        }
        MathAst::Ident(name) => {
            if let Some(cmd) = unicode_ident_to_latex(name) {
                out.push_str(cmd);
            } else if is_standard_function(name) {
                out.push('\\');
                out.push_str(name);
            } else {
                out.push_str(name);
            }
        }
        MathAst::Number(num) => out.push_str(num),
        MathAst::Operator(op) => {
            if let Some(cmd) = unicode_operator_to_latex(op) {
                out.push_str(cmd);
            } else if op == "{" || op == "}" {
                out.push('\\');
                out.push_str(op);
            } else if op == "‖" {
                out.push_str("\\|");
            } else {
                out.push_str(op);
            }
        }
        MathAst::Frac { num, den } => {
            out.push_str("\\frac{");
            emit_latex(num, out);
            out.push_str("}{");
            emit_latex(den, out);
            out.push('}');
        }
        MathAst::Sqrt { radicand, index } => {
            out.push_str("\\sqrt");
            if let Some(idx) = index {
                out.push('[');
                emit_latex(idx, out);
                out.push(']');
            }
            out.push('{');
            emit_latex(radicand, out);
            out.push('}');
        }
        MathAst::Script { base, sub, sup } => {
            let needs_braces = matches!(
                base.as_ref(),
                MathAst::Row(_) | MathAst::Script { .. } | MathAst::Operator(_)
            );
            if needs_braces {
                out.push('{');
                emit_latex(base, out);
                out.push('}');
            } else {
                emit_latex(base, out);
            }
            if let Some(s) = sub {
                out.push_str("_{");
                emit_latex(s, out);
                out.push('}');
            }
            if let Some(s) = sup {
                out.push_str("^{");
                emit_latex(s, out);
                out.push('}');
            }
        }
        MathAst::Nary {
            op,
            lower,
            upper,
            body,
        } => {
            if let Some(cmd) = unicode_nary_to_latex(op) {
                out.push_str(cmd);
            } else {
                out.push_str(op);
            }
            if let Some(l) = lower {
                out.push_str("_{");
                emit_latex(l, out);
                out.push('}');
            }
            if let Some(u) = upper {
                out.push_str("^{");
                emit_latex(u, out);
                out.push('}');
            }
            if !body.is_empty() {
                out.push(' ');
                emit_latex(body, out);
            }
        }
        MathAst::Delimited { left, right, body } => {
            out.push_str("\\left");
            emit_latex_delimiter(left, out);
            emit_latex(body, out);
            out.push_str("\\right");
            emit_latex_delimiter(right, out);
        }
        MathAst::Matrix { style, rows } => {
            let env = style.env_name();
            out.push_str("\\begin{");
            out.push_str(env);
            out.push('}');
            for (r_idx, row) in rows.iter().enumerate() {
                if r_idx > 0 {
                    out.push_str(" \\\\ ");
                }
                for (c_idx, cell) in row.iter().enumerate() {
                    if c_idx > 0 {
                        out.push_str(" & ");
                    }
                    emit_latex(cell, out);
                }
            }
            out.push_str("\\end{");
            out.push_str(env);
            out.push('}');
        }
        MathAst::Cases(branches) => {
            out.push_str("\\begin{cases}");
            for (idx, (val, cond)) in branches.iter().enumerate() {
                if idx > 0 {
                    out.push_str(" \\\\ ");
                }
                emit_latex(val, out);
                if let Some(c) = cond {
                    out.push_str(" & ");
                    emit_latex(c, out);
                }
            }
            out.push_str("\\end{cases}");
        }
        MathAst::Accent { kind, base } => {
            out.push_str(kind.latex_cmd());
            out.push('{');
            emit_latex(base, out);
            out.push('}');
        }
        MathAst::Text(text) => {
            out.push_str("\\text{");
            out.push_str(text);
            out.push('}');
        }
        MathAst::OpaqueTex(raw) => {
            out.push_str(raw);
        }
    }
}

fn emit_latex_delimiter(delim: &str, out: &mut String) {
    match delim {
        "" => out.push('.'),
        "{" => out.push_str("\\{"),
        "}" => out.push_str("\\}"),
        "⟨" => out.push_str("\\langle "),
        "⟩" => out.push_str("\\rangle "),
        "⌊" => out.push_str("\\lfloor "),
        "⌋" => out.push_str("\\rfloor "),
        "⌈" => out.push_str("\\lceil "),
        "⌉" => out.push_str("\\rceil "),
        "‖" => out.push_str("\\|"),
        other => out.push_str(other),
    }
}

fn needs_space_between(_prev: &MathAst, next: &MathAst, out: &str) -> bool {
    let ends_with_cmd = out.rfind('\\').is_some_and(|idx| {
        out[idx + 1..].chars().all(|c| c.is_ascii_alphabetic()) && idx + 1 < out.len()
    });
    if ends_with_cmd {
        return matches!(
            next,
            MathAst::Ident(_) | MathAst::Number(_) | MathAst::Script { .. }
        );
    }
    false
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_200_nested_braces_with_recursion_limit_exceeded() {
        let depth = 200;
        let mut hostile = String::with_capacity(depth * 2 + 1);
        for _ in 0..depth {
            hostile.push('{');
        }
        hostile.push('x');
        for _ in 0..depth {
            hostile.push('}');
        }

        assert_eq!(
            try_latex_to_ast(&hostile),
            Err(MathError::RecursionLimitExceeded)
        );
        // Infallible wrapper degrades cleanly to OpaqueTex without stack overflow.
        assert!(matches!(latex_to_ast(&hostile), MathAst::OpaqueTex(_)));
    }

    #[test]
    fn rejects_deeply_nested_fractions_with_recursion_limit_exceeded() {
        let depth = 200;
        let mut hostile = String::new();
        for _ in 0..depth {
            hostile.push_str(r"\frac{1}{");
        }
        hostile.push('x');
        for _ in 0..depth {
            hostile.push('}');
        }

        assert_eq!(
            try_latex_to_ast(&hostile),
            Err(MathError::RecursionLimitExceeded)
        );
    }
}
