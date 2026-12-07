// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! `texsync-math` — Bidirectional LaTeX <-> `MathAst` <-> Office Math (OMML) crate.
//!
//! Provides:
//! - [`MathAst`]: Canonical AST covering fractions, roots, scripts, n-ary operators,
//!   delimiters, matrices, piecewise cases, accents, text runs, and lossless [`MathAst::OpaqueTex`].
//! - [`try_latex_to_ast`] / [`latex_to_ast`] / [`ast_to_latex`]: Depth-bounded LaTeX math
//!   parsing (`MAX_MATH_DEPTH = 64`) and canonical emission.
//! - [`ast_to_omml`] / [`omml_to_ast`]: Valid Office Math XML (`m:oMath`, `m:f`, `m:rad`,
//!   `m:sSubSup`, `m:nary`, `m:m`, `m:d`, `m:acc`, `m:r`) serialization and depth-bounded
//!   parsing (`MAX_XML_DEPTH = 128`).
//! - Optional `tex2word-math` feature adapter for plugging in external LaTeX-to-OMML engines.

#![forbid(unsafe_code)]

pub mod ast;
pub mod latex_parser;
pub mod omml;

pub use ast::{AccentKind, MathAst, MathError, MatrixStyle};
pub use latex_parser::{MAX_MATH_DEPTH, ast_to_latex, latex_to_ast, try_latex_to_ast};
pub use omml::{
    MAX_XML_DEPTH, OMML_NAMESPACE, ast_to_omml, ast_to_omml_fragment, ast_to_omml_para,
    omml_to_ast,
};

/// Convenience helper: converts LaTeX math directly to an OMML `<m:oMath>` element.
#[must_use]
pub fn latex_to_omml(latex: &str) -> String {
    let ast = latex_to_ast(latex);
    ast_to_omml(&ast)
}

/// Fallible helper: converts LaTeX math to an OMML `<m:oMath>` element, enforcing
/// [`MAX_MATH_DEPTH`].
///
/// # Errors
/// Returns [`MathError::RecursionLimitExceeded`] if `latex` exceeds [`MAX_MATH_DEPTH`].
pub fn try_latex_to_omml(latex: &str) -> Result<String, MathError> {
    let ast = try_latex_to_ast(latex)?;
    Ok(ast_to_omml(&ast))
}

/// Convenience helper: converts an OMML `<m:oMath>` element directly to canonical LaTeX.
///
/// # Errors
/// Returns [`MathError`] if the OMML XML is malformed or exceeds [`MAX_XML_DEPTH`].
pub fn omml_to_latex(omml_xml: &str) -> Result<String, MathError> {
    let ast = omml_to_ast(omml_xml)?;
    Ok(ast_to_latex(&ast))
}

/// Optional adapter bridging `texsync-math` to an external `tex2word-math` engine.
#[cfg(feature = "tex2word-math")]
pub mod tex2word_adapter {
    use crate::ast::{MathAst, MathError};
    use crate::{ast_to_omml, omml_to_ast, try_latex_to_ast};

    /// Backend contract for delegating LaTeX -> OMML conversion to `tex2word-math`.
    pub trait Tex2WordMathBackend {
        /// Converts a LaTeX math string into an `<m:oMath>` XML string.
        ///
        /// # Errors
        /// Returns an error string when the external backend cannot convert `latex`.
        fn convert_latex_to_omml(&self, latex: &str) -> Result<String, String>;
    }

    /// Built-in fallback backend implementing [`Tex2WordMathBackend`] via `texsync-math`.
    #[derive(Debug, Default, Clone, Copy)]
    pub struct BuiltinTex2WordFallback;

    impl Tex2WordMathBackend for BuiltinTex2WordFallback {
        fn convert_latex_to_omml(&self, latex: &str) -> Result<String, String> {
            let ast = try_latex_to_ast(latex).map_err(|err| err.to_string())?;
            Ok(ast_to_omml(&ast))
        }
    }

    /// Adapter that invokes a `tex2word-math` backend and normalizes the output into [`MathAst`],
    /// falling back to `texsync-math`'s native parser if the external backend rejects a custom macro.
    #[derive(Debug)]
    pub struct Tex2WordMathAdapter<B: Tex2WordMathBackend = BuiltinTex2WordFallback> {
        backend: B,
        fallback_to_opaque: bool,
    }

    impl Default for Tex2WordMathAdapter<BuiltinTex2WordFallback> {
        fn default() -> Self {
            Self::new(BuiltinTex2WordFallback)
        }
    }

    impl<B: Tex2WordMathBackend> Tex2WordMathAdapter<B> {
        /// Creates a new adapter with opaque fallback enabled by default.
        #[must_use]
        pub fn new(backend: B) -> Self {
            Self {
                backend,
                fallback_to_opaque: true,
            }
        }

        /// Configures whether unrecognized macros fall back to `texsync-math` (`OpaqueTex`).
        #[must_use]
        pub fn with_opaque_fallback(mut self, enabled: bool) -> Self {
            self.fallback_to_opaque = enabled;
            self
        }

        /// Converts LaTeX to OMML using the configured backend.
        ///
        /// # Errors
        /// Returns [`MathError::RecursionLimitExceeded`] or [`MathError::AdapterError`].
        pub fn to_omml(&self, latex: &str) -> Result<String, MathError> {
            match self.backend.convert_latex_to_omml(latex) {
                Ok(xml) => Ok(xml),
                Err(_) if self.fallback_to_opaque => {
                    let ast = try_latex_to_ast(latex)?;
                    Ok(ast_to_omml(&ast))
                }
                Err(err) => Err(MathError::AdapterError(err)),
            }
        }

        /// Converts LaTeX via the backend and parses the resulting OMML back into [`MathAst`].
        ///
        /// # Errors
        /// Returns [`MathError`] if conversion or OMML parsing fails.
        pub fn to_ast(&self, latex: &str) -> Result<MathAst, MathError> {
            let xml = self.to_omml(latex)?;
            omml_to_ast(&xml)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn round_trip_ast(latex: &str) -> (MathAst, String, MathAst, String) {
        let ast1 = try_latex_to_ast(latex).expect("valid LaTeX math must parse");
        let omml = ast_to_omml(&ast1);
        let ast2 = omml_to_ast(&omml).expect("OMML produced by ast_to_omml must parse cleanly");
        let latex2 = ast_to_latex(&ast2);
        (ast1, omml, ast2, latex2)
    }

    #[test]
    fn round_trip_quadratic_formula() {
        let input = r"x = \frac{-b \pm \sqrt{b^{2} - 4ac}}{2a}";
        let (ast1, omml, ast2, latex2) = round_trip_ast(input);
        assert!(omml.contains("<m:oMath"));
        assert!(omml.contains("<m:f>"));
        assert!(omml.contains("<m:rad>"));
        assert!(omml.contains("<m:sSup>"));
        assert_eq!(ast1, ast2);
        assert_eq!(latex_to_ast(&latex2), ast1);
    }

    #[test]
    fn round_trip_nth_root_and_sub_sup() {
        let input = r"x_{i}^{2} + \sqrt[3]{y_{n}}";
        let (ast1, omml, ast2, latex2) = round_trip_ast(input);
        assert!(omml.contains("<m:sSubSup>"));
        assert!(omml.contains("<m:deg>"));
        assert_eq!(ast1, ast2);
        assert_eq!(latex_to_ast(&latex2), ast1);
    }

    #[test]
    fn round_trip_nary_sum_and_integral() {
        let input = r"\sum_{i=1}^{n} x_{i}^{2}";
        let (ast1, omml, ast2, latex2) = round_trip_ast(input);
        assert!(omml.contains("<m:nary>"));
        assert!(omml.contains("m:val=\"∑\""));
        assert_eq!(ast1, ast2);
        assert_eq!(latex_to_ast(&latex2), ast1);

        let integral = r"\int_{0}^{\infty} e^{-x} dx";
        let (i_ast1, i_omml, i_ast2, i_latex2) = round_trip_ast(integral);
        assert!(i_omml.contains("<m:nary>"));
        assert!(i_omml.contains("m:val=\"∫\""));
        assert_eq!(i_ast1, i_ast2);
        assert_eq!(latex_to_ast(&i_latex2), i_ast1);
    }

    #[test]
    fn round_trip_delimited_and_matrix() {
        let input = r"\left( \begin{pmatrix} a & b \\ c & d \end{pmatrix} \right)";
        let (ast1, omml, ast2, latex2) = round_trip_ast(input);
        assert!(omml.contains("<m:d>"));
        assert!(omml.contains("<m:m>"));
        assert!(omml.contains("<m:mr>"));
        assert_eq!(ast1, ast2);
        assert_eq!(latex_to_ast(&latex2), ast1);
    }

    #[test]
    fn round_trip_cases_and_text() {
        let input =
            r"f(x) = \begin{cases} x^{2} & \text{if } x \geq 0 \\ -x & \text{otherwise} \end{cases}";
        let (ast1, omml, ast2, latex2) = round_trip_ast(input);
        assert!(omml.contains("<m:nor/>"));
        assert!(omml.contains("m:begChr m:val=\"{\""));
        assert_eq!(ast1, ast2);
        assert_eq!(latex_to_ast(&latex2), ast1);
    }

    #[test]
    fn round_trip_accents_and_greek() {
        let input = r"\hat{\theta} + \vec{v} = \alpha";
        let (ast1, omml, ast2, latex2) = round_trip_ast(input);
        assert!(omml.contains("<m:acc>"));
        assert!(omml.contains("θ"));
        assert!(omml.contains("α"));
        assert_eq!(ast1, ast2);
        assert_eq!(latex_to_ast(&latex2), ast1);
    }

    #[test]
    fn preserves_unknown_macros_in_opaque_tex_without_failing() {
        let input = r"\customTensor[k]{A}{B} + \mathbb{R}^{n}";
        let (ast1, omml, ast2, latex2) = round_trip_ast(input);
        assert_eq!(ast1.opaque_count(), 2);
        assert!(omml.contains("texsync:opaque"));
        assert_eq!(ast1, ast2);
        assert!(latex2.contains(r"\customTensor[k]{A}{B}"));
        assert!(latex2.contains(r"\mathbb{R}"));
        assert_eq!(latex_to_ast(&latex2), ast1);
    }

    #[test]
    fn omml_para_round_trip() {
        let ast = latex_to_ast(r"\frac{\alpha}{\beta}");
        let para = ast_to_omml_para(&ast);
        assert!(para.starts_with("<m:oMathPara"));
        let parsed = omml_to_ast(&para).expect("m:oMathPara should parse");
        assert_eq!(parsed, ast);
    }

    #[cfg(feature = "tex2word-math")]
    #[test]
    fn tex2word_adapter_round_trip() {
        let adapter = tex2word_adapter::Tex2WordMathAdapter::default();
        let debug_repr = format!("{adapter:?}");
        assert!(debug_repr.contains("Tex2WordMathAdapter"));
        let ast = adapter
            .to_ast(r"\frac{1}{2} + \unknownMacro{z}")
            .expect("adapter should convert and parse");
        assert_eq!(ast.opaque_count(), 1);
    }
}
