// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! TinyTeX distribution management, HTTPS provenance validation, binary
//! discovery, and pure-Rust FIPS 180-4 SHA-256 integrity verification.

use std::fmt;
use std::fs::File;
use std::io::{self, Read};
use std::path::{Path, PathBuf};

/// Default TinyTeX Windows self-extracting installer archive name.
pub const DEFAULT_TINYTEX_INSTALLER_FILENAME: &str = "TinyTeX-1-windows-v2026.11.exe";

/// Default TinyTeX release tag paired with [`DEFAULT_TINYTEX_INSTALLER_FILENAME`].
pub const DEFAULT_TINYTEX_RELEASE_TAG: &str = "v2026.11";

/// Allowlisted HTTPS hostnames permitted for TinyTeX downloads.
pub const ALLOWED_DOWNLOAD_HOSTS: &[&str] = &[
    "github.com",
    "objects.githubusercontent.com",
    "release-assets.githubusercontent.com",
    "yihui.org",
    "ctan.org",
    "mirrors.ctan.org",
];

/// FIPS 180-4 SHA-256 initial hash values (`H0..H7`).
const SHA256_INITIAL_STATE: [u32; 8] = [
    0x6a09_e667,
    0xbb67_ae85,
    0x3c6e_f372,
    0xa54f_f53a,
    0x510e_527f,
    0x9b05_688c,
    0x1f83_d9ab,
    0x5be0_cd19,
];

/// FIPS 180-4 SHA-256 round constants (`K[0..64]`).
const SHA256_K: [u32; 64] = [
    0x428a_2f98, 0x7137_4491, 0xb5c0_fbcf, 0xe9b5_dba5,
    0x3956_c25b, 0x59f1_11f1, 0x923f_82a4, 0xab1c_5ed5,
    0xd807_aa98, 0x1283_5b01, 0x2431_85be, 0x550c_7dc3,
    0x72be_5d74, 0x80de_b1fe, 0x9bdc_06a7, 0xc19b_f174,
    0xe49b_69c1, 0xefbe_4786, 0x0fc1_9dc6, 0x240c_a1cc,
    0x2de9_2c6f, 0x4a74_84aa, 0x5cb0_a9dc, 0x76f9_88da,
    0x983e_5152, 0xa831_c66d, 0xb003_27c8, 0xbf59_7fc7,
    0xc6e0_0bf3, 0xd5a7_9147, 0x06ca_6351, 0x1429_2967,
    0x27b7_0a85, 0x2e1b_2138, 0x4d2c_6dfc, 0x5338_0d13,
    0x650a_7354, 0x766a_0abb, 0x81c2_c92e, 0x9272_2c85,
    0xa2bf_e8a1, 0xa81a_664b, 0xc24b_8b70, 0xc76c_51a3,
    0xd192_e819, 0xd699_0624, 0xf40e_3585, 0x106a_a070,
    0x19a4_c116, 0x1e37_6c08, 0x2748_774c, 0x34b0_bcb5,
    0x391c_0cb3, 0x4ed8_aa4a, 0x5b9c_ca4f, 0x682e_6ff3,
    0x748f_82ee, 0x78a5_636f, 0x84c8_7814, 0x8cc7_0208,
    0x90be_fffa, 0xa450_6ceb, 0xbef9_a3f7, 0xc671_78f2,
];

const HEX_LOWER: &[u8; 16] = b"0123456789abcdef";

/// Streaming pure-Rust SHA-256 hasher (FIPS 180-4) with zero external dependencies.
#[derive(Debug, Clone)]
pub struct Sha256Hasher {
    state: [u32; 8],
    buffer: [u8; 64],
    buffer_len: usize,
    total_bytes: u64,
}

impl Default for Sha256Hasher {
    fn default() -> Self {
        Self::new()
    }
}

impl Sha256Hasher {
    /// Creates a new SHA-256 hasher initialized to the FIPS 180-4 IV.
    #[must_use]
    pub const fn new() -> Self {
        Self {
            state: SHA256_INITIAL_STATE,
            buffer: [0u8; 64],
            buffer_len: 0,
            total_bytes: 0,
        }
    }

    /// Feeds an arbitrary byte slice into the hash computation.
    pub fn update(&mut self, mut data: &[u8]) {
        self.total_bytes = self.total_bytes.wrapping_add(data.len() as u64);

        if self.buffer_len > 0 {
            let needed = 64 - self.buffer_len;
            if data.len() < needed {
                self.buffer[self.buffer_len..self.buffer_len + data.len()].copy_from_slice(data);
                self.buffer_len += data.len();
                return;
            }
            self.buffer[self.buffer_len..64].copy_from_slice(&data[..needed]);
            let block = self.buffer;
            Self::compress(&mut self.state, &block);
            self.buffer_len = 0;
            data = &data[needed..];
        }

        let mut chunks = data.chunks_exact(64);
        for chunk in &mut chunks {
            let mut block = [0u8; 64];
            block.copy_from_slice(chunk);
            Self::compress(&mut self.state, &block);
        }

        let rem = chunks.remainder();
        if !rem.is_empty() {
            self.buffer[..rem.len()].copy_from_slice(rem);
            self.buffer_len = rem.len();
        }
    }

    /// Finalizes the hash and returns the 32-byte digest.
    #[must_use]
    pub fn finalize(mut self) -> [u8; 32] {
        let total_bits = self.total_bytes.wrapping_mul(8);

        self.buffer[self.buffer_len] = 0x80;
        self.buffer_len += 1;

        if self.buffer_len > 56 {
            self.buffer[self.buffer_len..64].fill(0);
            let block = self.buffer;
            Self::compress(&mut self.state, &block);
            self.buffer.fill(0);
            self.buffer_len = 0;
        } else {
            self.buffer[self.buffer_len..56].fill(0);
        }

        self.buffer[56..64].copy_from_slice(&total_bits.to_be_bytes());
        let final_block = self.buffer;
        Self::compress(&mut self.state, &final_block);

        let mut digest = [0u8; 32];
        for (i, word) in self.state.iter().enumerate() {
            digest[i * 4..i * 4 + 4].copy_from_slice(&word.to_be_bytes());
        }
        digest
    }

    /// Finalizes the hash and returns the 64-character lowercase hexadecimal digest.
    #[must_use]
    pub fn finalize_hex(self) -> String {
        encode_hex_lower(&self.finalize())
    }

    fn compress(state: &mut [u32; 8], block: &[u8; 64]) {
        let mut w = [0u32; 64];
        for (i, slot) in w.iter_mut().take(16).enumerate() {
            let off = i * 4;
            *slot = u32::from_be_bytes([
                block[off],
                block[off + 1],
                block[off + 2],
                block[off + 3],
            ]);
        }

        for i in 16..64 {
            let s0 = w[i - 15].rotate_right(7) ^ w[i - 15].rotate_right(18) ^ (w[i - 15] >> 3);
            let s1 = w[i - 2].rotate_right(17) ^ w[i - 2].rotate_right(19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16]
                .wrapping_add(s0)
                .wrapping_add(w[i - 7])
                .wrapping_add(s1);
        }

        let [mut a, mut b, mut c, mut d, mut e, mut f, mut g, mut h] = *state;

        for i in 0..64 {
            let s1 = e.rotate_right(6) ^ e.rotate_right(11) ^ e.rotate_right(25);
            let ch = (e & f) ^ ((!e) & g);
            let temp1 = h
                .wrapping_add(s1)
                .wrapping_add(ch)
                .wrapping_add(SHA256_K[i])
                .wrapping_add(w[i]);
            let s0 = a.rotate_right(2) ^ a.rotate_right(13) ^ a.rotate_right(22);
            let maj = (a & b) ^ (a & c) ^ (b & c);
            let temp2 = s0.wrapping_add(maj);

            h = g;
            g = f;
            f = e;
            e = d.wrapping_add(temp1);
            d = c;
            c = b;
            b = a;
            a = temp1.wrapping_add(temp2);
        }

        state[0] = state[0].wrapping_add(a);
        state[1] = state[1].wrapping_add(b);
        state[2] = state[2].wrapping_add(c);
        state[3] = state[3].wrapping_add(d);
        state[4] = state[4].wrapping_add(e);
        state[5] = state[5].wrapping_add(f);
        state[6] = state[6].wrapping_add(g);
        state[7] = state[7].wrapping_add(h);
    }
}

/// Computes the raw 32-byte SHA-256 digest of `data`.
#[must_use]
pub fn sha256_bytes(data: &[u8]) -> [u8; 32] {
    let mut hasher = Sha256Hasher::new();
    hasher.update(data);
    hasher.finalize()
}

/// Computes the 64-character lowercase hexadecimal SHA-256 digest of `data`.
#[must_use]
pub fn sha256_hex(data: &[u8]) -> String {
    encode_hex_lower(&sha256_bytes(data))
}

/// Streams a file from disk and computes its lowercase hexadecimal SHA-256 digest.
///
/// # Errors
///
/// Returns [`InstallerError::Io`] if the file cannot be opened or read.
pub fn sha256_file(path: &Path) -> Result<String, InstallerError> {
    let mut file = File::open(path).map_err(|source| InstallerError::Io {
        path: path.to_path_buf(),
        message: source.to_string(),
    })?;
    let mut hasher = Sha256Hasher::new();
    let mut chunk = [0u8; 64 * 1024];
    loop {
        let read_n = file.read(&mut chunk).map_err(|source| InstallerError::Io {
            path: path.to_path_buf(),
            message: source.to_string(),
        })?;
        if read_n == 0 {
            break;
        }
        hasher.update(&chunk[..read_n]);
    }
    Ok(hasher.finalize_hex())
}

/// Performs a constant-time, case-insensitive comparison of two 64-char hex digests.
#[must_use]
pub fn constant_time_eq_hex(left: &str, right: &str) -> bool {
    let l = left.trim().as_bytes();
    let r = right.trim().as_bytes();
    if l.len() != 64 || r.len() != 64 {
        return false;
    }
    let mut diff = 0u8;
    for (&lb, &rb) in l.iter().zip(r.iter()) {
        if !lb.is_ascii_hexdigit() || !rb.is_ascii_hexdigit() {
            return false;
        }
        diff |= lb.to_ascii_lowercase() ^ rb.to_ascii_lowercase();
    }
    diff == 0
}

/// Verifies that `data` matches `expected_hex` (64 hex chars, case-insensitive).
///
/// # Errors
///
/// Returns [`InstallerError::InvalidExpectedHash`] if `expected_hex` is not a valid
/// 64-character hex string, or [`InstallerError::HashMismatch`] if the digests differ.
pub fn verify_sha256(data: &[u8], expected_hex: &str) -> Result<String, InstallerError> {
    let trimmed = expected_hex.trim();
    if trimmed.len() != 64 || !trimmed.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err(InstallerError::InvalidExpectedHash(trimmed.to_string()));
    }
    let actual = sha256_hex(data);
    if constant_time_eq_hex(&actual, trimmed) {
        Ok(actual)
    } else {
        Err(InstallerError::HashMismatch {
            expected: trimmed.to_ascii_lowercase(),
            actual,
        })
    }
}

fn encode_hex_lower(bytes: &[u8]) -> String {
    let mut out = String::with_capacity(bytes.len() * 2);
    for &b in bytes {
        out.push(char::from(HEX_LOWER[(b >> 4) as usize]));
        out.push(char::from(HEX_LOWER[(b & 0x0f) as usize]));
    }
    out
}

/// Known TeX distribution binaries managed or probed by [`TinyTexInstaller`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub enum DistributionBinary {
    /// `pdflatex` PDF TeX engine.
    PdfLatex,
    /// `lualatex` LuaTeX engine.
    LuaLatex,
    /// `xelatex` XeTeX engine.
    XeLatex,
    /// `tlmgr` TeX Live package manager.
    Tlmgr,
    /// `chktex` LaTeX linter.
    ChkTex,
}

impl DistributionBinary {
    /// Canonical executable base name without platform extension.
    #[must_use]
    pub const fn executable_name(self) -> &'static str {
        match self {
            Self::PdfLatex => "pdflatex",
            Self::LuaLatex => "lualatex",
            Self::XeLatex => "xelatex",
            Self::Tlmgr => "tlmgr",
            Self::ChkTex => "chktex",
        }
    }

    /// All binaries probed by [`TinyTexInstaller::detect_binaries`].
    pub const ALL: [Self; 5] = [
        Self::PdfLatex,
        Self::LuaLatex,
        Self::XeLatex,
        Self::Tlmgr,
        Self::ChkTex,
    ];
}

impl fmt::Display for DistributionBinary {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(self.executable_name())
    }
}

/// Discovered executables inside a TinyTeX installation root.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct InstalledToolchain {
    /// Root directory of the TinyTeX installation.
    pub install_root: PathBuf,
    /// Path to `pdflatex` if detected.
    pub pdflatex: Option<PathBuf>,
    /// Path to `lualatex` if detected.
    pub lualatex: Option<PathBuf>,
    /// Path to `xelatex` if detected.
    pub xelatex: Option<PathBuf>,
    /// Path to `tlmgr` if detected.
    pub tlmgr: Option<PathBuf>,
    /// Path to `chktex` if detected.
    pub chktex: Option<PathBuf>,
}

impl InstalledToolchain {
    /// Returns the detected path for a specific [`DistributionBinary`].
    #[must_use]
    pub fn binary_path(&self, bin: DistributionBinary) -> Option<&Path> {
        match bin {
            DistributionBinary::PdfLatex => self.pdflatex.as_deref(),
            DistributionBinary::LuaLatex => self.lualatex.as_deref(),
            DistributionBinary::XeLatex => self.xelatex.as_deref(),
            DistributionBinary::Tlmgr => self.tlmgr.as_deref(),
            DistributionBinary::ChkTex => self.chktex.as_deref(),
        }
    }

    /// Returns `true` when at least `pdflatex` and `tlmgr` are available.
    #[must_use]
    pub fn is_ready(&self) -> bool {
        self.pdflatex.is_some() && self.tlmgr.is_some()
    }

    /// Lists all binaries from [`DistributionBinary::ALL`] that were not found.
    #[must_use]
    pub fn missing_binaries(&self) -> Vec<DistributionBinary> {
        DistributionBinary::ALL
            .into_iter()
            .filter(|&bin| self.binary_path(bin).is_none())
            .collect()
    }
}

/// Configuration for [`TinyTexInstaller`].
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct TinyTexConfig {
    /// Target directory where TinyTeX is installed or expected to reside.
    pub install_root: PathBuf,
    /// Expected installer binary filename (defaults to [`DEFAULT_TINYTEX_INSTALLER_FILENAME`]).
    pub installer_filename: String,
    /// Release tag associated with the installer archive.
    pub release_tag: String,
    /// Optional pinned SHA-256 hex digest for the installer archive.
    pub expected_sha256: Option<String>,
    /// Allowlisted HTTPS hostnames permitted for installer downloads.
    pub allowed_hosts: Vec<String>,
}

impl TinyTexConfig {
    /// Creates a default configuration rooted at `install_root`.
    #[must_use]
    pub fn new(install_root: impl Into<PathBuf>) -> Self {
        Self {
            install_root: install_root.into(),
            installer_filename: DEFAULT_TINYTEX_INSTALLER_FILENAME.to_string(),
            release_tag: DEFAULT_TINYTEX_RELEASE_TAG.to_string(),
            expected_sha256: None,
            allowed_hosts: ALLOWED_DOWNLOAD_HOSTS
                .iter()
                .map(|host| (*host).to_string())
                .collect(),
        }
    }

    /// Pins the expected SHA-256 hex digest for installer verification.
    #[must_use]
    pub fn with_expected_sha256(mut self, sha256_hex: impl Into<String>) -> Self {
        self.expected_sha256 = Some(sha256_hex.into());
        self
    }
}

/// Errors produced during TinyTeX URL validation, integrity checking, or probing.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum InstallerError {
    /// Download URL does not use HTTPS or is structurally malformed.
    InsecureOrMalformedUrl(String),
    /// Download URL host is not present in the configured allowlist.
    DisallowedHost {
        /// Extracted host from the candidate URL.
        host: String,
    },
    /// Expected SHA-256 digest string is not 64 ASCII hexadecimal characters.
    InvalidExpectedHash(String),
    /// Computed SHA-256 digest did not match the expected digest.
    HashMismatch {
        /// Expected lowercase hex digest.
        expected: String,
        /// Actual computed lowercase hex digest.
        actual: String,
    },
    /// No expected SHA-256 digest was configured before calling verification.
    MissingExpectedHash,
    /// Installer filename is invalid or attempts path traversal.
    InvalidInstallerFilename(String),
    /// Filesystem I/O failure.
    Io {
        /// Path involved in the I/O operation.
        path: PathBuf,
        /// Error detail message.
        message: String,
    },
}

impl fmt::Display for InstallerError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::InsecureOrMalformedUrl(url) => {
                write!(f, "download URL must be a valid HTTPS URL: {url}")
            }
            Self::DisallowedHost { host } => {
                write!(f, "download host `{host}` is not in the HTTPS allowlist")
            }
            Self::InvalidExpectedHash(hash) => {
                write!(
                    f,
                    "expected SHA-256 digest must be 64 hex characters, got `{hash}`"
                )
            }
            Self::HashMismatch { expected, actual } => {
                write!(
                    f,
                    "SHA-256 integrity check failed: expected {expected}, got {actual}"
                )
            }
            Self::MissingExpectedHash => {
                write!(f, "no expected SHA-256 digest configured for installer")
            }
            Self::InvalidInstallerFilename(name) => {
                write!(f, "invalid TinyTeX installer filename: `{name}`")
            }
            Self::Io { path, message } => {
                write!(f, "I/O error at {}: {message}", path.display())
            }
        }
    }
}

impl std::error::Error for InstallerError {}

impl From<io::Error> for InstallerError {
    fn from(err: io::Error) -> Self {
        Self::Io {
            path: PathBuf::new(),
            message: err.to_string(),
        }
    }
}

/// Manages TinyTeX installation provenance, SHA-256 verification, and binary discovery.
#[derive(Debug, Clone)]
pub struct TinyTexInstaller {
    config: TinyTexConfig,
}

impl TinyTexInstaller {
    /// Creates a new [`TinyTexInstaller`] from `config`.
    #[must_use]
    pub const fn new(config: TinyTexConfig) -> Self {
        Self { config }
    }

    /// Returns a reference to the active [`TinyTexConfig`].
    #[must_use]
    pub const fn config(&self) -> &TinyTexConfig {
        &self.config
    }

    /// Returns the canonical GitHub release HTTPS URL for the configured installer.
    ///
    /// # Errors
    ///
    /// Returns [`InstallerError::InvalidInstallerFilename`] if the filename contains
    /// path separators or traversal components, or an URL validation error if the
    /// configured allowlist rejects `github.com`.
    pub fn canonical_download_url(&self) -> Result<String, InstallerError> {
        let filename = &self.config.installer_filename;
        if filename.is_empty()
            || filename.contains('/')
            || filename.contains('\\')
            || filename.contains("..")
            || filename.bytes().any(|b| b.is_ascii_control() || b == b' ')
        {
            return Err(InstallerError::InvalidInstallerFilename(filename.clone()));
        }
        let url = format!(
            "https://github.com/rstudio/tinytex-releases/releases/download/{}/{}",
            self.config.release_tag, filename
        );
        self.verify_download_url(&url)?;
        Ok(url)
    }

    /// Validates that `url` uses HTTPS, has no userinfo or path traversal, and
    /// targets a host in [`TinyTexConfig::allowed_hosts`].
    ///
    /// # Errors
    ///
    /// Returns [`InstallerError::InsecureOrMalformedUrl`] or
    /// [`InstallerError::DisallowedHost`] when the URL violates provenance policy.
    pub fn verify_download_url(&self, url: &str) -> Result<String, InstallerError> {
        let trimmed = url.trim();
        let Some(rest) = trimmed.strip_prefix("https://") else {
            return Err(InstallerError::InsecureOrMalformedUrl(trimmed.to_string()));
        };

        if rest.is_empty()
            || trimmed
                .bytes()
                .any(|b| b.is_ascii_control() || b.is_ascii_whitespace())
        {
            return Err(InstallerError::InsecureOrMalformedUrl(trimmed.to_string()));
        }

        let (authority, path_and_query) = match rest.find('/') {
            Some(idx) => (&rest[..idx], &rest[idx..]),
            None => (rest, "/"),
        };

        // Reject userinfo (`user:pass@host`) and empty authority.
        if authority.is_empty() || authority.contains('@') {
            return Err(InstallerError::InsecureOrMalformedUrl(trimmed.to_string()));
        }

        // Reject traversal segments in the URL path.
        let path_only = path_and_query
            .split(['?', '#'])
            .next()
            .unwrap_or(path_and_query);
        if path_only.split('/').any(|seg| seg == "..") {
            return Err(InstallerError::InsecureOrMalformedUrl(trimmed.to_string()));
        }

        let host = match authority.split_once(':') {
            Some((h, port)) => {
                if port.is_empty() || !port.bytes().all(|b| b.is_ascii_digit()) {
                    return Err(InstallerError::InsecureOrMalformedUrl(trimmed.to_string()));
                }
                h
            }
            None => authority,
        }
        .to_ascii_lowercase();

        if host.is_empty() {
            return Err(InstallerError::InsecureOrMalformedUrl(trimmed.to_string()));
        }

        let allowed = self
            .config
            .allowed_hosts
            .iter()
            .any(|candidate| candidate.eq_ignore_ascii_case(&host));
        if !allowed {
            return Err(InstallerError::DisallowedHost { host });
        }

        Ok(host)
    }

    /// Verifies an installer file on disk against the configured `expected_sha256`.
    ///
    /// # Errors
    ///
    /// Returns [`InstallerError::MissingExpectedHash`],
    /// [`InstallerError::InvalidExpectedHash`], [`InstallerError::HashMismatch`],
    /// or [`InstallerError::Io`].
    pub fn verify_installer_file(&self, installer_path: &Path) -> Result<String, InstallerError> {
        let expected = self
            .config
            .expected_sha256
            .as_deref()
            .ok_or(InstallerError::MissingExpectedHash)?;
        let trimmed = expected.trim();
        if trimmed.len() != 64 || !trimmed.bytes().all(|b| b.is_ascii_hexdigit()) {
            return Err(InstallerError::InvalidExpectedHash(trimmed.to_string()));
        }
        let actual = sha256_file(installer_path)?;
        if constant_time_eq_hex(&actual, trimmed) {
            Ok(actual)
        } else {
            Err(InstallerError::HashMismatch {
                expected: trimmed.to_ascii_lowercase(),
                actual,
            })
        }
    }

    /// Verifies raw installer bytes in memory against `expected_sha256`.
    ///
    /// # Errors
    ///
    /// Returns [`InstallerError::MissingExpectedHash`],
    /// [`InstallerError::InvalidExpectedHash`], or [`InstallerError::HashMismatch`].
    pub fn verify_installer_bytes(&self, bytes: &[u8]) -> Result<String, InstallerError> {
        let expected = self
            .config
            .expected_sha256
            .as_deref()
            .ok_or(InstallerError::MissingExpectedHash)?;
        verify_sha256(bytes, expected)
    }

    /// Scans the configured TinyTeX `install_root` for TeX distribution binaries
    /// (`pdflatex`, `lualatex`, `xelatex`, `tlmgr`, `chktex`).
    #[must_use]
    pub fn detect_binaries(&self) -> InstalledToolchain {
        let root = &self.config.install_root;
        let search_dirs = candidate_bin_dirs(root);

        InstalledToolchain {
            install_root: root.clone(),
            pdflatex: find_binary_in_dirs(&search_dirs, DistributionBinary::PdfLatex),
            lualatex: find_binary_in_dirs(&search_dirs, DistributionBinary::LuaLatex),
            xelatex: find_binary_in_dirs(&search_dirs, DistributionBinary::XeLatex),
            tlmgr: find_binary_in_dirs(&search_dirs, DistributionBinary::Tlmgr),
            chktex: find_binary_in_dirs(&search_dirs, DistributionBinary::ChkTex),
        }
    }
}

fn candidate_bin_dirs(root: &Path) -> Vec<PathBuf> {
    let mut dirs = Vec::with_capacity(7);
    for rel in [
        "bin/windows",
        "bin/win32",
        "bin/x86_64-linux",
        "bin/aarch64-linux",
        "bin/universal-darwin",
        "bin",
    ] {
        dirs.push(root.join(rel));
    }
    dirs.push(root.to_path_buf());
    dirs
}

fn find_binary_in_dirs(dirs: &[PathBuf], bin: DistributionBinary) -> Option<PathBuf> {
    let base = bin.executable_name();
    let suffixes: &[&str] = match bin {
        DistributionBinary::Tlmgr => &["", ".bat", ".exe", ".cmd"],
        _ => &["", ".exe"],
    };

    for dir in dirs {
        for suffix in suffixes {
            let candidate = dir.join(format!("{base}{suffix}"));
            if candidate.is_file() {
                return Some(candidate);
            }
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn unique_temp_dir(label: &str) -> PathBuf {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map_or(0, |d| d.as_nanos());
        let dir = std::env::temp_dir().join(format!(
            "texsync_pkg_installer_{label}_{}_{nanos}",
            std::process::id()
        ));
        let _ = fs::create_dir_all(&dir);
        dir
    }

    #[test]
    fn sha256_matches_official_nist_fips_180_4_vectors() {
        // NIST empty message vector
        assert_eq!(
            sha256_hex(b""),
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
        );
        // NIST single-block "abc" vector
        assert_eq!(
            sha256_hex(b"abc"),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );
        // NIST two-block 448-bit message vector
        assert_eq!(
            sha256_hex(b"abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq"),
            "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1"
        );
        // NIST 896-bit message vector
        assert_eq!(
            sha256_hex(
                b"abcdefghbcdefghicdefghijdefghijkefghijklfghijklmghijklmnhijklmnoijklmnopjklmnopqklmnopqrlmnopqrsmnopqrstnopqrstu"
            ),
            "cf5b16a778af8380036ce59e7b0492370b249b11e8f07a51afac45037afee9d1"
        );
        // NIST 1,000,000 repetitions of 'a' via streaming chunks
        let mut hasher = Sha256Hasher::new();
        let chunk = [b'a'; 1000];
        for _ in 0..1000 {
            hasher.update(&chunk);
        }
        assert_eq!(
            hasher.finalize_hex(),
            "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0"
        );
    }

    #[test]
    fn verify_sha256_accepts_uppercase_and_rejects_mismatch() {
        let expected_upper = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
        let verified = verify_sha256(b"abc", expected_upper).expect("valid hash must pass");
        assert_eq!(
            verified,
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );

        let err = verify_sha256(b"abd", expected_upper).expect_err("tampered payload must fail");
        assert!(matches!(err, InstallerError::HashMismatch { .. }));

        let bad_len = verify_sha256(b"abc", "deadbeef").expect_err("short hash must fail");
        assert!(matches!(bad_len, InstallerError::InvalidExpectedHash(_)));
    }

    #[test]
    fn provenance_checks_enforce_https_and_allowlisted_hosts() {
        let installer = TinyTexInstaller::new(TinyTexConfig::new("/tmp/tinytex"));

        let canonical = installer
            .canonical_download_url()
            .expect("canonical GitHub release URL must be valid");
        assert!(canonical.ends_with(DEFAULT_TINYTEX_INSTALLER_FILENAME));

        assert_eq!(
            installer
                .verify_download_url(
                    "https://objects.githubusercontent.com/tinytex/TinyTeX-1-windows-v2026.11.exe"
                )
                .expect("allowlisted host must pass"),
            "objects.githubusercontent.com"
        );

        // Plain HTTP rejected
        assert!(matches!(
            installer.verify_download_url("http://github.com/rstudio/tinytex-releases"),
            Err(InstallerError::InsecureOrMalformedUrl(_))
        ));

        // Userinfo spoofing rejected
        assert!(matches!(
            installer.verify_download_url("https://github.com@evil.example/payload.exe"),
            Err(InstallerError::InsecureOrMalformedUrl(_))
        ));

        // Path traversal rejected
        assert!(matches!(
            installer.verify_download_url("https://github.com/rstudio/../evil/payload.exe"),
            Err(InstallerError::InsecureOrMalformedUrl(_))
        ));

        // Unlisted host rejected
        assert!(matches!(
            installer.verify_download_url("https://untrusted.example.com/TinyTeX.exe"),
            Err(InstallerError::DisallowedHost { .. })
        ));
    }

    #[test]
    fn detect_binaries_finds_all_five_tinytex_executables() {
        let root = unique_temp_dir("bins");
        let win_bin = root.join("bin").join("windows");
        fs::create_dir_all(&win_bin).expect("create bin/windows");

        for name in [
            "pdflatex.exe",
            "lualatex.exe",
            "xelatex.exe",
            "tlmgr.bat",
            "chktex.exe",
        ] {
            fs::write(win_bin.join(name), b"stub").expect("write stub binary");
        }

        let installer = TinyTexInstaller::new(TinyTexConfig::new(&root));
        let found = installer.detect_binaries();
        assert!(found.is_ready());
        assert!(found.missing_binaries().is_empty());
        assert_eq!(found.pdflatex, Some(win_bin.join("pdflatex.exe")));
        assert_eq!(found.lualatex, Some(win_bin.join("lualatex.exe")));
        assert_eq!(found.xelatex, Some(win_bin.join("xelatex.exe")));
        assert_eq!(found.tlmgr, Some(win_bin.join("tlmgr.bat")));
        assert_eq!(found.chktex, Some(win_bin.join("chktex.exe")));

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn verify_installer_file_streams_and_validates_digest() {
        let root = unique_temp_dir("file_hash");
        let file_path = root.join(DEFAULT_TINYTEX_INSTALLER_FILENAME);
        fs::write(&file_path, b"abc").expect("write mock installer");

        let config = TinyTexConfig::new(&root)
            .with_expected_sha256("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
        let installer = TinyTexInstaller::new(config);
        let digest = installer
            .verify_installer_file(&file_path)
            .expect("matching file digest should verify");
        assert_eq!(
            digest,
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );

        let _ = fs::remove_dir_all(&root);
    }
}
