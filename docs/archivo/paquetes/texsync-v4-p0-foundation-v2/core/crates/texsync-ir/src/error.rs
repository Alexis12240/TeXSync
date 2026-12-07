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

//! Unified error model (`CoreError`) for TeXSync v4 core crates.

use std::fmt;
use std::io;
use std::path::Path;

use crate::automerge_bridge::BridgeError;

/// Unified error type returned across `texsync-ir` and downstream TeXSync v4 crates.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CoreError {
    /// A configured resource budget or ceiling was exceeded.
    LimitExceeded {
        /// Human-readable resource identifier (e.g., `"input_bytes"`, `"sessions"`).
        resource: String,
        /// Observed size or count.
        actual: u64,
        /// Maximum permitted value.
        limit: u64,
    },
    /// A relative filesystem path attempted directory traversal or used forbidden syntax.
    PathTraversal {
        /// Original rejected path string.
        path: String,
        /// Explanation of why the path was rejected.
        reason: String,
    },
    /// A ZIP archive entry attempted Zip Slip or violated strict POSIX entry naming.
    ZipSlip {
        /// Original rejected ZIP entry name.
        entry: String,
        /// Explanation of why the entry was rejected.
        reason: String,
    },
    /// A ZIP archive exceeded entry count, uncompressed byte budget, or compression ratio.
    ZipBomb {
        /// Explanation of which anti-ZIP-bomb invariant failed.
        reason: String,
        /// Total compressed bytes accounted so far.
        compressed: u64,
        /// Total uncompressed bytes accounted so far.
        uncompressed: u64,
        /// Total ZIP entries accounted so far.
        entries: usize,
    },
    /// A recursive parser or traversal hit its configured maximum nesting depth.
    RecursionLimit {
        /// Parser or subsystem context (e.g., `"xml"`, `"math"`).
        context: String,
        /// Configured maximum nesting depth.
        max_depth: usize,
    },
    /// A caller-supplied value failed validation or sanitization.
    InvalidInput {
        /// Name of the invalid field or parameter.
        field: String,
        /// Explanation of the validation failure.
        reason: String,
    },
    /// An underlying filesystem or I/O operation failed.
    Io {
        /// High-level operation being performed (e.g., `"atomic_write"`).
        operation: String,
        /// Optional path associated with the failure.
        path: Option<String>,
        /// Underlying error message.
        message: String,
        /// Classified `std::io::ErrorKind`.
        kind: io::ErrorKind,
    },
    /// An operation was aborted via a cooperative [`crate::security::CancelToken`].
    Cancelled {
        /// Operation name that observed cancellation.
        operation: String,
    },
    /// An operation exceeded its configured wall-clock timeout.
    Timeout {
        /// Operation name that timed out.
        operation: String,
        /// Timeout ceiling in seconds.
        timeout_secs: u64,
    },
    /// A required platform capability or external subsystem is unavailable.
    Unavailable {
        /// Name of the unavailable component.
        component: String,
        /// Explanation of why it is unavailable.
        reason: String,
    },
    /// An optimistic-concurrency precondition failed because the file changed on disk.
    RevisionConflict {
        /// Logical revision expected by the caller.
        expected_revision: u64,
        /// Actual deterministic content hash observed on disk (empty if missing).
        actual_hash: String,
    },
    /// A symbolic link, NTFS junction, or Windows reparse point was rejected.
    SymlinkOrReparseRejected(String),
    /// A user-selected path failed authorization or canonicalization checks.
    UnauthorizedPath(String),
    /// A target file is currently locked by another process (e.g., Windows sharing violation).
    FileLocked(String),
    /// An unexpected internal invariant violation.
    Internal {
        /// Diagnostic message describing the invariant violation.
        message: String,
    },
}

impl CoreError {
    /// Builds a [`CoreError::LimitExceeded`] error.
    #[must_use]
    pub fn limit_exceeded(resource: impl Into<String>, actual: u64, limit: u64) -> Self {
        Self::LimitExceeded {
            resource: resource.into(),
            actual,
            limit,
        }
    }

    /// Builds a [`CoreError::PathTraversal`] error.
    #[must_use]
    pub fn path_traversal(path: impl Into<String>, reason: impl Into<String>) -> Self {
        Self::PathTraversal {
            path: path.into(),
            reason: reason.into(),
        }
    }

    /// Builds a [`CoreError::ZipSlip`] error.
    #[must_use]
    pub fn zip_slip(entry: impl Into<String>, reason: impl Into<String>) -> Self {
        Self::ZipSlip {
            entry: entry.into(),
            reason: reason.into(),
        }
    }

    /// Builds a [`CoreError::ZipBomb`] error.
    #[must_use]
    pub fn zip_bomb(
        reason: impl Into<String>,
        compressed: u64,
        uncompressed: u64,
        entries: usize,
    ) -> Self {
        Self::ZipBomb {
            reason: reason.into(),
            compressed,
            uncompressed,
            entries,
        }
    }

    /// Builds a [`CoreError::RecursionLimit`] error.
    #[must_use]
    pub fn recursion_limit(context: impl Into<String>, max_depth: usize) -> Self {
        Self::RecursionLimit {
            context: context.into(),
            max_depth,
        }
    }

    /// Builds a [`CoreError::InvalidInput`] error.
    #[must_use]
    pub fn invalid_input(field: impl Into<String>, reason: impl Into<String>) -> Self {
        Self::InvalidInput {
            field: field.into(),
            reason: reason.into(),
        }
    }

    /// Builds a [`CoreError::Io`] error from an `std::io::Error`, operation name, and optional path.
    #[must_use]
    pub fn io(operation: impl Into<String>, path: Option<&Path>, err: &io::Error) -> Self {
        Self::Io {
            operation: operation.into(),
            path: path.map(|p| p.display().to_string()),
            message: err.to_string(),
            kind: err.kind(),
        }
    }

    /// Builds a [`CoreError::Cancelled`] error.
    #[must_use]
    pub fn cancelled(operation: impl Into<String>) -> Self {
        Self::Cancelled {
            operation: operation.into(),
        }
    }

    /// Builds a [`CoreError::Timeout`] error.
    #[must_use]
    pub fn timeout(operation: impl Into<String>, timeout_secs: u64) -> Self {
        Self::Timeout {
            operation: operation.into(),
            timeout_secs,
        }
    }

    /// Builds a [`CoreError::Unavailable`] error.
    #[must_use]
    pub fn unavailable(component: impl Into<String>, reason: impl Into<String>) -> Self {
        Self::Unavailable {
            component: component.into(),
            reason: reason.into(),
        }
    }

    /// Builds a [`CoreError::RevisionConflict`] error.
    #[must_use]
    pub fn revision_conflict(expected_revision: u64, actual_hash: impl Into<String>) -> Self {
        Self::RevisionConflict {
            expected_revision,
            actual_hash: actual_hash.into(),
        }
    }

    /// Builds a [`CoreError::SymlinkOrReparseRejected`] error.
    #[must_use]
    pub fn symlink_or_reparse_rejected(path: impl Into<String>) -> Self {
        Self::SymlinkOrReparseRejected(path.into())
    }

    /// Builds a [`CoreError::UnauthorizedPath`] error.
    #[must_use]
    pub fn unauthorized_path(path: impl Into<String>) -> Self {
        Self::UnauthorizedPath(path.into())
    }

    /// Builds a [`CoreError::FileLocked`] error.
    #[must_use]
    pub fn file_locked(path: impl Into<String>) -> Self {
        Self::FileLocked(path.into())
    }

    /// Builds a [`CoreError::Internal`] error.
    #[must_use]
    pub fn internal(message: impl Into<String>) -> Self {
        Self::Internal {
            message: message.into(),
        }
    }
}

impl fmt::Display for CoreError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::LimitExceeded {
                resource,
                actual,
                limit,
            } => write!(
                f,
                "resource limit exceeded for `{resource}`: actual {actual} > limit {limit}"
            ),
            Self::PathTraversal { path, reason } => {
                write!(f, "path traversal rejected for `{path}`: {reason}")
            }
            Self::ZipSlip { entry, reason } => {
                write!(f, "zip slip rejected for entry `{entry}`: {reason}")
            }
            Self::ZipBomb {
                reason,
                compressed,
                uncompressed,
                entries,
            } => write!(
                f,
                "zip bomb rejected ({reason}; entries={entries}, compressed={compressed}, uncompressed={uncompressed})"
            ),
            Self::RecursionLimit { context, max_depth } => {
                write!(
                    f,
                    "recursion limit exceeded in `{context}` (max depth: {max_depth})"
                )
            }
            Self::InvalidInput { field, reason } => {
                write!(f, "invalid input for `{field}`: {reason}")
            }
            Self::Io {
                operation,
                path,
                message,
                ..
            } => match path {
                Some(p) => write!(f, "I/O error during `{operation}` on `{p}`: {message}"),
                None => write!(f, "I/O error during `{operation}`: {message}"),
            },
            Self::Cancelled { operation } => write!(f, "operation cancelled: {operation}"),
            Self::Timeout {
                operation,
                timeout_secs,
            } => write!(
                f,
                "operation `{operation}` timed out after {timeout_secs}s"
            ),
            Self::Unavailable { component, reason } => {
                write!(f, "component `{component}` unavailable: {reason}")
            }
            Self::RevisionConflict {
                expected_revision,
                actual_hash,
            } => write!(
                f,
                "revision conflict: expected revision {expected_revision}, observed disk hash `{actual_hash}`"
            ),
            Self::SymlinkOrReparseRejected(path) => {
                write!(f, "symlink, junction, or reparse point rejected: `{path}`")
            }
            Self::UnauthorizedPath(path) => {
                write!(f, "unauthorized path rejected: `{path}`")
            }
            Self::FileLocked(path) => {
                write!(f, "file is locked by another process: `{path}`")
            }
            Self::Internal { message } => write!(f, "internal error: {message}"),
        }
    }
}

impl std::error::Error for CoreError {}

impl From<io::Error> for CoreError {
    fn from(err: io::Error) -> Self {
        Self::io("io", None, &err)
    }
}

impl From<BridgeError> for CoreError {
    fn from(err: BridgeError) -> Self {
        Self::invalid_input("automerge_bridge", err.to_string())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn core_error_variants_format_cleanly() {
        let cases = [
            CoreError::limit_exceeded("input_bytes", 20, 16),
            CoreError::path_traversal("../secret", "parent directory segment"),
            CoreError::zip_slip("../evil.xml", "parent traversal"),
            CoreError::zip_bomb("ratio exceeded", 10, 10_000, 1),
            CoreError::recursion_limit("xml", 128),
            CoreError::invalid_input("cite_key", "illegal character"),
            CoreError::io(
                "read",
                Some(Path::new("doc.tex")),
                &io::Error::new(io::ErrorKind::NotFound, "missing"),
            ),
            CoreError::cancelled("compile"),
            CoreError::timeout("xelatex", 60),
            CoreError::unavailable("com_bridge", "Windows only"),
            CoreError::revision_conflict(3, "deadbeef01234567"),
            CoreError::symlink_or_reparse_rejected("/tmp/evil_link.tex"),
            CoreError::unauthorized_path("relative/not_allowed.tex"),
            CoreError::file_locked("C:\\Users\\Usuario\\paper.tex"),
            CoreError::internal("unexpected state"),
        ];

        for err in cases {
            let rendered = err.to_string();
            assert!(!rendered.is_empty());
        }
    }
}
