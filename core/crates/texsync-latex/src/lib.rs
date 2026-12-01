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

//! `texsync-latex`: Incremental LaTeX parser and lossless round-trip emitter for TeXSync v4.
//!
//! Parses LaTeX into [`texsync_ir::IrDocument`] with zero loss—preserving unknown
//! macros and environments verbatim inside [`texsync_ir::RawTex`]—and emits valid
//! LaTeX back via [`emit_latex`].

pub mod emitter;
pub mod incremental;

pub use emitter::emit_latex;
pub use incremental::{
    IncrementalLatexEngine, IncrementalPatch, ParseError, PatchOp, TextEdit,
};
