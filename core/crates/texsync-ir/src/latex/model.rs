// SPDX-License-Identifier: Apache-2.0
use std::collections::{BTreeMap, BTreeSet};
use std::ops::Range;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SourceEdit {
    pub span: Range<usize>,
    pub replacement: String,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub enum TypesettingEngine {
    #[default]
    Pdf,
    Xe,
    Lua,
}

#[derive(Debug, Default)]
pub struct ProjectSymbolTable {
    pub document_class: Option<String>,
    pub engine: TypesettingEngine,
    pub languages: BTreeSet<String>,
    pub packages: BTreeSet<String>,
    pub macros: BTreeMap<String, u8>,
    pub environments: BTreeMap<String, u8>,
    pub labels: BTreeSet<String>,
    pub citations: BTreeSet<String>,
    pub dependencies: BTreeMap<String, BTreeSet<String>>,
    pub has_bibliography: bool,
}
