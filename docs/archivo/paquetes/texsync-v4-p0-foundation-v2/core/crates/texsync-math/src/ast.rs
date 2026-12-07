// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Canonical mathematical Abstract Syntax Tree (`MathAst`) for TeXSync v4.
//!
//! Designed for lossless round-trip conversion between LaTeX math expressions
//! and Office Math Markup Language (OMML), preserving unknown or custom TeX
//! macros in [`MathAst::OpaqueTex`] without failing.

use std::fmt;

/// Error type returned by math parsing or conversion operations.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum MathError {
    /// Malformed or unexpected OMML XML input.
    InvalidOmml { message: String, position: usize },
    /// Unexpected end of input while parsing XML/OMML.
    UnexpectedEof { context: String },
    /// Input exceeded maximum permitted recursion/nesting depth (`MAX_MATH_DEPTH` / `MAX_XML_DEPTH`).
    RecursionLimitExceeded,
    /// External backend adapter error (e.g., `tex2word-math` feature).
    AdapterError(String),
}

impl fmt::Display for MathError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::InvalidOmml { message, position } => {
                write!(f, "invalid OMML at byte {position}: {message}")
            }
            Self::UnexpectedEof { context } => {
                write!(f, "unexpected end of OMML input while parsing {context}")
            }
            Self::RecursionLimitExceeded => {
                write!(f, "maximum math/XML nesting depth exceeded")
            }
            Self::AdapterError(msg) => write!(f, "math adapter error: {msg}"),
        }
    }
}

impl std::error::Error for MathError {}

/// Visual delimiter style for LaTeX matrix environments.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default)]
pub enum MatrixStyle {
    /// `\begin{matrix}` — no delimiters.
    #[default]
    Plain,
    /// `\begin{pmatrix}` — parentheses `(...)`.
    Paren,
    /// `\begin{bmatrix}` — square brackets `[...]`.
    Bracket,
    /// `\begin{Bmatrix}` — curly braces `{...}`.
    Brace,
    /// `\begin{vmatrix}` — single vertical bars `|...|`.
    VBar,
    /// `\begin{Vmatrix}` — double vertical bars `‖...‖`.
    DoubleVBar,
}

impl MatrixStyle {
    /// Returns the LaTeX environment name for this matrix style.
    #[must_use]
    pub const fn env_name(self) -> &'static str {
        match self {
            Self::Plain => "matrix",
            Self::Paren => "pmatrix",
            Self::Bracket => "bmatrix",
            Self::Brace => "Bmatrix",
            Self::VBar => "vmatrix",
            Self::DoubleVBar => "Vmatrix",
        }
    }

    /// Parses a LaTeX matrix environment name into a [`MatrixStyle`].
    #[must_use]
    pub fn from_env_name(name: &str) -> Option<Self> {
        match name {
            "matrix" | "smallmatrix" => Some(Self::Plain),
            "pmatrix" => Some(Self::Paren),
            "bmatrix" => Some(Self::Bracket),
            "Bmatrix" => Some(Self::Brace),
            "vmatrix" => Some(Self::VBar),
            "Vmatrix" => Some(Self::DoubleVBar),
            _ => None,
        }
    }

    /// Returns the matching `(left, right)` OMML delimiter characters, if any.
    #[must_use]
    pub const fn delimiters(self) -> Option<(&'static str, &'static str)> {
        match self {
            Self::Plain => None,
            Self::Paren => Some(("(", ")")),
            Self::Bracket => Some(("[", "]")),
            Self::Brace => Some(("{", "}")),
            Self::VBar => Some(("|", "|")),
            Self::DoubleVBar => Some(("‖", "‖")),
        }
    }

    /// Maps a pair of OMML delimiter characters back to a [`MatrixStyle`].
    #[must_use]
    pub fn from_delimiters(left: &str, right: &str) -> Option<Self> {
        match (left, right) {
            ("(", ")") => Some(Self::Paren),
            ("[", "]") => Some(Self::Bracket),
            ("{", "}") => Some(Self::Brace),
            ("|", "|") => Some(Self::VBar),
            ("‖", "‖") | ("||", "||") => Some(Self::DoubleVBar),
            _ => None,
        }
    }
}

/// Supported mathematical accents.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum AccentKind {
    Hat,
    Bar,
    Vec,
    Tilde,
    Dot,
    DDot,
    Acute,
    Grave,
    Breve,
    Check,
}

impl AccentKind {
    /// Returns the canonical LaTeX command (including leading backslash).
    #[must_use]
    pub const fn latex_cmd(self) -> &'static str {
        match self {
            Self::Hat => "\\hat",
            Self::Bar => "\\bar",
            Self::Vec => "\\vec",
            Self::Tilde => "\\tilde",
            Self::Dot => "\\dot",
            Self::DDot => "\\ddot",
            Self::Acute => "\\acute",
            Self::Grave => "\\grave",
            Self::Breve => "\\breve",
            Self::Check => "\\check",
        }
    }

    /// Parses a LaTeX accent command (without leading backslash).
    #[must_use]
    pub fn from_latex_name(name: &str) -> Option<Self> {
        match name {
            "hat" | "widehat" => Some(Self::Hat),
            "bar" | "overline" => Some(Self::Bar),
            "vec" | "overrightarrow" => Some(Self::Vec),
            "tilde" | "widetilde" => Some(Self::Tilde),
            "dot" => Some(Self::Dot),
            "ddot" => Some(Self::DDot),
            "acute" => Some(Self::Acute),
            "grave" => Some(Self::Grave),
            "breve" => Some(Self::Breve),
            "check" => Some(Self::Check),
            _ => None,
        }
    }

    /// Returns the Unicode combining character used in OMML `<m:accPr><m:chr>`.
    #[must_use]
    pub const fn omml_char(self) -> &'static str {
        match self {
            Self::Hat => "\u{0302}",
            Self::Bar => "\u{0304}",
            Self::Vec => "\u{20D7}",
            Self::Tilde => "\u{0303}",
            Self::Dot => "\u{0307}",
            Self::DDot => "\u{0308}",
            Self::Acute => "\u{0301}",
            Self::Grave => "\u{0300}",
            Self::Breve => "\u{0306}",
            Self::Check => "\u{030C}",
        }
    }

    /// Maps an OMML `<m:chr m:val="..."/>` value back to [`AccentKind`].
    #[must_use]
    pub fn from_omml_char(ch: &str) -> Option<Self> {
        match ch {
            "\u{0302}" | "^" => Some(Self::Hat),
            "\u{0304}" | "\u{0305}" | "¯" => Some(Self::Bar),
            "\u{20D7}" | "→" => Some(Self::Vec),
            "\u{0303}" | "~" => Some(Self::Tilde),
            "\u{0307}" | "˙" => Some(Self::Dot),
            "\u{0308}" | "¨" => Some(Self::DDot),
            "\u{0301}" | "´" => Some(Self::Acute),
            "\u{0300}" | "`" => Some(Self::Grave),
            "\u{0306}" | "˘" => Some(Self::Breve),
            "\u{030C}" | "ˇ" => Some(Self::Check),
            _ => None,
        }
    }
}

/// Core mathematical Abstract Syntax Tree shared across LaTeX and OMML codecs.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum MathAst {
    /// Horizontal sequence of child expressions.
    Row(Vec<MathAst>),
    /// Mathematical identifier (variable, Greek symbol, function name).
    Ident(String),
    /// Numeric literal (integer or decimal).
    Number(String),
    /// Mathematical operator or relation (`+`, `-`, `=`, `≤`, `×`, etc.).
    Operator(String),
    /// Fraction with numerator and denominator (`\frac{num}{den}` / `m:f`).
    Frac {
        num: Box<MathAst>,
        den: Box<MathAst>,
    },
    /// Radical / root (`\sqrt[index]{radicand}` / `m:rad`).
    Sqrt {
        radicand: Box<MathAst>,
        index: Option<Box<MathAst>>,
    },
    /// Base with optional subscript and/or superscript (`m:sSub`, `m:sSup`, `m:sSubSup`).
    Script {
        base: Box<MathAst>,
        sub: Option<Box<MathAst>>,
        sup: Option<Box<MathAst>>,
    },
    /// N-ary operator (`\sum`, `\prod`, `\int`, etc. / `m:nary`).
    Nary {
        op: String,
        lower: Option<Box<MathAst>>,
        upper: Option<Box<MathAst>>,
        body: Box<MathAst>,
    },
    /// Delimited expression (`\left( ... \right)` / `m:d`).
    Delimited {
        left: String,
        right: String,
        body: Box<MathAst>,
    },
    /// Matrix (`\begin{pmatrix}...\end{pmatrix}` / `m:m`).
    Matrix {
        style: MatrixStyle,
        rows: Vec<Vec<MathAst>>,
    },
    /// Piecewise function (`\begin{cases}...\end{cases}`): list of `(value, optional condition)`.
    Cases(Vec<(MathAst, Option<MathAst>)>),
    /// Accented base expression (`\hat{x}`, `\vec{v}` / `m:acc`).
    Accent {
        kind: AccentKind,
        base: Box<MathAst>,
    },
    /// Upright text inside math (`\text{...}` / `m:r` with `m:nor`).
    Text(String),
    /// Unknown or unmodeled LaTeX macro/construct preserved verbatim without error.
    OpaqueTex(String),
}

impl MathAst {
    /// Wraps a vector of nodes into a simplified [`MathAst`], collapsing single-element rows.
    #[must_use]
    pub fn from_items(mut items: Vec<MathAst>) -> Self {
        match items.len() {
            0 => Self::Row(Vec::new()),
            1 => items.pop().unwrap_or_else(|| Self::Row(Vec::new())),
            _ => Self::Row(items),
        }
    }

    /// Returns `true` if this node is an empty `Row`.
    #[must_use]
    pub fn is_empty(&self) -> bool {
        matches!(self, Self::Row(items) if items.is_empty())
    }

    /// Recursively counts how many `OpaqueTex` nodes are present in this AST.
    #[must_use]
    pub fn opaque_count(&self) -> usize {
        match self {
            Self::OpaqueTex(_) => 1,
            Self::Row(items) => items.iter().map(Self::opaque_count).sum(),
            Self::Frac { num, den } => num.opaque_count() + den.opaque_count(),
            Self::Sqrt { radicand, index } => {
                radicand.opaque_count() + index.as_deref().map_or(0, Self::opaque_count)
            }
            Self::Script { base, sub, sup } => {
                base.opaque_count()
                    + sub.as_deref().map_or(0, Self::opaque_count)
                    + sup.as_deref().map_or(0, Self::opaque_count)
            }
            Self::Nary {
                lower, upper, body, ..
            } => {
                lower.as_deref().map_or(0, Self::opaque_count)
                    + upper.as_deref().map_or(0, Self::opaque_count)
                    + body.opaque_count()
            }
            Self::Delimited { body, .. } | Self::Accent { base: body, .. } => body.opaque_count(),
            Self::Matrix { rows, .. } => rows
                .iter()
                .flat_map(|r| r.iter())
                .map(Self::opaque_count)
                .sum(),
            Self::Cases(branches) => branches
                .iter()
                .map(|(val, cond)| {
                    val.opaque_count() + cond.as_ref().map_or(0, Self::opaque_count)
                })
                .sum(),
            Self::Ident(_) | Self::Number(_) | Self::Operator(_) | Self::Text(_) => 0,
        }
    }
}
