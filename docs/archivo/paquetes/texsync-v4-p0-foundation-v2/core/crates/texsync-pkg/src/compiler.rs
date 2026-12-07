// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Hardened LaTeX (`pdflatex`, `lualatex`, `xelatex`) and `chktex` execution.
//!
//! Enforces mandatory TeXSync security controls:
//! - `-no-shell-escape`, `-interaction=nonstopmode`, `-halt-on-error`, `-file-line-error`
//! - `openout_any=p` and `openin_any=p` environment sandboxing
//! - Rejection of `--shell-escape` / `-enable-write18` and path-escaping arguments
//! - Validated working directory containment
//! - Hard wall-clock timeout, cooperative [`CancelToken`], and 4 MiB bounded output capture

use std::collections::BTreeMap;
use std::fmt;
use std::io::Read;
use std::path::{Component, Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::thread;
use std::time::{Duration, Instant};

use crate::installer::{DistributionBinary, InstalledToolchain};

/// Hard cap for captured `stdout` and `stderr` streams (4 MiB per stream).
pub const MAX_CAPTURE_BYTES: usize = 4 * 1024 * 1024;

/// Default hard timeout for a single LaTeX or ChkTeX process invocation.
pub const DEFAULT_COMPILE_TIMEOUT: Duration = Duration::from_secs(60);

/// Supported LaTeX compilation engines and linter.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub enum LatexEngine {
    /// `pdflatex`
    PdfLatex,
    /// `lualatex`
    LuaLatex,
    /// `xelatex`
    XeLatex,
    /// `chktex`
    ChkTex,
}

impl LatexEngine {
    /// Maps this engine to its corresponding [`DistributionBinary`].
    #[must_use]
    pub const fn as_binary(self) -> DistributionBinary {
        match self {
            Self::PdfLatex => DistributionBinary::PdfLatex,
            Self::LuaLatex => DistributionBinary::LuaLatex,
            Self::XeLatex => DistributionBinary::XeLatex,
            Self::ChkTex => DistributionBinary::ChkTex,
        }
    }

    /// Returns `true` for TeX compilation engines (as opposed to `chktex`).
    #[must_use]
    pub const fn is_tex_engine(self) -> bool {
        !matches!(self, Self::ChkTex)
    }
}

/// Cooperative cancellation token shared between the caller and [`LatexCompiler`].
#[derive(Debug, Clone, Default)]
pub struct CancelToken {
    cancelled: Arc<AtomicBool>,
}

impl CancelToken {
    /// Creates an active (non-cancelled) token.
    #[must_use]
    pub fn new() -> Self {
        Self::default()
    }

    /// Signals cancellation to any running compilation observing this token.
    pub fn cancel(&self) {
        self.cancelled.store(true, Ordering::SeqCst);
    }

    /// Returns `true` if [`CancelToken::cancel`] has been called.
    #[must_use]
    pub fn is_cancelled(&self) -> bool {
        self.cancelled.load(Ordering::SeqCst)
    }
}

/// Severity of a parsed LaTeX or ChkTeX diagnostic.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub enum DiagnosticSeverity {
    /// Fatal or compilation-halting error.
    Error,
    /// Non-fatal warning.
    Warning,
}

/// Structured diagnostic extracted from LaTeX or ChkTeX output.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct CompileDiagnostic {
    /// Diagnostic severity.
    pub severity: DiagnosticSeverity,
    /// Source file path if reported by `-file-line-error` or `chktex`.
    pub file: Option<String>,
    /// 1-based source line number if reported.
    pub line: Option<u32>,
    /// Human-readable diagnostic message.
    pub message: String,
}

/// Parameters for a hardened LaTeX or ChkTeX invocation.
#[derive(Debug, Clone)]
pub struct CompileRequest {
    /// Target engine (`pdflatex`, `lualatex`, `xelatex`, or `chktex`).
    pub engine: LatexEngine,
    /// Validated working directory containing the project.
    pub working_dir: PathBuf,
    /// Relative or contained path to the main `.tex` input file.
    pub input_file: PathBuf,
    /// Whether to emit `-synctex=1` for TeX engines.
    pub enable_synctex: bool,
    /// Additional user arguments (strictly validated against the security policy).
    pub extra_args: Vec<String>,
    /// Hard wall-clock timeout for the subprocess.
    pub timeout: Duration,
    /// Optional cooperative cancellation token.
    pub cancel_token: CancelToken,
}

impl CompileRequest {
    /// Creates a compile request with default timeout, SyncTeX enabled, and no extra args.
    #[must_use]
    pub fn new(
        engine: LatexEngine,
        working_dir: impl Into<PathBuf>,
        input_file: impl Into<PathBuf>,
    ) -> Self {
        Self {
            engine,
            working_dir: working_dir.into(),
            input_file: input_file.into(),
            enable_synctex: true,
            extra_args: Vec::new(),
            timeout: DEFAULT_COMPILE_TIMEOUT,
            cancel_token: CancelToken::new(),
        }
    }
}

/// Captured output and parsed diagnostics from a completed subprocess invocation.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct CompileOutput {
    /// Subprocess exit code (`0` on success).
    pub exit_code: i32,
    /// Captured `stdout` (UTF-8 lossy, capped at [`MAX_CAPTURE_BYTES`]).
    pub stdout: String,
    /// Captured `stderr` (UTF-8 lossy, capped at [`MAX_CAPTURE_BYTES`]).
    pub stderr: String,
    /// `true` if `stdout` exceeded [`MAX_CAPTURE_BYTES`] and was truncated.
    pub stdout_truncated: bool,
    /// `true` if `stderr` exceeded [`MAX_CAPTURE_BYTES`] and was truncated.
    pub stderr_truncated: bool,
    /// Diagnostics parsed from `stdout` and `stderr`.
    pub diagnostics: Vec<CompileDiagnostic>,
    /// Total elapsed wall-clock time.
    pub elapsed: Duration,
}

impl CompileOutput {
    /// Returns `true` when exit code is `0` and no [`DiagnosticSeverity::Error`] was parsed.
    #[must_use]
    pub fn succeeded(&self) -> bool {
        self.exit_code == 0
            && !self
                .diagnostics
                .iter()
                .any(|diag| diag.severity == DiagnosticSeverity::Error)
    }
}

/// Errors produced by [`LatexCompiler`] policy checks or subprocess execution.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CompileError {
    /// Required executable is missing from the configured [`InstalledToolchain`].
    MissingBinary(DistributionBinary),
    /// A forbidden or unsafe CLI argument (e.g. `--shell-escape`) was supplied.
    ForbiddenArgument(String),
    /// Working directory does not exist, is not a directory, or cannot be canonicalized.
    InvalidWorkingDirectory {
        /// Supplied working directory path.
        path: PathBuf,
        /// Reason for rejection.
        reason: String,
    },
    /// Input file escapes the working directory or is invalid.
    InvalidInputFile {
        /// Supplied input file path.
        path: PathBuf,
        /// Reason for rejection.
        reason: String,
    },
    /// Timeout duration was zero.
    InvalidTimeout,
    /// Execution was cancelled via [`CancelToken`].
    Cancelled,
    /// Subprocess exceeded the hard wall-clock timeout and was terminated.
    TimedOut {
        /// Configured timeout limit.
        limit: Duration,
    },
    /// Subprocess failed to spawn or wait.
    SpawnFailed(String),
}

impl fmt::Display for CompileError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::MissingBinary(bin) => write!(f, "required TeX binary not found: {bin}"),
            Self::ForbiddenArgument(arg) => {
                write!(f, "forbidden compiler argument rejected by security policy: `{arg}`")
            }
            Self::InvalidWorkingDirectory { path, reason } => {
                write!(f, "invalid working directory {}: {reason}", path.display())
            }
            Self::InvalidInputFile { path, reason } => {
                write!(f, "invalid input file {}: {reason}", path.display())
            }
            Self::InvalidTimeout => write!(f, "compiler timeout must be greater than zero"),
            Self::Cancelled => write!(f, "compilation cancelled by caller"),
            Self::TimedOut { limit } => {
                write!(f, "compilation timed out after {} ms", limit.as_millis())
            }
            Self::SpawnFailed(msg) => write!(f, "failed to execute compiler process: {msg}"),
        }
    }
}

impl std::error::Error for CompileError {}

/// Hardened runner for `pdflatex`, `lualatex`, `xelatex`, and `chktex`.
#[derive(Debug, Clone)]
pub struct LatexCompiler {
    toolchain: InstalledToolchain,
    max_capture_bytes: usize,
}

impl LatexCompiler {
    /// Creates a new [`LatexCompiler`] backed by `toolchain` with a 4 MiB output cap.
    #[must_use]
    pub const fn new(toolchain: InstalledToolchain) -> Self {
        Self {
            toolchain,
            max_capture_bytes: MAX_CAPTURE_BYTES,
        }
    }

    /// Returns the configured maximum capture size per output stream in bytes.
    #[must_use]
    pub const fn max_capture_bytes(&self) -> usize {
        self.max_capture_bytes
    }

    /// Returns the mandatory hardened environment variables applied to every TeX run.
    #[must_use]
    pub fn security_environment() -> BTreeMap<&'static str, &'static str> {
        let mut env = BTreeMap::new();
        env.insert("openout_any", "p");
        env.insert("openin_any", "p");
        env.insert("shell_escape", "f");
        env
    }

    /// Validates `working_dir` and `input_file`, returning `(canonical_workdir, relative_input)`.
    ///
    /// # Errors
    ///
    /// Returns [`CompileError::InvalidWorkingDirectory`] or
    /// [`CompileError::InvalidInputFile`] if paths are missing or escape `working_dir`.
    pub fn validate_paths(
        working_dir: &Path,
        input_file: &Path,
    ) -> Result<(PathBuf, PathBuf), CompileError> {
        if working_dir.as_os_str().is_empty() {
            return Err(CompileError::InvalidWorkingDirectory {
                path: working_dir.to_path_buf(),
                reason: "path is empty".to_string(),
            });
        }
        let canonical_dir = working_dir.canonicalize().map_err(|err| {
            CompileError::InvalidWorkingDirectory {
                path: working_dir.to_path_buf(),
                reason: err.to_string(),
            }
        })?;
        if !canonical_dir.is_dir() {
            return Err(CompileError::InvalidWorkingDirectory {
                path: working_dir.to_path_buf(),
                reason: "path is not a directory".to_string(),
            });
        }

        if input_file.as_os_str().is_empty() {
            return Err(CompileError::InvalidInputFile {
                path: input_file.to_path_buf(),
                reason: "path is empty".to_string(),
            });
        }

        // Reject explicit parent traversal components in relative paths.
        if input_file
            .components()
            .any(|c| matches!(c, Component::ParentDir))
        {
            return Err(CompileError::InvalidInputFile {
                path: input_file.to_path_buf(),
                reason: "parent directory traversal (`..`) is forbidden".to_string(),
            });
        }

        let candidate = if input_file.is_absolute() {
            input_file.to_path_buf()
        } else {
            canonical_dir.join(input_file)
        };

        let canonical_input = candidate.canonicalize().map_err(|err| {
            CompileError::InvalidInputFile {
                path: input_file.to_path_buf(),
                reason: err.to_string(),
            }
        })?;

        if !canonical_input.is_file() {
            return Err(CompileError::InvalidInputFile {
                path: input_file.to_path_buf(),
                reason: "input path is not a regular file".to_string(),
            });
        }

        let relative = canonical_input
            .strip_prefix(&canonical_dir)
            .map_err(|_| CompileError::InvalidInputFile {
                path: input_file.to_path_buf(),
                reason: "input file escapes validated working directory".to_string(),
            })?
            .to_path_buf();

        Ok((canonical_dir, relative))
    }

    /// Validates user-supplied extra arguments against the TeXSync security policy.
    ///
    /// # Errors
    ///
    /// Returns [`CompileError::ForbiddenArgument`] if any argument attempts to enable
    /// shell escape, write18, unrestricted I/O, or override mandatory hardening flags.
    pub fn validate_extra_args(args: &[String]) -> Result<(), CompileError> {
        for raw in args {
            let trimmed = raw.trim();
            if trimmed.is_empty() || trimmed.contains('\0') {
                return Err(CompileError::ForbiddenArgument(raw.clone()));
            }
            let normalized = trimmed
                .trim_start_matches('-')
                .split('=')
                .next()
                .unwrap_or("")
                .to_ascii_lowercase();

            if matches!(
                normalized.as_str(),
                "shell-escape"
                    | "shell-restricted"
                    | "enable-write18"
                    | "write18"
                    | "interaction"
                    | "output-directory"
                    | "aux-directory"
                    | "jobname"
                    | "cnf-line"
            ) {
                return Err(CompileError::ForbiddenArgument(raw.clone()));
            }
        }
        Ok(())
    }

    /// Builds the hardened argument vector for a [`CompileRequest`] without spawning.
    ///
    /// # Errors
    ///
    /// Returns [`CompileError`] if extra arguments or input filename are invalid.
    pub fn build_args(
        req: &CompileRequest,
        relative_input: &Path,
    ) -> Result<Vec<String>, CompileError> {
        Self::validate_extra_args(&req.extra_args)?;

        let input_str = relative_input.to_str().ok_or_else(|| {
            CompileError::InvalidInputFile {
                path: relative_input.to_path_buf(),
                reason: "non-UTF-8 input path".to_string(),
            }
        })?;

        let mut args = Vec::new();
        if req.engine.is_tex_engine() {
            args.push("-no-shell-escape".to_string());
            args.push("-interaction=nonstopmode".to_string());
            args.push("-halt-on-error".to_string());
            args.push("-file-line-error".to_string());
            if req.enable_synctex {
                args.push("-synctex=1".to_string());
            }
            args.extend(req.extra_args.iter().cloned());
            args.push("--".to_string());
            args.push(input_str.to_string());
        } else {
            // ChkTeX machine-readable line diagnostics, quiet banner.
            args.push("-q".to_string());
            args.push("-f%f:%l:%c:%k:%m\n".to_string());
            args.extend(req.extra_args.iter().cloned());
            args.push(input_str.to_string());
        }

        Ok(args)
    }

    /// Executes the requested LaTeX engine or `chktex` under full security controls.
    ///
    /// # Errors
    ///
    /// Returns [`CompileError`] on policy violations, missing binaries, cancellation,
    /// timeout, or OS spawn failure.
    pub fn run(&self, req: &CompileRequest) -> Result<CompileOutput, CompileError> {
        if req.timeout.is_zero() {
            return Err(CompileError::InvalidTimeout);
        }
        if req.cancel_token.is_cancelled() {
            return Err(CompileError::Cancelled);
        }

        let bin_kind = req.engine.as_binary();
        let bin_path = self
            .toolchain
            .binary_path(bin_kind)
            .ok_or(CompileError::MissingBinary(bin_kind))?;

        let (canonical_dir, relative_input) =
            Self::validate_paths(&req.working_dir, &req.input_file)?;
        let args = Self::build_args(req, &relative_input)?;

        let mut cmd = Command::new(bin_path);
        cmd.current_dir(&canonical_dir)
            .args(&args)
            .stdin(Stdio::null())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped());

        for (k, v) in Self::security_environment() {
            cmd.env(k, v);
        }

        let started = Instant::now();
        let mut child = cmd
            .spawn()
            .map_err(|err| CompileError::SpawnFailed(err.to_string()))?;

        let cap = self.max_capture_bytes;
        let stdout_handle = child
            .stdout
            .take()
            .map(|pipe| thread::spawn(move || read_bounded(pipe, cap)));
        let stderr_handle = child
            .stderr
            .take()
            .map(|pipe| thread::spawn(move || read_bounded(pipe, cap)));

        let exit_status = loop {
            if req.cancel_token.is_cancelled() {
                let _ = child.kill();
                let _ = child.wait();
                join_reader(stdout_handle);
                join_reader(stderr_handle);
                return Err(CompileError::Cancelled);
            }

            match child.try_wait() {
                Ok(Some(status)) => break status,
                Ok(None) => {
                    if started.elapsed() >= req.timeout {
                        let _ = child.kill();
                        let _ = child.wait();
                        join_reader(stdout_handle);
                        join_reader(stderr_handle);
                        return Err(CompileError::TimedOut { limit: req.timeout });
                    }
                    thread::sleep(Duration::from_millis(10));
                }
                Err(err) => {
                    let _ = child.kill();
                    let _ = child.wait();
                    join_reader(stdout_handle);
                    join_reader(stderr_handle);
                    return Err(CompileError::SpawnFailed(err.to_string()));
                }
            }
        };

        let (stdout_bytes, stdout_truncated) = join_reader(stdout_handle);
        let (stderr_bytes, stderr_truncated) = join_reader(stderr_handle);

        let stdout = String::from_utf8_lossy(&stdout_bytes).into_owned();
        let stderr = String::from_utf8_lossy(&stderr_bytes).into_owned();
        let diagnostics = parse_latex_diagnostics(&stdout, &stderr);

        Ok(CompileOutput {
            exit_code: exit_status.code().unwrap_or(-1),
            stdout,
            stderr,
            stdout_truncated,
            stderr_truncated,
            diagnostics,
            elapsed: started.elapsed(),
        })
    }
}

fn read_bounded<R: Read>(mut reader: R, limit: usize) -> (Vec<u8>, bool) {
    let mut captured = Vec::new();
    let mut truncated = false;
    let mut buf = [0u8; 8192];

    loop {
        match reader.read(&mut buf) {
            Ok(0) => break,
            Ok(n) => {
                if captured.len() < limit {
                    let remaining = limit - captured.len();
                    let take = remaining.min(n);
                    captured.extend_from_slice(&buf[..take]);
                    if take < n {
                        truncated = true;
                    }
                } else {
                    truncated = true;
                }
            }
            Err(_) => break,
        }
    }

    (captured, truncated)
}

fn join_reader(handle: Option<thread::JoinHandle<(Vec<u8>, bool)>>) -> (Vec<u8>, bool) {
    match handle {
        Some(h) => h.join().unwrap_or_else(|_| (Vec::new(), false)),
        None => (Vec::new(), false),
    }
}

/// Parses compilation errors and warnings from LaTeX (`-file-line-error` or `!` format)
/// and `chktex` output streams.
#[must_use]
pub fn parse_latex_diagnostics(stdout: &str, stderr: &str) -> Vec<CompileDiagnostic> {
    let mut diagnostics = Vec::new();
    let combined = [stdout, stderr];

    for stream in combined {
        let lines: Vec<&str> = stream.lines().collect();
        let mut idx = 0usize;
        while idx < lines.len() {
            let line = lines[idx].trim();

            // 1. ChkTeX custom format: `file:line:col:Warning|Error:message`
            if let Some(diag) = parse_chktex_line(line) {
                diagnostics.push(diag);
                idx += 1;
                continue;
            }

            // 2. LaTeX `-file-line-error` format: `./main.tex:42: Undefined control sequence.`
            if let Some(diag) = parse_file_line_error(line) {
                diagnostics.push(diag);
                idx += 1;
                continue;
            }

            // 3. Classic TeX error marker: `! Undefined control sequence.` followed by `l.42 ...`
            if let Some(msg) = line.strip_prefix("! ") {
                let mut err_line = None;
                let lookahead_end = (idx + 5).min(lines.len());
                for next_line in &lines[idx + 1..lookahead_end] {
                    let trimmed = next_line.trim_start();
                    if let Some(rest) = trimmed.strip_prefix("l.") {
                        let digits: String = rest
                            .chars()
                            .take_while(char::is_ascii_digit)
                            .collect();
                        if let Ok(parsed) = digits.parse::<u32>() {
                            err_line = Some(parsed);
                            break;
                        }
                    }
                }
                diagnostics.push(CompileDiagnostic {
                    severity: DiagnosticSeverity::Error,
                    file: None,
                    line: err_line,
                    message: msg.trim().to_string(),
                });
                idx += 1;
                continue;
            }

            // 4. LaTeX / Package warnings
            if line.starts_with("LaTeX Warning:") || line.starts_with("Package ") && line.contains("Warning:") {
                let warn_line = extract_input_line_number(line);
                diagnostics.push(CompileDiagnostic {
                    severity: DiagnosticSeverity::Warning,
                    file: None,
                    line: warn_line,
                    message: line.to_string(),
                });
            }

            idx += 1;
        }
    }

    diagnostics
}

fn parse_chktex_line(line: &str) -> Option<CompileDiagnostic> {
    let mut parts = line.splitn(5, ':');
    let file = parts.next()?.trim();
    let line_num = parts.next()?.trim().parse::<u32>().ok()?;
    let _col = parts.next()?.trim().parse::<u32>().ok()?;
    let kind = parts.next()?.trim();
    let message = parts.next()?.trim();

    let severity = if kind.eq_ignore_ascii_case("error") {
        DiagnosticSeverity::Error
    } else if kind.eq_ignore_ascii_case("warning") {
        DiagnosticSeverity::Warning
    } else {
        return None;
    };

    if file.is_empty() || message.is_empty() {
        return None;
    }

    Some(CompileDiagnostic {
        severity,
        file: Some(file.to_string()),
        line: Some(line_num),
        message: message.to_string(),
    })
}

fn parse_file_line_error(line: &str) -> Option<CompileDiagnostic> {
    // Handle optional Windows drive prefix like `C:\...` by scanning from index 2.
    let search_offset = if line.len() >= 2 && line.as_bytes()[1] == b':' {
        2
    } else {
        0
    };
    let rest = &line[search_offset..];
    let first_colon = rest.find(':')?;
    let file_end = search_offset + first_colon;
    let file = line[..file_end].trim();

    let after_file = &line[file_end + 1..];
    let second_colon = after_file.find(':')?;
    let line_str = after_file[..second_colon].trim();
    let line_num = line_str.parse::<u32>().ok()?;
    let message = after_file[second_colon + 1..].trim();

    if file.is_empty()
        || message.is_empty()
        || !(file.ends_with(".tex")
            || file.ends_with(".sty")
            || file.ends_with(".cls")
            || file.ends_with(".bib"))
    {
        return None;
    }

    Some(CompileDiagnostic {
        severity: DiagnosticSeverity::Error,
        file: Some(file.to_string()),
        line: Some(line_num),
        message: message.to_string(),
    })
}

fn extract_input_line_number(line: &str) -> Option<u32> {
    let marker = "on input line ";
    let idx = line.find(marker)?;
    let rest = &line[idx + marker.len()..];
    let digits: String = rest.chars().take_while(char::is_ascii_digit).collect();
    digits.parse::<u32>().ok()
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use std::io::Cursor;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn unique_temp_dir(label: &str) -> PathBuf {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map_or(0, |d| d.as_nanos());
        let dir = std::env::temp_dir().join(format!(
            "texsync_pkg_compiler_{label}_{}_{nanos}",
            std::process::id()
        ));
        let _ = fs::create_dir_all(&dir);
        dir
    }

    #[test]
    fn rejects_shell_escape_and_unsafe_flags() {
        for forbidden in [
            "--shell-escape",
            "-shell-escape",
            "--shell-escape=1",
            "-shell-restricted",
            "--enable-write18",
            "-enable-write18",
            "-output-directory=/tmp",
            "-interaction=batchmode",
            "-cnf-line=openout_any=a",
        ] {
            let err = LatexCompiler::validate_extra_args(&[forbidden.to_string()])
                .expect_err("unsafe flag must be rejected");
            assert_eq!(err, CompileError::ForbiddenArgument(forbidden.to_string()));
        }
    }

    #[test]
    fn builds_hardened_latex_arguments_and_environment() {
        let mut req = CompileRequest::new(LatexEngine::PdfLatex, "/tmp/proj", "main.tex");
        req.extra_args.push("-draftmode".to_string());

        let args = LatexCompiler::build_args(&req, Path::new("main.tex"))
            .expect("safe args must build");
        assert_eq!(
            args,
            vec![
                "-no-shell-escape",
                "-interaction=nonstopmode",
                "-halt-on-error",
                "-file-line-error",
                "-synctex=1",
                "-draftmode",
                "--",
                "main.tex",
            ]
        );

        let env = LatexCompiler::security_environment();
        assert_eq!(env.get("openout_any"), Some(&"p"));
        assert_eq!(env.get("openin_any"), Some(&"p"));
        assert_eq!(env.get("shell_escape"), Some(&"f"));
    }

    #[test]
    fn validate_paths_rejects_traversal_outside_workdir() {
        let workdir = unique_temp_dir("workdir");
        let tex_file = workdir.join("paper.tex");
        fs::write(&tex_file, "\\documentclass{article}").expect("write paper.tex");

        let (canon_dir, rel) =
            LatexCompiler::validate_paths(&workdir, Path::new("paper.tex"))
                .expect("contained file must pass");
        assert!(canon_dir.is_dir());
        assert_eq!(rel, PathBuf::from("paper.tex"));

        let err = LatexCompiler::validate_paths(&workdir, Path::new("../escape.tex"))
            .expect_err("parent traversal must be rejected");
        assert!(matches!(err, CompileError::InvalidInputFile { .. }));

        let _ = fs::remove_dir_all(&workdir);
    }

    #[test]
    fn detects_latex_and_chktex_compilation_errors() {
        let sample_stdout = "\
This is pdfTeX, Version 3.141592653
./main.tex:42: Undefined control sequence.
l.42 \\unknowncmd{test}
! Emergency stop.
l.42 \\unknowncmd{test}
LaTeX Warning: Reference `fig:missing' on page 2 undefined on input line 58.
";
        let sample_stderr = "main.tex:12:5:Warning:Command terminated with space.\n";

        let diags = parse_latex_diagnostics(sample_stdout, sample_stderr);
        assert_eq!(diags.len(), 4);

        assert_eq!(diags[0].severity, DiagnosticSeverity::Error);
        assert_eq!(diags[0].file.as_deref(), Some("./main.tex"));
        assert_eq!(diags[0].line, Some(42));
        assert_eq!(diags[0].message, "Undefined control sequence.");

        assert_eq!(diags[1].severity, DiagnosticSeverity::Error);
        assert_eq!(diags[1].line, Some(42));
        assert_eq!(diags[1].message, "Emergency stop.");

        assert_eq!(diags[2].severity, DiagnosticSeverity::Warning);
        assert_eq!(diags[2].line, Some(58));

        assert_eq!(diags[3].severity, DiagnosticSeverity::Warning);
        assert_eq!(diags[3].file.as_deref(), Some("main.tex"));
        assert_eq!(diags[3].line, Some(12));
    }

    #[test]
    fn read_bounded_caps_capture_and_marks_truncation() {
        let payload = vec![b'x'; 1024];
        let (captured, truncated) = read_bounded(Cursor::new(payload), 256);
        assert_eq!(captured.len(), 256);
        assert!(truncated);

        let small = vec![b'y'; 64];
        let (captured_small, truncated_small) = read_bounded(Cursor::new(small), 256);
        assert_eq!(captured_small.len(), 64);
        assert!(!truncated_small);
    }

    #[test]
    fn pre_cancelled_token_aborts_before_spawning() {
        let compiler = LatexCompiler::new(InstalledToolchain::default());
        let req = CompileRequest::new(LatexEngine::PdfLatex, "/tmp", "main.tex");
        req.cancel_token.cancel();
        let err = compiler
            .run(&req)
            .expect_err("cancelled request must abort immediately");
        assert_eq!(err, CompileError::Cancelled);
    }
}
