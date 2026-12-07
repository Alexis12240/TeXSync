// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! TinyTeX distribution management, pure-Rust SHA-256 verification, and hardened
//! LaTeX/ChkTeX execution for TeXSync v4.
//!
//! This crate intentionally uses only `std` by default so offline builds,
//! integrity checks, and security-enforced compiler invocations work without
//! third-party runtime dependencies.

#![forbid(unsafe_code)]
#![warn(missing_debug_implementations)]

pub mod compiler;
pub mod installer;

pub use compiler::{
    CancelToken, CompileDiagnostic, CompileError, CompileOutput, CompileRequest,
    DEFAULT_COMPILE_TIMEOUT, DiagnosticSeverity, LatexCompiler, LatexEngine, MAX_CAPTURE_BYTES,
    parse_latex_diagnostics,
};
pub use installer::{
    ALLOWED_DOWNLOAD_HOSTS, DEFAULT_TINYTEX_INSTALLER_FILENAME, DistributionBinary,
    InstalledToolchain, InstallerError, Sha256Hasher, TinyTexConfig, TinyTexInstaller,
    constant_time_eq_hex, sha256_bytes, sha256_file, sha256_hex, verify_sha256,
};
