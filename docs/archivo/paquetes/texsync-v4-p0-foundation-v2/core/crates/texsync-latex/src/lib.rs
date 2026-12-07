// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! `texsync-latex`: Incremental LaTeX parser and lossless round-trip emitter for TeXSync v4.
//!
//! Parses LaTeX into [`texsync_ir::IrDocument`] with zero loss—preserving unknown
//! macros and environments verbatim inside [`texsync_ir::RawTex`]—and emits
//! security-escaped LaTeX back via [`emit_latex`].

#![forbid(unsafe_code)]

pub mod emitter;
pub mod incremental;

pub use emitter::emit_latex;
pub use incremental::{
    IncrementalLatexEngine, IncrementalPatch, ParseError, PatchOp, TextEdit,
};
