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

//! Security invariants for TeXSync v4:
//! - Independent path validators (`validate_user_selected_path` vs. `validate_safe_rel_path`)
//! - Symlink / NTFS junction / reparse-point rejection
//! - Zip Slip and anti-ZIP-bomb defense
//! - LaTeX contextual escaping and citation/color sanitization
//! - Closed COM application allowlist and hardened LaTeX subprocess policy

use std::fmt;
use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Duration;

use crate::error::CoreError;
use crate::limits::{MAX_COMPILE_TIMEOUT_SECS, ResourceLimits};

/// Maximum permitted length in bytes for a BibTeX citation key.
const MAX_CITE_KEY_BYTES: usize = 256;

/// Windows NTFS file attribute bit indicating a reparse point (symlink, junction, mount point).
#[cfg(windows)]
pub const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x0400;

/// Returns `true` if `meta` (from `fs::symlink_metadata`) represents a symbolic link,
/// NTFS junction, or Windows reparse point.
#[must_use]
pub fn is_symlink_or_reparse(meta: &fs::Metadata) -> bool {
    if meta.file_type().is_symlink() {
        return true;
    }
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        if (meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT) != 0 {
            return true;
        }
    }
    false
}

/// Checks `path` via `fs::symlink_metadata` and rejects symlinks, junctions, or reparse points.
///
/// Returns `Ok(Some(meta))` if the path exists and is not a symlink/reparse point,
/// `Ok(None)` if the path does not exist, or an error otherwise.
pub(crate) fn inspect_non_symlink(path: &Path) -> Result<Option<fs::Metadata>, CoreError> {
    match fs::symlink_metadata(path) {
        Ok(meta) => {
            if is_symlink_or_reparse(&meta) {
                return Err(CoreError::symlink_or_reparse_rejected(
                    path.display().to_string(),
                ));
            }
            Ok(Some(meta))
        }
        Err(err) if err.kind() == io::ErrorKind::NotFound => Ok(None),
        Err(err) => Err(CoreError::io("symlink_metadata", Some(path), &err)),
    }
}

/// Operation mode for validating an explicitly user-selected filesystem path.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum UserPathOp {
    /// The target file must already exist as a regular non-symlink file.
    OpenExisting,
    /// The parent directory must exist as a non-symlink directory; the target file
    /// may either not exist yet or exist as a regular non-symlink file.
    CreateOrOverwrite,
}

/// Capability token representing a canonicalized filesystem path explicitly
/// authorized by the user through [`validate_user_selected_path`].
///
/// The inner [`PathBuf`] is private so downstream APIs such as
/// [`crate::atomic_io::atomic_write_checked`] cannot be called with unvalidated strings.
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub struct AuthorizedUserPath(PathBuf);

impl AuthorizedUserPath {
    /// Returns the validated canonical [`Path`].
    #[must_use]
    pub fn as_path(&self) -> &Path {
        &self.0
    }

    /// Consumes the token and returns the underlying [`PathBuf`].
    #[must_use]
    pub fn into_path_buf(self) -> PathBuf {
        self.0
    }
}

impl AsRef<Path> for AuthorizedUserPath {
    fn as_ref(&self) -> &Path {
        &self.0
    }
}

impl fmt::Display for AuthorizedUserPath {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{}", self.0.display())
    }
}

/// Returns `true` if `raw` has valid absolute POSIX (`/foo`) or Windows drive (`C:\foo`, `C:/foo`)
/// syntax while excluding UNC network shares (`\\server\share`, `//server/share`) and Windows
/// device namespaces (`\\?\`, `\\.\`).
fn is_valid_absolute_user_path_syntax(raw: &str) -> bool {
    if raw.starts_with(r"\\") || raw.starts_with("//") {
        return false;
    }
    if raw.starts_with('/') {
        return true;
    }
    let bytes = raw.as_bytes();
    bytes.len() >= 3
        && bytes[0].is_ascii_alphabetic()
        && bytes[1] == b':'
        && (bytes[2] == b'\\' || bytes[2] == b'/')
}

/// Validates an explicitly user-selected absolute path (e.g., from a native OS file picker).
///
/// Accepts valid absolute Windows (`C:\Users\...\documento_ñ_α.tex`) and POSIX
/// (`/home/.../documento_ñ_α.tex`) paths including spaces and Unicode characters:
/// - Rejects empty paths, NUL/control characters, relative paths, UNC paths (`\\server\share`),
///   Windows device namespaces (`\\?\`, `\\.\`), and `..` traversal segments.
/// - For [`UserPathOp::OpenExisting`], verifies the file and its parent are not symlinks/reparse
///   points, verifies the target is a regular file, and canonicalizes the file path.
/// - For [`UserPathOp::CreateOrOverwrite`], verifies the parent directory exists and is not a
///   symlink/reparse point, canonicalizes the parent directory, and rejects an existing target
///   that is a symlink/reparse point or a directory.
///
/// # Errors
/// Returns:
/// - [`CoreError::UnauthorizedPath`] for malformed, relative, UNC, device, traversal, or non-file paths.
/// - [`CoreError::SymlinkOrReparseRejected`] if the target or its parent is a symlink/junction/reparse point.
/// - [`CoreError::Io`] if the file (for `OpenExisting`) or parent directory (for `CreateOrOverwrite`)
///   cannot be accessed or canonicalized.
pub fn validate_user_selected_path(
    raw: &str,
    op: UserPathOp,
) -> Result<AuthorizedUserPath, CoreError> {
    if raw.trim().is_empty()
        || raw.contains('\0')
        || raw.chars().any(char::is_control)
        || !is_valid_absolute_user_path_syntax(raw)
    {
        return Err(CoreError::unauthorized_path(raw));
    }

    if raw.split(['/', '\\']).any(|seg| seg == "..") {
        return Err(CoreError::unauthorized_path(raw));
    }

    let path = Path::new(raw);
    let file_name = path
        .file_name()
        .ok_or_else(|| CoreError::unauthorized_path(raw))?;
    if file_name == "." || file_name == ".." {
        return Err(CoreError::unauthorized_path(raw));
    }

    match op {
        UserPathOp::OpenExisting => {
            if let Some(parent) = path.parent() {
                if !parent.as_os_str().is_empty() {
                    let _ = inspect_non_symlink(parent)?;
                }
            }

            let meta = fs::symlink_metadata(path).map_err(|err| {
                CoreError::io("validate_user_selected_path_stat", Some(path), &err)
            })?;
            if is_symlink_or_reparse(&meta) {
                return Err(CoreError::symlink_or_reparse_rejected(raw));
            }
            if !meta.is_file() {
                return Err(CoreError::unauthorized_path(raw));
            }

            let canonical = fs::canonicalize(path).map_err(|err| {
                CoreError::io("validate_user_selected_path_canonicalize", Some(path), &err)
            })?;
            let _ = inspect_non_symlink(&canonical)?;
            Ok(AuthorizedUserPath(canonical))
        }
        UserPathOp::CreateOrOverwrite => {
            let parent = path
                .parent()
                .filter(|p| !p.as_os_str().is_empty())
                .ok_or_else(|| CoreError::unauthorized_path(raw))?;

            let parent_meta = fs::symlink_metadata(parent).map_err(|err| {
                CoreError::io(
                    "validate_user_selected_path_parent_stat",
                    Some(parent),
                    &err,
                )
            })?;
            if is_symlink_or_reparse(&parent_meta) {
                return Err(CoreError::symlink_or_reparse_rejected(
                    parent.display().to_string(),
                ));
            }
            if !parent_meta.is_dir() {
                return Err(CoreError::unauthorized_path(raw));
            }

            let canonical_parent = fs::canonicalize(parent).map_err(|err| {
                CoreError::io(
                    "validate_user_selected_path_parent_canonicalize",
                    Some(parent),
                    &err,
                )
            })?;
            let candidate = canonical_parent.join(file_name);

            if let Some(existing_meta) = inspect_non_symlink(&candidate)? {
                if !existing_meta.is_file() {
                    return Err(CoreError::unauthorized_path(raw));
                }
            }

            Ok(AuthorizedUserPath(candidate))
        }
    }
}

/// Lexically validates an internal relative path without touching the filesystem.
///
/// Accepts exclusively clean relative POSIX paths (e.g., `sections/intro.tex`).
/// Rejects:
/// - Empty strings
/// - NUL bytes (`\0`) and Unicode/ASCII control characters
/// - UNC paths (`\\server\share`, `//server/share`) and backslashes (`\`)
/// - Leading `/` (POSIX absolute paths)
/// - Windows drive prefixes (e.g., `C:\`, `C:/`, `C:foo`) or colons in segments
/// - `.` and `..` segments or empty path segments (`//`, trailing `/`)
///
/// # Errors
/// Returns [`CoreError::PathTraversal`] if any safety invariant is violated.
pub fn validate_safe_rel_path_lexical(raw: &str) -> Result<String, CoreError> {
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

/// Validates and resolves an internal relative path strictly inside `base_dir`.
///
/// Combines [`validate_safe_rel_path_lexical`] with filesystem boundary enforcement:
/// - Rejects absolute paths, `..`, Windows drive prefixes (`C:`), UNC paths (`\\server\share`),
///   and backslashes.
/// - Verifies `base_dir` is an existing non-symlink directory and canonicalizes it.
/// - Walks every path component under `base_dir`, rejecting any symlink, NTFS junction,
///   or Windows reparse point encountered along the way.
/// - Confirms the resolved path remains strictly contained within the canonical `base_dir`.
///
/// # Errors
/// Returns [`CoreError::PathTraversal`] on lexical or containment violations,
/// [`CoreError::SymlinkOrReparseRejected`] if `base_dir` or any traversed component is a
/// symlink/junction/reparse point, or [`CoreError::Io`] if `base_dir` cannot be accessed.
pub fn validate_safe_rel_path(base_dir: &Path, raw: &str) -> Result<PathBuf, CoreError> {
    let rel = validate_safe_rel_path_lexical(raw)?;

    let base_meta = fs::symlink_metadata(base_dir)
        .map_err(|err| CoreError::io("validate_safe_rel_path_base_stat", Some(base_dir), &err))?;
    if is_symlink_or_reparse(&base_meta) {
        return Err(CoreError::symlink_or_reparse_rejected(
            base_dir.display().to_string(),
        ));
    }
    if !base_meta.is_dir() {
        return Err(CoreError::path_traversal(
            raw,
            "base directory is not a directory",
        ));
    }

    let canonical_base = fs::canonicalize(base_dir).map_err(|err| {
        CoreError::io(
            "validate_safe_rel_path_base_canonicalize",
            Some(base_dir),
            &err,
        )
    })?;

    let mut current = canonical_base.clone();
    let mut deepest_existing = canonical_base.clone();
    let mut all_exist = true;

    for segment in rel.split('/') {
        current.push(segment);
        match inspect_non_symlink(&current)? {
            Some(_) => {
                if all_exist {
                    deepest_existing = current.clone();
                }
            }
            None => {
                all_exist = false;
            }
        }
    }

    let canonical_existing = fs::canonicalize(&deepest_existing).map_err(|err| {
        CoreError::io(
            "validate_safe_rel_path_canonicalize",
            Some(&deepest_existing),
            &err,
        )
    })?;
    if !canonical_existing.starts_with(&canonical_base) {
        return Err(CoreError::path_traversal(
            raw,
            "resolved path escapes base directory",
        ));
    }

    if all_exist {
        Ok(canonical_existing)
    } else {
        if !current.starts_with(&canonical_base) {
            return Err(CoreError::path_traversal(
                raw,
                "candidate path escapes base directory",
            ));
        }
        Ok(current)
    }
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
    if raw.starts_with(r"\\") || raw.starts_with("//") {
        return Some("UNC network path is not allowed");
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
        let safe_input = validate_safe_rel_path_lexical(input_rel_path)?;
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
    use std::sync::atomic::AtomicU64;

    use super::*;

    static SEC_TEST_SEQ: AtomicU64 = AtomicU64::new(0);

    fn unique_sec_dir(label: &str) -> PathBuf {
        let seq = SEC_TEST_SEQ.fetch_add(1, Ordering::Relaxed);
        let pid = std::process::id();
        let dir = std::env::temp_dir().join(format!("texsync_sec_{label}_{pid}_{seq}"));
        fs::create_dir_all(&dir).expect("security test temp dir should be creatable");
        dir
    }

    #[test]
    fn user_selected_path_accepts_absolute_unicode_and_spaces_for_open_and_create() {
        let root = unique_sec_dir("user_path_ok");
        let spaced_dir = root.join("Carpeta con Espacios");
        fs::create_dir_all(&spaced_dir).expect("spaced dir");

        let new_file = spaced_dir.join("documento_ñ_α.tex");
        let new_raw = new_file.to_string_lossy().into_owned();

        // Non-existent file fails OpenExisting, succeeds CreateOrOverwrite.
        assert!(matches!(
            validate_user_selected_path(&new_raw, UserPathOp::OpenExisting),
            Err(CoreError::Io { .. })
        ));
        let authorized_create =
            validate_user_selected_path(&new_raw, UserPathOp::CreateOrOverwrite)
                .expect("CreateOrOverwrite should authorize new Unicode file");
        assert!(authorized_create.as_path().ends_with("documento_ñ_α.tex"));

        // Create file and validate OpenExisting.
        fs::write(authorized_create.as_path(), b"\\documentclass{article}")
            .expect("write unicode file");
        let authorized_open = validate_user_selected_path(&new_raw, UserPathOp::OpenExisting)
            .expect("OpenExisting should authorize existing file");
        assert_eq!(authorized_open.as_path(), authorized_create.as_path());

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn user_selected_path_rejects_relative_unc_device_and_traversal_inputs() {
        let invalid = [
            "",
            "   ",
            "relative/doc.tex",
            "../escape.tex",
            "/tmp/../etc/passwd",
            r"\\server\share\doc.tex",
            "//server/share/doc.tex",
            r"\\?\C:\Windows\System32\cmd.exe",
            r"\\.\PhysicalDrive0",
            "/tmp/bad\0name.tex",
            "/tmp/bad\nname.tex",
        ];

        for raw in invalid {
            assert!(
                matches!(
                    validate_user_selected_path(raw, UserPathOp::CreateOrOverwrite),
                    Err(CoreError::UnauthorizedPath(_))
                ),
                "expected UnauthorizedPath for `{raw:?}`"
            );
        }
    }

    #[test]
    fn path_traversal_lexical_rejects_dangerous_inputs_and_accepts_safe_rel_paths() {
        assert_eq!(
            validate_safe_rel_path_lexical("chapters/intro.tex"),
            Ok("chapters/intro.tex".to_string())
        );

        let malicious = [
            "",
            "..",
            "../secret.tex",
            "chapters/../../etc/passwd",
            "./local.tex",
            "/etc/passwd",
            r"\\server\share\evil.tex",
            "//server/share/evil.tex",
            r"C:\Windows\System32\cmd.exe",
            "C:/Users/evil.tex",
            "D:relative.tex",
            r"chapters\intro.tex",
            "chapters/intro\0.tex",
            "chapters/bad\nname.tex",
            "chapters//double.tex",
            "chapters/trailing/",
            "stream:ads.tex",
        ];

        for bad in malicious {
            assert!(
                matches!(
                    validate_safe_rel_path_lexical(bad),
                    Err(CoreError::PathTraversal { .. })
                ),
                "expected PathTraversal for `{bad:?}`"
            );
        }
    }

    #[test]
    fn safe_rel_path_with_base_dir_resolves_inside_base_and_rejects_escapes() {
        let base = unique_sec_dir("safe_rel_base");
        let sections = base.join("sections");
        fs::create_dir_all(&sections).expect("sections dir");
        let target = sections.join("s1.tex");
        fs::write(&target, b"% section 1").expect("write s1.tex");

        let resolved =
            validate_safe_rel_path(&base, "sections/s1.tex").expect("valid rel path should pass");
        assert_eq!(
            resolved,
            fs::canonicalize(&target).expect("canonicalize target")
        );

        let new_rel = validate_safe_rel_path(&base, "sections/new_doc_ñ.tex")
            .expect("non-existent leaf inside base_dir should be allowed");
        assert!(new_rel.ends_with("new_doc_ñ.tex"));

        for bad in [
            "../outside.tex",
            "/etc/passwd",
            r"\\server\share\file.tex",
            "C:/Windows/win.ini",
        ] {
            assert!(matches!(
                validate_safe_rel_path(&base, bad),
                Err(CoreError::PathTraversal { .. })
            ));
        }

        let _ = fs::remove_dir_all(&base);
    }

    #[cfg(unix)]
    #[test]
    fn validators_reject_symlinks_in_user_and_relative_paths() {
        use std::os::unix::fs::symlink;

        let root = unique_sec_dir("symlink_reject");
        let outside = unique_sec_dir("symlink_outside");
        let secret = outside.join("secret.tex");
        fs::write(&secret, b"top-secret").expect("write secret");

        let link_file = root.join("link.tex");
        symlink(&secret, &link_file).expect("create file symlink");

        let link_dir = root.join("linked_dir");
        symlink(&outside, &link_dir).expect("create dir symlink");

        // validate_user_selected_path rejects symlink file for both operations.
        let link_file_str = link_file.to_string_lossy().into_owned();
        assert!(matches!(
            validate_user_selected_path(&link_file_str, UserPathOp::OpenExisting),
            Err(CoreError::SymlinkOrReparseRejected(_))
        ));
        assert!(matches!(
            validate_user_selected_path(&link_file_str, UserPathOp::CreateOrOverwrite),
            Err(CoreError::SymlinkOrReparseRejected(_))
        ));

        // validate_user_selected_path rejects file inside symlink parent directory.
        let nested_in_link = link_dir.join("new.tex").to_string_lossy().into_owned();
        assert!(matches!(
            validate_user_selected_path(&nested_in_link, UserPathOp::CreateOrOverwrite),
            Err(CoreError::SymlinkOrReparseRejected(_))
        ));

        // validate_safe_rel_path rejects both symlink leaf and symlink intermediate directory.
        assert!(matches!(
            validate_safe_rel_path(&root, "link.tex"),
            Err(CoreError::SymlinkOrReparseRejected(_))
        ));
        assert!(matches!(
            validate_safe_rel_path(&root, "linked_dir/secret.tex"),
            Err(CoreError::SymlinkOrReparseRejected(_))
        ));

        let _ = fs::remove_dir_all(&root);
        let _ = fs::remove_dir_all(&outside);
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
            r"word\document.xml",
            r"..\..\evil.dll",
            r"C:\evil.xml",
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

        assert!(validate_zip_budget(12, 10_000, 120_000, &limits).is_ok());

        assert!(matches!(
            validate_zip_budget(limits.max_zip_entries + 1, 100_000, 100_000, &limits),
            Err(CoreError::ZipBomb { .. })
        ));

        assert!(matches!(
            validate_zip_budget(
                10,
                limits.max_zip_uncompressed_bytes,
                limits.max_zip_uncompressed_bytes + 1,
                &limits
            ),
            Err(CoreError::ZipBomb { .. })
        ));

        assert!(matches!(
            validate_zip_budget(1, 1_000, 101_000, &limits),
            Err(CoreError::ZipBomb { .. })
        ));

        assert!(matches!(
            validate_zip_budget(1, 0, 1, &limits),
            Err(CoreError::ZipBomb { .. })
        ));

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
        assert_eq!(
            sanitize_cite_key("knuth:1984"),
            Ok("knuth:1984".to_string())
        );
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

        for bad in [
            "",
            "#fff",
            "12345",
            "1234567",
            "GGGGGG",
            r"FF0000}\cmd",
            "##112233",
        ] {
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
            [
                "-no-shell-escape",
                "-interaction=nonstopmode",
                "-halt-on-error"
            ]
        );
        assert_eq!(
            policy.mandatory_env(),
            [("openout_any", "p"), ("openin_any", "p")]
        );
        assert_eq!(policy.timeout(), Duration::from_secs(30));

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

        assert!(matches!(
            policy.build_args("../escape.tex", &[]),
            Err(CoreError::PathTraversal { .. })
        ));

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
