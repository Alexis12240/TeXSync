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

//! Security invariants for TeXSync v4: path traversal & Zip Slip defense,
//! anti-ZIP-bomb accounting, LaTeX contextual escaping, citation/color sanitization,
//! closed COM application allowlist, and hardened LaTeX subprocess policy.

use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Duration;

use crate::error::CoreError;
use crate::limits::{MAX_COMPILE_TIMEOUT_SECS, ResourceLimits};

/// Maximum permitted length in bytes for a BibTeX citation key.
const MAX_CITE_KEY_BYTES: usize = 256;

/// Validates a relative filesystem path against directory traversal and unsafe characters.
///
/// Rejects:
/// - Empty strings
/// - NUL bytes (`\0`) and Unicode/ASCII control characters
/// - Backslashes (`\`)
/// - Leading `/` (POSIX absolute paths)
/// - Windows drive prefixes (e.g., `C:\`, `C:/`, `C:foo`) or colons in segments
/// - `.` and `..` segments or empty path segments (`//`, trailing `/`)
///
/// # Errors
/// Returns [`CoreError::PathTraversal`] if any safety invariant is violated.
pub fn validate_safe_rel_path(raw: &str) -> Result<String, CoreError> {
    if raw.is_empty() {
        return Err(CoreError::path_traversal(raw, "path must not be empty"));
    }
    if let Some(reason) = detect_common_path_hazards(raw) {
        return Err(CoreError::path_traversal(raw, reason));
    }

    let mut normalized = Vec::new();
    for segment in raw.split('/') {
        if segment.is_empty() {
            return Err(CoreError::path_traversal(
                raw,
                "empty path segment or trailing slash is not allowed",
            ));
        }
        if segment == "." || segment == ".." {
            return Err(CoreError::path_traversal(
                raw,
                "dot traversal segment (`.` or `..`) is not allowed",
            ));
        }
        if segment.contains(':') {
            return Err(CoreError::path_traversal(
                raw,
                "colon character is not allowed in relative path segments",
            ));
        }
        normalized.push(segment);
    }

    Ok(normalized.join("/"))
}

/// Validates a ZIP archive entry path using strict POSIX anti-Zip Slip rules.
///
/// Permits clean relative POSIX file entries (e.g., `word/document.xml`) and
/// optional single-trailing-slash directory entries (e.g., `word/media/`),
/// while rejecting absolute paths, drive prefixes, backslashes, NUL/control bytes,
/// `.` / `..` segments, and duplicate slashes (`//`).
///
/// # Errors
/// Returns [`CoreError::ZipSlip`] if the entry violates strict POSIX safety rules.
pub fn validate_zip_entry_path(raw: &str) -> Result<String, CoreError> {
    if raw.is_empty() {
        return Err(CoreError::zip_slip(raw, "ZIP entry path must not be empty"));
    }
    if let Some(reason) = detect_common_path_hazards(raw) {
        return Err(CoreError::zip_slip(raw, reason));
    }

    let is_dir_entry = raw.ends_with('/');
    let trimmed = if is_dir_entry {
        &raw[..raw.len() - 1]
    } else {
        raw
    };

    if trimmed.is_empty() {
        return Err(CoreError::zip_slip(
            raw,
            "root-only or empty ZIP entry path is not allowed",
        ));
    }

    let mut segments = Vec::new();
    for segment in trimmed.split('/') {
        if segment.is_empty() {
            return Err(CoreError::zip_slip(
                raw,
                "empty segment (`//`) is not allowed in ZIP entry paths",
            ));
        }
        if segment == "." || segment == ".." {
            return Err(CoreError::zip_slip(
                raw,
                "traversal segment (`.` or `..`) is not allowed in ZIP entry paths",
            ));
        }
        if segment.contains(':') {
            return Err(CoreError::zip_slip(
                raw,
                "colon character is not allowed in ZIP entry paths",
            ));
        }
        segments.push(segment);
    }

    let mut out = segments.join("/");
    if is_dir_entry {
        out.push('/');
    }
    Ok(out)
}

fn detect_common_path_hazards(raw: &str) -> Option<&'static str> {
    if raw.contains('\0') {
        return Some("NUL byte is not allowed");
    }
    if raw.chars().any(char::is_control) {
        return Some("control characters are not allowed");
    }
    if raw.contains('\\') {
        return Some("backslash path separator is not allowed");
    }
    if raw.starts_with('/') {
        return Some("absolute POSIX path is not allowed");
    }
    let bytes = raw.as_bytes();
    if bytes.len() >= 2 && bytes[0].is_ascii_alphabetic() && bytes[1] == b':' {
        return Some("Windows drive prefix is not allowed");
    }
    None
}

/// Validates cumulative ZIP archive metrics against anti-ZIP-bomb limits using
/// overflow-checked arithmetic (`checked_add` / `checked_mul`).
///
/// # Errors
/// Returns [`CoreError::ZipBomb`] if entry count, uncompressed byte ceiling,
/// arithmetic overflow, zero-compressed non-empty expansion, or maximum compression
/// ratio is violated.
pub fn validate_zip_budget(
    entries: usize,
    compressed: u64,
    uncompressed: u64,
    limits: &ResourceLimits,
) -> Result<(), CoreError> {
    if entries > limits.max_zip_entries {
        return Err(CoreError::zip_bomb(
            format!("entry count {entries} exceeds max {}", limits.max_zip_entries),
            compressed,
            uncompressed,
            entries,
        ));
    }

    if uncompressed > limits.max_zip_uncompressed_bytes {
        return Err(CoreError::zip_bomb(
            format!(
                "uncompressed bytes {uncompressed} exceeds max {}",
                limits.max_zip_uncompressed_bytes
            ),
            compressed,
            uncompressed,
            entries,
        ));
    }

    if compressed.checked_add(uncompressed).is_none() {
        return Err(CoreError::zip_bomb(
            "compressed + uncompressed byte total overflowed u64",
            compressed,
            uncompressed,
            entries,
        ));
    }

    if compressed == 0 && uncompressed > 0 {
        return Err(CoreError::zip_bomb(
            "non-empty uncompressed payload with zero compressed bytes",
            compressed,
            uncompressed,
            entries,
        ));
    }

    if compressed
        .checked_mul(limits.max_zip_compression_ratio)
        .is_some_and(|max_by_ratio| uncompressed > max_by_ratio)
    {
        return Err(CoreError::zip_bomb(
            format!(
                "compression ratio exceeded max {}:1",
                limits.max_zip_compression_ratio
            ),
            compressed,
            uncompressed,
            entries,
        ));
    }

    Ok(())
}

/// Streaming accumulator for enforcing [`validate_zip_budget`] per archive entry
/// with `checked_add` overflow guards.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ZipBudgetTracker {
    limits: ResourceLimits,
    entries: usize,
    compressed: u64,
    uncompressed: u64,
}

impl ZipBudgetTracker {
    /// Creates a new tracker bound to `limits`.
    #[must_use]
    pub const fn new(limits: ResourceLimits) -> Self {
        Self {
            limits,
            entries: 0,
            compressed: 0,
            uncompressed: 0,
        }
    }

    /// Accounts for one ZIP entry using `checked_add` and validates the updated budget.
    ///
    /// # Errors
    /// Returns [`CoreError::ZipBomb`] on integer overflow or any budget violation.
    pub fn record_entry(&mut self, compressed: u64, uncompressed: u64) -> Result<(), CoreError> {
        let next_entries = self.entries.checked_add(1).ok_or_else(|| {
            CoreError::zip_bomb(
                "entry count overflowed usize",
                self.compressed,
                self.uncompressed,
                self.entries,
            )
        })?;
        let next_compressed = self.compressed.checked_add(compressed).ok_or_else(|| {
            CoreError::zip_bomb(
                "compressed byte sum overflowed u64",
                self.compressed,
                self.uncompressed,
                next_entries,
            )
        })?;
        let next_uncompressed = self.uncompressed.checked_add(uncompressed).ok_or_else(|| {
            CoreError::zip_bomb(
                "uncompressed byte sum overflowed u64",
                next_compressed,
                self.uncompressed,
                next_entries,
            )
        })?;

        validate_zip_budget(next_entries, next_compressed, next_uncompressed, &self.limits)?;
        self.entries = next_entries;
        self.compressed = next_compressed;
        self.uncompressed = next_uncompressed;
        Ok(())
    }

    /// Returns `(entries, compressed_bytes, uncompressed_bytes)` recorded so far.
    #[must_use]
    pub const fn totals(&self) -> (usize, u64, u64) {
        (self.entries, self.compressed, self.uncompressed)
    }
}

/// Contextually escapes semantic text for safe emission into LaTeX prose.
///
/// Escapes `\`, `{`, `}`, `%`, `$`, `&`, `#`, `_`, `^`, and `~`, and strips NUL bytes.
/// Verbatim LaTeX constructs must stay in [`crate::schema::RawTex`] instead of being
/// passed through this function.
#[must_use]
pub fn escape_latex_text(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    for ch in input.chars() {
        match ch {
            '\\' => out.push_str(r"\textbackslash{}"),
            '{' => out.push_str(r"\{"),
            '}' => out.push_str(r"\}"),
            '%' => out.push_str(r"\%"),
            '$' => out.push_str(r"\$"),
            '&' => out.push_str(r"\&"),
            '#' => out.push_str(r"\#"),
            '_' => out.push_str(r"\_"),
            '^' => out.push_str(r"\textasciicircum{}"),
            '~' => out.push_str(r"\textasciitilde{}"),
            '\0' => {}
            other => out.push(other),
        }
    }
    out
}

/// Validates and sanitizes a BibTeX citation key against LaTeX/BibTeX injection.
///
/// Allows only non-empty ASCII keys (`1..=256` bytes) composed of `[A-Za-z0-9._:/+-]`
/// with no leading `-` and no `..` sequence.
///
/// # Errors
/// Returns [`CoreError::InvalidInput`] if the key is empty, too long, or contains
/// any character outside the strict allowlist.
pub fn sanitize_cite_key(key: &str) -> Result<String, CoreError> {
    if key.is_empty() {
        return Err(CoreError::invalid_input(
            "cite_key",
            "citation key must not be empty",
        ));
    }
    if key.len() > MAX_CITE_KEY_BYTES {
        return Err(CoreError::invalid_input(
            "cite_key",
            format!("citation key exceeds {MAX_CITE_KEY_BYTES} bytes"),
        ));
    }
    if key.starts_with('-') {
        return Err(CoreError::invalid_input(
            "cite_key",
            "citation key must not start with '-'",
        ));
    }
    if key.contains("..") {
        return Err(CoreError::invalid_input(
            "cite_key",
            "citation key must not contain '..'",
        ));
    }
    if !key.bytes().all(|b| {
        b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_' | b':' | b'.' | b'/' | b'+')
    }) {
        return Err(CoreError::invalid_input(
            "cite_key",
            "citation key contains disallowed characters",
        ));
    }
    Ok(key.to_string())
}

/// Validates an RGB hexadecimal color string (`RRGGBB` or `#RRGGBB`) and returns
/// the canonical uppercase 6-character hex code without a leading `#`.
///
/// # Errors
/// Returns [`CoreError::InvalidInput`] if the input is not exactly 6 ASCII hex digits
/// (excluding an optional single leading `#`).
pub fn validate_color_hex(hex: &str) -> Result<String, CoreError> {
    let stripped = hex.strip_prefix('#').unwrap_or(hex);
    if stripped.len() != 6 || !stripped.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err(CoreError::invalid_input(
            "color_hex",
            "color must be 6 hexadecimal digits (`RRGGBB` or `#RRGGBB`)",
        ));
    }
    Ok(stripped.to_ascii_uppercase())
}

/// Closed allowlist of Microsoft Office COM applications supported by TeXSync.
///
/// Arbitrary `prog_id: String` values are intentionally impossible by type design.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub enum OfficeComApp {
    /// Microsoft Word (`Word.Application`).
    Word,
    /// Microsoft PowerPoint (`PowerPoint.Application`).
    PowerPoint,
}

impl OfficeComApp {
    /// Returns the static COM ProgID for this application.
    #[must_use]
    pub const fn prog_id(self) -> &'static str {
        match self {
            Self::Word => "Word.Application",
            Self::PowerPoint => "PowerPoint.Application",
        }
    }

    /// Returns the expected Windows executable image name for this application.
    #[must_use]
    pub const fn executable_name(self) -> &'static str {
        match self {
            Self::Word => "WINWORD.EXE",
            Self::PowerPoint => "POWERPNT.EXE",
        }
    }
}

/// Thread-safe cooperative cancellation token backed by `Arc<AtomicBool>`.
#[derive(Debug, Clone, Default)]
pub struct CancelToken {
    cancelled: Arc<AtomicBool>,
}

impl CancelToken {
    /// Creates a new non-cancelled token.
    #[must_use]
    pub fn new() -> Self {
        Self {
            cancelled: Arc::new(AtomicBool::new(false)),
        }
    }

    /// Signals cancellation to all clones sharing this token.
    pub fn cancel(&self) {
        self.cancelled.store(true, Ordering::SeqCst);
    }

    /// Returns `true` if cancellation has been requested.
    #[must_use]
    pub fn is_cancelled(&self) -> bool {
        self.cancelled.load(Ordering::SeqCst)
    }

    /// Checks cancellation and returns [`CoreError::Cancelled`] if cancelled.
    ///
    /// # Errors
    /// Returns [`CoreError::Cancelled`] when [`Self::is_cancelled`] is `true`.
    pub fn check(&self, operation: &str) -> Result<(), CoreError> {
        if self.is_cancelled() {
            return Err(CoreError::cancelled(operation));
        }
        Ok(())
    }
}

/// Hardened execution policy for invoking TeX/LaTeX compiler subprocesses.
///
/// Unconditionally enforces `-no-shell-escape`, `-interaction=nonstopmode`,
/// `-halt-on-error`, `openout_any=p`, `openin_any=p`, bounded wall-clock timeout,
/// and cooperative cancellation via [`CancelToken`].
#[derive(Debug, Clone)]
pub struct LatexProcessPolicy {
    timeout_secs: u64,
    cancel_token: CancelToken,
}

impl Default for LatexProcessPolicy {
    fn default() -> Self {
        Self {
            timeout_secs: MAX_COMPILE_TIMEOUT_SECS,
            cancel_token: CancelToken::new(),
        }
    }
}

impl LatexProcessPolicy {
    /// Mandatory compiler flags enforced on every LaTeX invocation.
    pub const MANDATORY_ARGS: [&'static str; 3] = [
        "-no-shell-escape",
        "-interaction=nonstopmode",
        "-halt-on-error",
    ];

    /// Mandatory TeX `kpathsea` environment variables restricting file I/O to paranoid mode.
    pub const MANDATORY_ENV: [(&'static str, &'static str); 2] =
        [("openout_any", "p"), ("openin_any", "p")];

    /// Constructs a validated [`LatexProcessPolicy`] bounded by `limits`.
    ///
    /// # Errors
    /// Returns [`CoreError::InvalidInput`] if `timeout_secs == 0`, or
    /// [`CoreError::LimitExceeded`] if `timeout_secs > limits.max_compile_timeout_secs`.
    pub fn new(
        timeout_secs: u64,
        cancel_token: CancelToken,
        limits: &ResourceLimits,
    ) -> Result<Self, CoreError> {
        limits.validate_compile_timeout_secs(timeout_secs)?;
        Ok(Self {
            timeout_secs,
            cancel_token,
        })
    }

    /// Returns the mandatory command-line arguments.
    #[must_use]
    pub const fn mandatory_args(&self) -> [&'static str; 3] {
        Self::MANDATORY_ARGS
    }

    /// Returns the mandatory paranoid-mode environment variables.
    #[must_use]
    pub const fn mandatory_env(&self) -> [(&'static str, &'static str); 2] {
        Self::MANDATORY_ENV
    }

    /// Returns the configured timeout in seconds.
    #[must_use]
    pub const fn timeout_secs(&self) -> u64 {
        self.timeout_secs
    }

    /// Returns the configured timeout as a [`Duration`].
    #[must_use]
    pub const fn timeout(&self) -> Duration {
        Duration::from_secs(self.timeout_secs)
    }

    /// Returns a reference to the cooperative [`CancelToken`].
    #[must_use]
    pub const fn cancel_token(&self) -> &CancelToken {
        &self.cancel_token
    }

    /// Checks whether the policy's [`CancelToken`] has been triggered.
    ///
    /// # Errors
    /// Returns [`CoreError::Cancelled`] if cancellation has been requested.
    pub fn check_cancelled(&self, operation: &str) -> Result<(), CoreError> {
        self.cancel_token.check(operation)
    }

    /// Validates optional extra compiler flags, rejecting shell-escape or I/O escape overrides.
    ///
    /// # Errors
    /// Returns [`CoreError::InvalidInput`] if any flag attempts to enable shell execution,
    /// override interaction/halt mode, or inject NUL/control characters.
    pub fn validate_extra_args(extra_args: &[&str]) -> Result<(), CoreError> {
        for arg in extra_args {
            if arg.is_empty() || arg.contains('\0') || arg.chars().any(char::is_control) {
                return Err(CoreError::invalid_input(
                    "latex_arg",
                    "argument must be non-empty and free of control characters",
                ));
            }
            let lower = arg.to_ascii_lowercase();
            let normalized = lower.trim_start_matches('-');
            if normalized.starts_with("shell-escape")
                || normalized.starts_with("shell-restricted")
                || normalized.starts_with("enable-write18")
                || normalized.starts_with("interaction=")
                || normalized.starts_with("no-halt-on-error")
            {
                return Err(CoreError::invalid_input(
                    "latex_arg",
                    format!("forbidden LaTeX flag `{arg}` violates process security policy"),
                ));
            }
        }
        Ok(())
    }

    /// Builds the complete hardened argument vector for compiling `input_rel_path`.
    ///
    /// # Errors
    /// Returns [`CoreError::Cancelled`] if cancelled, [`CoreError::PathTraversal`] if
    /// `input_rel_path` is unsafe, or [`CoreError::InvalidInput`] if any extra flag is forbidden.
    pub fn build_args(
        &self,
        input_rel_path: &str,
        extra_args: &[&str],
    ) -> Result<Vec<String>, CoreError> {
        self.check_cancelled("latex_build_args")?;
        let safe_input = validate_safe_rel_path(input_rel_path)?;
        Self::validate_extra_args(extra_args)?;

        let mut args = Vec::with_capacity(Self::MANDATORY_ARGS.len() + extra_args.len() + 2);
        for flag in Self::MANDATORY_ARGS {
            args.push(flag.to_string());
        }
        for extra in extra_args {
            args.push((*extra).to_string());
        }
        args.push("--".to_string());
        args.push(safe_input);
        Ok(args)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn path_traversal_rejects_dangerous_inputs_and_accepts_safe_rel_paths() {
        assert_eq!(
            validate_safe_rel_path("chapters/intro.tex"),
            Ok("chapters/intro.tex".to_string())
        );

        let malicious = [
            "",
            "..",
            "../secret.tex",
            "chapters/../../etc/passwd",
            "./local.tex",
            "/etc/passwd",
            "C:\\Windows\\System32\\cmd.exe",
            "C:/Users/evil.tex",
            "D:relative.tex",
            "chapters\\intro.tex",
            "chapters/intro\0.tex",
            "chapters/bad\nname.tex",
            "chapters//double.tex",
            "chapters/trailing/",
            "stream:ads.tex",
        ];

        for bad in malicious {
            assert!(
                matches!(
                    validate_safe_rel_path(bad),
                    Err(CoreError::PathTraversal { .. })
                ),
                "expected PathTraversal for `{bad:?}`"
            );
        }
    }

    #[test]
    fn zip_slip_rejects_escape_vectors_and_accepts_valid_ooxml_entries() {
        assert_eq!(
            validate_zip_entry_path("word/document.xml"),
            Ok("word/document.xml".to_string())
        );
        assert_eq!(
            validate_zip_entry_path("word/media/"),
            Ok("word/media/".to_string())
        );

        let malicious = [
            "",
            "/",
            "//",
            "../evil.xml",
            "word/../../evil.xml",
            "word/./document.xml",
            "/etc/shadow",
            "word\\document.xml",
            "..\\..\\evil.dll",
            "C:\\evil.xml",
            "C:/evil.xml",
            "word/doc\0.xml",
            "word/doc\r.xml",
            "word//document.xml",
            "word/media//",
        ];

        for bad in malicious {
            assert!(
                matches!(validate_zip_entry_path(bad), Err(CoreError::ZipSlip { .. })),
                "expected ZipSlip for `{bad:?}`"
            );
        }
    }

    #[test]
    fn zip_bomb_blocks_ratio_size_entries_and_overflow() {
        let limits = ResourceLimits::default();

        // Normal OOXML archive passes.
        assert!(validate_zip_budget(12, 10_000, 120_000, &limits).is_ok());

        // Entry count exceeded.
        assert!(matches!(
            validate_zip_budget(limits.max_zip_entries + 1, 100_000, 100_000, &limits),
            Err(CoreError::ZipBomb { .. })
        ));

        // Uncompressed size exceeded.
        assert!(matches!(
            validate_zip_budget(
                10,
                limits.max_zip_uncompressed_bytes,
                limits.max_zip_uncompressed_bytes + 1,
                &limits
            ),
            Err(CoreError::ZipBomb { .. })
        ));

        // Compression ratio exceeded (101:1 > 100:1).
        assert!(matches!(
            validate_zip_budget(1, 1_000, 101_000, &limits),
            Err(CoreError::ZipBomb { .. })
        ));

        // Zero compressed bytes expanding to non-zero payload.
        assert!(matches!(
            validate_zip_budget(1, 0, 1, &limits),
            Err(CoreError::ZipBomb { .. })
        ));

        // Overflow guard via checked_add.
        let mut tracker = ZipBudgetTracker::new(limits);
        assert!(tracker.record_entry(100, 1_000).is_ok());
        assert!(matches!(
            tracker.record_entry(u64::MAX, 10),
            Err(CoreError::ZipBomb { .. })
        ));
    }

    #[test]
    fn escape_latex_text_neutralizes_injection_payloads() {
        let payload = r"\write18{rm -rf /} 100% $x_1^2$ & #tag ~home";
        let escaped = escape_latex_text(payload);
        assert_eq!(
            escaped,
            r"\textbackslash{}write18\{rm -rf /\} 100\% \$x\_1\textasciicircum{}2\$ \& \#tag \textasciitilde{}home"
        );
        assert!(!escaped.contains(r"\write18{"));

        let with_nul = "hello\0world";
        assert_eq!(escape_latex_text(with_nul), "helloworld");
    }

    #[test]
    fn sanitize_cite_key_blocks_injection_and_accepts_valid_keys() {
        assert_eq!(sanitize_cite_key("knuth:1984"), Ok("knuth:1984".to_string()));
        assert_eq!(
            sanitize_cite_key("doi:10.1000/xyz-2026_a+1"),
            Ok("doi:10.1000/xyz-2026_a+1".to_string())
        );

        let malicious = [
            "",
            "-leading-dash",
            "key..traversal",
            r"foo}\write18{calc}{bar",
            "key with space",
            "key,second",
            "key%comment",
            "key$math$",
            "key#1",
            "key~1",
            "key\nnext",
        ];

        for bad in malicious {
            assert!(
                matches!(sanitize_cite_key(bad), Err(CoreError::InvalidInput { .. })),
                "expected InvalidInput for cite key `{bad:?}`"
            );
        }

        let too_long = "a".repeat(MAX_CITE_KEY_BYTES + 1);
        assert!(matches!(
            sanitize_cite_key(&too_long),
            Err(CoreError::InvalidInput { .. })
        ));
    }

    #[test]
    fn validate_color_hex_normalizes_and_rejects_invalid_values() {
        assert_eq!(validate_color_hex("#1a73e8"), Ok("1A73E8".to_string()));
        assert_eq!(validate_color_hex("ff00aa"), Ok("FF00AA".to_string()));

        for bad in ["", "#fff", "12345", "1234567", "GGGGGG", "FF0000}\\cmd", "##112233"] {
            assert!(matches!(
                validate_color_hex(bad),
                Err(CoreError::InvalidInput { .. })
            ));
        }
    }

    #[test]
    fn office_com_app_and_latex_process_policy_enforce_invariants() {
        assert_eq!(OfficeComApp::Word.prog_id(), "Word.Application");
        assert_eq!(OfficeComApp::PowerPoint.prog_id(), "PowerPoint.Application");

        let limits = ResourceLimits::default();
        let token = CancelToken::new();
        let policy = LatexProcessPolicy::new(30, token.clone(), &limits)
            .expect("30s timeout should be valid");

        assert_eq!(
            policy.mandatory_args(),
            ["-no-shell-escape", "-interaction=nonstopmode", "-halt-on-error"]
        );
        assert_eq!(
            policy.mandatory_env(),
            [("openout_any", "p"), ("openin_any", "p")]
        );
        assert_eq!(policy.timeout(), Duration::from_secs(30));

        // Forbidden flags must be rejected.
        for bad_flag in [
            "-shell-escape",
            "--shell-escape",
            "-enable-write18",
            "-shell-restricted",
            "-interaction=scrollmode",
            "-no-halt-on-error",
        ] {
            assert!(matches!(
                policy.build_args("main.tex", &[bad_flag]),
                Err(CoreError::InvalidInput { .. })
            ));
        }

        // Unsafe input path must be rejected.
        assert!(matches!(
            policy.build_args("../escape.tex", &[]),
            Err(CoreError::PathTraversal { .. })
        ));

        // Safe invocation succeeds.
        let args = policy
            .build_args("paper/main.tex", &["-synctex=1"])
            .expect("safe args should succeed");
        assert_eq!(
            args,
            vec![
                "-no-shell-escape",
                "-interaction=nonstopmode",
                "-halt-on-error",
                "-synctex=1",
                "--",
                "paper/main.tex",
            ]
        );

        // CancelToken propagation across clones.
        assert!(!policy.cancel_token().is_cancelled());
        token.cancel();
        assert!(policy.cancel_token().is_cancelled());
        assert_eq!(
            policy.check_cancelled("compile"),
            Err(CoreError::cancelled("compile"))
        );
        assert_eq!(
            policy.build_args("paper/main.tex", &[]),
            Err(CoreError::cancelled("latex_build_args"))
        );
    }
}
