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

//! Centralized resource ceilings (`ResourceLimits`) and recursion protection (`DepthGuard`).

use crate::error::CoreError;

/// Maximum permitted raw document input size: 16 MiB.
pub const MAX_INPUT_BYTES: usize = 16 * 1024 * 1024;

/// Maximum permitted XML part size: 16 MiB.
pub const MAX_XML_BYTES: usize = 16 * 1024 * 1024;

/// Maximum permitted XML element nesting depth.
pub const MAX_XML_DEPTH: usize = 128;

/// Maximum permitted math AST / OMML nesting depth.
pub const MAX_MATH_DEPTH: usize = 64;

/// Maximum permitted number of entries in a ZIP / OOXML archive.
pub const MAX_ZIP_ENTRIES: usize = 4_096;

/// Maximum permitted total uncompressed size of a ZIP / OOXML archive: 128 MiB.
pub const MAX_ZIP_UNCOMPRESSED_BYTES: u64 = 128 * 1024 * 1024;

/// Maximum permitted uncompressed-to-compressed ratio before rejecting as a ZIP bomb.
pub const MAX_ZIP_COMPRESSION_RATIO: u64 = 100;

/// Maximum permitted `.bib` file size: 10 MiB.
pub const MAX_BIB_BYTES: usize = 10 * 1024 * 1024;

/// Maximum permitted single BibTeX field value size: 64 KiB.
pub const MAX_BIB_VALUE_BYTES: usize = 65_536;

/// Maximum permitted concurrent live synchronization sessions.
pub const MAX_SESSIONS: usize = 32;

/// Maximum permitted LaTeX compilation timeout in seconds.
pub const MAX_COMPILE_TIMEOUT_SECS: u64 = 60;

/// Hard resource limits enforced across parsers, archive readers, and process runners.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct ResourceLimits {
    /// Maximum raw input document size in bytes.
    pub max_input_bytes: usize,
    /// Maximum XML payload size in bytes.
    pub max_xml_bytes: usize,
    /// Maximum XML tree nesting depth.
    pub max_xml_depth: usize,
    /// Maximum math expression nesting depth.
    pub max_math_depth: usize,
    /// Maximum number of entries in a ZIP archive.
    pub max_zip_entries: usize,
    /// Maximum total uncompressed bytes across all entries in a ZIP archive.
    pub max_zip_uncompressed_bytes: u64,
    /// Maximum uncompressed/compressed ratio for ZIP bomb protection.
    pub max_zip_compression_ratio: u64,
    /// Maximum `.bib` bibliography file size in bytes.
    pub max_bib_bytes: usize,
    /// Maximum individual BibTeX field value size in bytes.
    pub max_bib_value_bytes: usize,
    /// Maximum concurrent active sessions.
    pub max_sessions: usize,
    /// Maximum LaTeX compiler wall-clock timeout in seconds.
    pub max_compile_timeout_secs: u64,
}

impl Default for ResourceLimits {
    fn default() -> Self {
        Self::new()
    }
}

impl ResourceLimits {
    /// Returns the default production [`ResourceLimits`] populated from the module constants.
    #[must_use]
    pub const fn new() -> Self {
        Self {
            max_input_bytes: MAX_INPUT_BYTES,
            max_xml_bytes: MAX_XML_BYTES,
            max_xml_depth: MAX_XML_DEPTH,
            max_math_depth: MAX_MATH_DEPTH,
            max_zip_entries: MAX_ZIP_ENTRIES,
            max_zip_uncompressed_bytes: MAX_ZIP_UNCOMPRESSED_BYTES,
            max_zip_compression_ratio: MAX_ZIP_COMPRESSION_RATIO,
            max_bib_bytes: MAX_BIB_BYTES,
            max_bib_value_bytes: MAX_BIB_VALUE_BYTES,
            max_sessions: MAX_SESSIONS,
            max_compile_timeout_secs: MAX_COMPILE_TIMEOUT_SECS,
        }
    }

    /// Validates that a raw input buffer does not exceed `max_input_bytes`.
    ///
    /// # Errors
    /// Returns [`CoreError::LimitExceeded`] if `len > self.max_input_bytes`.
    pub fn validate_input_bytes(&self, len: usize) -> Result<(), CoreError> {
        check_usize_limit("input_bytes", len, self.max_input_bytes)
    }

    /// Validates that an XML payload does not exceed `max_xml_bytes`.
    ///
    /// # Errors
    /// Returns [`CoreError::LimitExceeded`] if `len > self.max_xml_bytes`.
    pub fn validate_xml_bytes(&self, len: usize) -> Result<(), CoreError> {
        check_usize_limit("xml_bytes", len, self.max_xml_bytes)
    }

    /// Validates that an XML nesting depth does not exceed `max_xml_depth`.
    ///
    /// # Errors
    /// Returns [`CoreError::RecursionLimit`] if `depth > self.max_xml_depth`.
    pub fn validate_xml_depth(&self, depth: usize) -> Result<(), CoreError> {
        if depth > self.max_xml_depth {
            return Err(CoreError::recursion_limit("xml", self.max_xml_depth));
        }
        Ok(())
    }

    /// Validates that a math nesting depth does not exceed `max_math_depth`.
    ///
    /// # Errors
    /// Returns [`CoreError::RecursionLimit`] if `depth > self.max_math_depth`.
    pub fn validate_math_depth(&self, depth: usize) -> Result<(), CoreError> {
        if depth > self.max_math_depth {
            return Err(CoreError::recursion_limit("math", self.max_math_depth));
        }
        Ok(())
    }

    /// Validates that a ZIP entry count does not exceed `max_zip_entries`.
    ///
    /// # Errors
    /// Returns [`CoreError::LimitExceeded`] if `count > self.max_zip_entries`.
    pub fn validate_zip_entries(&self, count: usize) -> Result<(), CoreError> {
        check_usize_limit("zip_entries", count, self.max_zip_entries)
    }

    /// Validates that a ZIP uncompressed byte total does not exceed `max_zip_uncompressed_bytes`.
    ///
    /// # Errors
    /// Returns [`CoreError::LimitExceeded`] if `bytes > self.max_zip_uncompressed_bytes`.
    pub fn validate_zip_uncompressed_bytes(&self, bytes: u64) -> Result<(), CoreError> {
        check_u64_limit(
            "zip_uncompressed_bytes",
            bytes,
            self.max_zip_uncompressed_bytes,
        )
    }

    /// Validates that a `.bib` payload does not exceed `max_bib_bytes`.
    ///
    /// # Errors
    /// Returns [`CoreError::LimitExceeded`] if `len > self.max_bib_bytes`.
    pub fn validate_bib_bytes(&self, len: usize) -> Result<(), CoreError> {
        check_usize_limit("bib_bytes", len, self.max_bib_bytes)
    }

    /// Validates that a single BibTeX field value does not exceed `max_bib_value_bytes`.
    ///
    /// # Errors
    /// Returns [`CoreError::LimitExceeded`] if `len > self.max_bib_value_bytes`.
    pub fn validate_bib_value_bytes(&self, len: usize) -> Result<(), CoreError> {
        check_usize_limit("bib_value_bytes", len, self.max_bib_value_bytes)
    }

    /// Validates that the active session count does not exceed `max_sessions`.
    ///
    /// # Errors
    /// Returns [`CoreError::LimitExceeded`] if `active > self.max_sessions`.
    pub fn validate_sessions(&self, active: usize) -> Result<(), CoreError> {
        check_usize_limit("sessions", active, self.max_sessions)
    }

    /// Validates that a compilation timeout is within `1..=max_compile_timeout_secs`.
    ///
    /// # Errors
    /// Returns [`CoreError::InvalidInput`] if `secs == 0`, or [`CoreError::LimitExceeded`]
    /// if `secs > self.max_compile_timeout_secs`.
    pub fn validate_compile_timeout_secs(&self, secs: u64) -> Result<(), CoreError> {
        if secs == 0 {
            return Err(CoreError::invalid_input(
                "compile_timeout_secs",
                "timeout must be greater than zero",
            ));
        }
        check_u64_limit("compile_timeout_secs", secs, self.max_compile_timeout_secs)
    }

    /// Creates a [`DepthGuard`] bounded by `self.max_xml_depth`.
    #[must_use]
    pub fn xml_depth_guard(&self) -> DepthGuard {
        DepthGuard::new("xml", self.max_xml_depth)
    }

    /// Creates a [`DepthGuard`] bounded by `self.max_math_depth`.
    #[must_use]
    pub fn math_depth_guard(&self) -> DepthGuard {
        DepthGuard::new("math", self.max_math_depth)
    }
}

fn check_usize_limit(resource: &str, actual: usize, limit: usize) -> Result<(), CoreError> {
    if actual > limit {
        return Err(CoreError::limit_exceeded(
            resource,
            u64::try_from(actual).unwrap_or(u64::MAX),
            u64::try_from(limit).unwrap_or(u64::MAX),
        ));
    }
    Ok(())
}

fn check_u64_limit(resource: &str, actual: u64, limit: u64) -> Result<(), CoreError> {
    if actual > limit {
        return Err(CoreError::limit_exceeded(resource, actual, limit));
    }
    Ok(())
}

/// Recursion-depth tracker for XML, LaTeX, and math parsers.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct DepthGuard {
    context: String,
    current: usize,
    max_depth: usize,
}

impl DepthGuard {
    /// Creates a new [`DepthGuard`] starting at depth `0` with ceiling `max_depth`.
    #[must_use]
    pub fn new(context: impl Into<String>, max_depth: usize) -> Self {
        Self {
            context: context.into(),
            current: 0,
            max_depth,
        }
    }

    /// Returns the parser context label.
    #[must_use]
    pub fn context(&self) -> &str {
        &self.context
    }

    /// Returns the current nesting depth.
    #[must_use]
    pub const fn current(&self) -> usize {
        self.current
    }

    /// Returns the configured maximum nesting depth.
    #[must_use]
    pub const fn max_depth(&self) -> usize {
        self.max_depth
    }

    /// Returns how many additional nesting levels remain before hitting the limit.
    #[must_use]
    pub const fn remaining(&self) -> usize {
        self.max_depth.saturating_sub(self.current)
    }

    /// Enters one nested level, returning the new depth.
    ///
    /// # Errors
    /// Returns [`CoreError::RecursionLimit`] if entering would exceed `max_depth`.
    pub fn enter(&mut self) -> Result<usize, CoreError> {
        let next = self
            .current
            .checked_add(1)
            .ok_or_else(|| CoreError::recursion_limit(self.context.clone(), self.max_depth))?;
        if next > self.max_depth {
            return Err(CoreError::recursion_limit(
                self.context.clone(),
                self.max_depth,
            ));
        }
        self.current = next;
        Ok(self.current)
    }

    /// Leaves one nested level, saturating at `0`.
    pub fn leave(&mut self) {
        self.current = self.current.saturating_sub(1);
    }

    /// Returns a cloned guard stepped one level deeper for functional/immutable recursion.
    ///
    /// # Errors
    /// Returns [`CoreError::RecursionLimit`] if descending would exceed `max_depth`.
    pub fn descend(&self) -> Result<Self, CoreError> {
        let mut next = self.clone();
        let _ = next.enter()?;
        Ok(next)
    }

    /// Runs `f` inside an automatically balanced depth frame, guaranteeing `leave()` on exit.
    ///
    /// # Errors
    /// Returns [`CoreError::RecursionLimit`] if the depth ceiling is already reached,
    /// or propagates any error returned by `f`.
    pub fn with_frame<T, F>(&mut self, f: F) -> Result<T, CoreError>
    where
        F: FnOnce(&mut Self) -> Result<T, CoreError>,
    {
        let _ = self.enter()?;
        let result = f(self);
        self.leave();
        result
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn default_limits_match_p0_constants() {
        let limits = ResourceLimits::default();
        assert_eq!(limits.max_input_bytes, 16 * 1024 * 1024);
        assert_eq!(limits.max_xml_bytes, 16 * 1024 * 1024);
        assert_eq!(limits.max_xml_depth, 128);
        assert_eq!(limits.max_math_depth, 64);
        assert_eq!(limits.max_zip_entries, 4_096);
        assert_eq!(limits.max_zip_uncompressed_bytes, 128 * 1024 * 1024);
        assert_eq!(limits.max_zip_compression_ratio, 100);
        assert_eq!(limits.max_bib_bytes, 10 * 1024 * 1024);
        assert_eq!(limits.max_bib_value_bytes, 65_536);
        assert_eq!(limits.max_sessions, 32);
        assert_eq!(limits.max_compile_timeout_secs, 60);
    }

    #[test]
    fn validators_reject_over_budget_values() {
        let limits = ResourceLimits::default();

        assert!(limits.validate_input_bytes(MAX_INPUT_BYTES).is_ok());
        assert!(matches!(
            limits.validate_input_bytes(MAX_INPUT_BYTES + 1),
            Err(CoreError::LimitExceeded { .. })
        ));

        assert!(limits.validate_xml_bytes(MAX_XML_BYTES).is_ok());
        assert!(matches!(
            limits.validate_xml_bytes(MAX_XML_BYTES + 1),
            Err(CoreError::LimitExceeded { .. })
        ));

        assert!(limits.validate_xml_depth(MAX_XML_DEPTH).is_ok());
        assert!(matches!(
            limits.validate_xml_depth(MAX_XML_DEPTH + 1),
            Err(CoreError::RecursionLimit { max_depth: 128, .. })
        ));

        assert!(limits.validate_math_depth(MAX_MATH_DEPTH).is_ok());
        assert!(matches!(
            limits.validate_math_depth(MAX_MATH_DEPTH + 1),
            Err(CoreError::RecursionLimit { max_depth: 64, .. })
        ));

        assert!(limits.validate_zip_entries(MAX_ZIP_ENTRIES).is_ok());
        assert!(matches!(
            limits.validate_zip_entries(MAX_ZIP_ENTRIES + 1),
            Err(CoreError::LimitExceeded { .. })
        ));

        assert!(limits
            .validate_zip_uncompressed_bytes(MAX_ZIP_UNCOMPRESSED_BYTES)
            .is_ok());
        assert!(matches!(
            limits.validate_zip_uncompressed_bytes(MAX_ZIP_UNCOMPRESSED_BYTES + 1),
            Err(CoreError::LimitExceeded { .. })
        ));

        assert!(limits.validate_bib_bytes(MAX_BIB_BYTES).is_ok());
        assert!(matches!(
            limits.validate_bib_bytes(MAX_BIB_BYTES + 1),
            Err(CoreError::LimitExceeded { .. })
        ));

        assert!(limits.validate_bib_value_bytes(MAX_BIB_VALUE_BYTES).is_ok());
        assert!(matches!(
            limits.validate_bib_value_bytes(MAX_BIB_VALUE_BYTES + 1),
            Err(CoreError::LimitExceeded { .. })
        ));

        assert!(limits.validate_sessions(MAX_SESSIONS).is_ok());
        assert!(matches!(
            limits.validate_sessions(MAX_SESSIONS + 1),
            Err(CoreError::LimitExceeded { .. })
        ));

        assert!(matches!(
            limits.validate_compile_timeout_secs(0),
            Err(CoreError::InvalidInput { .. })
        ));
        assert!(limits
            .validate_compile_timeout_secs(MAX_COMPILE_TIMEOUT_SECS)
            .is_ok());
        assert!(matches!(
            limits.validate_compile_timeout_secs(MAX_COMPILE_TIMEOUT_SECS + 1),
            Err(CoreError::LimitExceeded { .. })
        ));
    }

    #[test]
    fn depth_guard_blocks_overflow_and_restores_on_error() {
        let mut guard = DepthGuard::new("math", 3);
        assert_eq!(guard.current(), 0);
        assert_eq!(guard.remaining(), 3);

        assert_eq!(guard.enter(), Ok(1));
        assert_eq!(guard.enter(), Ok(2));
        assert_eq!(guard.enter(), Ok(3));
        assert_eq!(guard.remaining(), 0);
        assert_eq!(
            guard.enter(),
            Err(CoreError::recursion_limit("math", 3))
        );

        guard.leave();
        assert_eq!(guard.current(), 2);

        // `with_frame` must decrement depth even when the closure fails.
        let inner_err: Result<(), CoreError> =
            guard.with_frame(|g| {
                assert_eq!(g.current(), 3);
                Err(CoreError::invalid_input("expr", "bad token"))
            });
        assert!(matches!(inner_err, Err(CoreError::InvalidInput { .. })));
        assert_eq!(guard.current(), 2);

        // Functional `descend` enforces the same ceiling.
        let level3 = guard.descend().expect("level 3 should be allowed");
        assert_eq!(level3.current(), 3);
        assert_eq!(
            level3.descend(),
            Err(CoreError::recursion_limit("math", 3))
        );
    }

    #[test]
    fn depth_guard_zero_ceiling_immediately_rejects() {
        let mut guard = DepthGuard::new("xml", 0);
        assert_eq!(guard.enter(), Err(CoreError::recursion_limit("xml", 0)));
    }
}
