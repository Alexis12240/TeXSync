//! Puente matemático bidireccional: LaTeX <-> MathAst <-> OMML (m:oMath).

use serde::{Deserialize, Serialize};
use thiserror::Error;

#[derive(Debug, Error)]
pub enum MathError {
    #[error("error al analizar LaTeX matemático: {0}")]
    LatexParse(String),
    #[error("error al analizar OMML: {0}")]
    OmmlParse(String),
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub enum MathAst {
    Row(Vec<MathAst>),
    Ident(String),
    Number(String),
    Operator(String),
    Frac { num: Box<MathAst>, den: Box<MathAst>, bevelled: bool },
    Sqrt { index: Option<Box<MathAst>>, radicand: Box<MathAst> },
    Script {
        base: Box<MathAst>,
        sub: Option<Box<MathAst>>,
        sup: Option<Box<MathAst>>,
    },
    Nary {
        op: String,
        lower: Option<Box<MathAst>>,
        upper: Option<Box<MathAst>>,
        body: Box<MathAst>,
    },
    Delimited { open: String, close: String, body: Box<MathAst> },
    Matrix { env: String, rows: Vec<Vec<MathAst>> },
    Text(String),
    /// Subexpresión no mapeada preservada sin pérdida.
    OpaqueTex(String),
}

/// Contrato para conectar tex2word-math (MIT) y el parser inverso OMML -> LaTeX.
pub trait MathBridge {
    fn latex_to_ast(&self, latex: &str) -> Result<MathAst, MathError>;
    fn ast_to_omml(&self, ast: &MathAst) -> Result<String, MathError>;
    fn omml_to_ast(&self, omml_xml: &str) -> Result<MathAst, MathError>;
    fn ast_to_latex(&self, ast: &MathAst) -> Result<String, MathError>;
}
