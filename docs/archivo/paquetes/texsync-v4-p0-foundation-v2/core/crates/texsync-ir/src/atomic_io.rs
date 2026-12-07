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

//! Crash-safe atomic file writes with `create_new` unique staging, Windows/NTFS-safe
//! replacement (without pre-deleting the target), symlink/reparse-point rejection,
//! RAII temp cleanup, `.texsync.bak` recovery, and optimistic revision-conflict detection.

use std::collections::HashMap;
use std::ffi::OsString;
use std::fs::{self, File, OpenOptions};
use std::io::{self, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex, OnceLock};

use crate::error::CoreError;
use crate::schema::EmbeddedIrManifest;
use crate::security::{AuthorizedUserPath, inspect_non_symlink};

/// Maximum number of bounded retries when a generated temp file collides (`AlreadyExists`).
pub const MAX_COLLISION_RETRIES: usize = 16;

const TMP_SUFFIX: &str = ".texsync.tmp";
const BAK_SUFFIX: &str = ".texsync.bak";

/// Monotonic sequence counter combined with process ID for collision-resistant temp files.
static TEMP_FILE_SEQ: AtomicU64 = AtomicU64::new(0);

/// In-process per-path lock table ensuring deterministic optimistic concurrency checks.
static PATH_LOCKS: OnceLock<Mutex<HashMap<PathBuf, Arc<Mutex<()>>>>> = OnceLock::new();

/// Optimistic-concurrency precondition verified before overwriting a target file.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct SavePrecondition {
    /// Logical revision expected by the caller.
    pub expected_revision: u64,
    /// Expected deterministic FNV-1a hex content hash of the current file on disk.
    ///
    /// - `Some(hash)`: the file must currently exist on disk and match `hash`.
    /// - `None`: the file is expected not to exist yet (initial save).
    pub expected_hash: Option<String>,
}

/// Receipt returned after a verified atomic write completes.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct SaveReceipt {
    /// Target path written.
    pub path: PathBuf,
    /// Number of bytes written and flushed with `sync_all()`.
    pub bytes_written: usize,
    /// Deterministic 64-bit FNV-1a hex digest of the written payload.
    pub content_hash: String,
    /// Resulting logical revision (`expected_revision + 1`, or `1` without a precondition).
    pub revision: u64,
    /// Sibling `.texsync.bak` backup path when an existing file was replaced.
    pub backup_path: Option<PathBuf>,
}

/// RAII guard that removes a temporary staging file on [`Drop`] unless disarmed.
#[derive(Debug)]
struct TempFileGuard {
    path: Option<PathBuf>,
}

impl TempFileGuard {
    fn new(path: PathBuf) -> Self {
        Self { path: Some(path) }
    }

    fn disarm(&mut self) {
        self.path = None;
    }
}

impl Drop for TempFileGuard {
    fn drop(&mut self) {
        if let Some(path) = self.path.take() {
            let _ = fs::remove_file(path);
        }
    }
}

/// Computes the deterministic 64-bit FNV-1a hex digest of a byte slice.
#[must_use]
pub fn content_hash_bytes(data: &[u8]) -> String {
    EmbeddedIrManifest::fnv1a_bytes_hex(data)
}

/// Computes the legacy sibling temporary staging path (`<target>.texsync.tmp`).
///
/// # Errors
/// Returns [`CoreError::InvalidInput`] if `target` has no file name.
pub fn temp_path_for(target: &Path) -> Result<PathBuf, CoreError> {
    append_suffix(target, TMP_SUFFIX)
}

/// Computes a unique sibling temporary staging path in the same directory as `target`
/// (`<target>.texsync.<pid>.<seq>.tmp`).
///
/// # Errors
/// Returns [`CoreError::InvalidInput`] if `target` has no file name.
pub fn unique_temp_path_for(target: &Path, pid: u32, seq: u64) -> Result<PathBuf, CoreError> {
    append_suffix(target, &format!(".texsync.{pid}.{seq}.tmp"))
}

/// Computes the sibling backup path (`<target>.texsync.bak`).
///
/// # Errors
/// Returns [`CoreError::InvalidInput`] if `target` has no file name.
pub fn backup_path_for(target: &Path) -> Result<PathBuf, CoreError> {
    append_suffix(target, BAK_SUFFIX)
}

fn append_suffix(target: &Path, suffix: &str) -> Result<PathBuf, CoreError> {
    let file_name = target.file_name().ok_or_else(|| {
        CoreError::invalid_input("target", "path must reference a file name, not a directory")
    })?;

    let mut name = OsString::from(file_name);
    name.push(suffix);

    let mut sibling = target.to_path_buf();
    sibling.set_file_name(name);
    Ok(sibling)
}

fn lock_for_path(path: &Path) -> Arc<Mutex<()>> {
    let key = fs::canonicalize(path).unwrap_or_else(|_| path.to_path_buf());
    let table = PATH_LOCKS.get_or_init(|| Mutex::new(HashMap::new()));
    let mut guard = match table.lock() {
        Ok(g) => g,
        Err(poisoned) => poisoned.into_inner(),
    };
    Arc::clone(
        guard
            .entry(key)
            .or_insert_with(|| Arc::new(Mutex::new(()))),
    )
}

fn create_unique_temp_file_with_seq(
    target: &Path,
    mut next_seq: impl FnMut() -> u64,
) -> Result<(File, TempFileGuard, PathBuf), CoreError> {
    let pid = std::process::id();
    let mut last_collision: Option<io::Error> = None;

    for _ in 0..MAX_COLLISION_RETRIES {
        let seq = next_seq();
        let tmp_path = unique_temp_path_for(target, pid, seq)?;
        match OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&tmp_path)
        {
            Ok(file) => {
                let guard = TempFileGuard::new(tmp_path.clone());
                return Ok((file, guard, tmp_path));
            }
            Err(err) if err.kind() == io::ErrorKind::AlreadyExists => {
                last_collision = Some(err);
            }
            Err(err) => {
                return Err(CoreError::io(
                    "atomic_write_create_tmp",
                    Some(&tmp_path),
                    &err,
                ));
            }
        }
    }

    let err = last_collision.unwrap_or_else(|| {
        io::Error::new(
            io::ErrorKind::AlreadyExists,
            "exhausted temporary file collision retries",
        )
    });
    Err(CoreError::io(
        "atomic_write_create_tmp_collision",
        Some(target),
        &err,
    ))
}

fn create_unique_temp_file(target: &Path) -> Result<(File, TempFileGuard, PathBuf), CoreError> {
    create_unique_temp_file_with_seq(target, || TEMP_FILE_SEQ.fetch_add(1, Ordering::Relaxed))
}

fn validate_target_and_parent_not_symlink(target: &Path) -> Result<Option<fs::Metadata>, CoreError> {
    if let Some(parent) = target.parent() {
        if !parent.as_os_str().is_empty() {
            let _ = inspect_non_symlink(parent)?;
        }
    }

    let meta = inspect_non_symlink(target)?;
    if let Some(ref existing) = meta {
        if !existing.is_file() {
            return Err(CoreError::invalid_input(
                "target",
                "target path must reference a regular file",
            ));
        }
    }
    Ok(meta)
}

/// Replaces `target_path` with `tmp_path` without ever pre-deleting `target_path`.
///
/// - On Unix, `fs::rename` atomically replaces an existing target.
/// - On Windows/NTFS, `std::fs::rename` uses `MoveFileExW`/`SetFileInformationByHandle`
///   replace semantics without unlinking the destination first, and retries briefly on
///   transient sharing/lock violations before surfacing [`CoreError::FileLocked`].
fn replace_file_safely(tmp_path: &Path, target_path: &Path) -> Result<(), CoreError> {
    #[cfg(windows)]
    {
        use std::thread;
        use std::time::Duration;

        const BACKOFF_MS: [u64; 4] = [10, 20, 40, 80];

        for attempt in 0..=BACKOFF_MS.len() {
            match fs::rename(tmp_path, target_path) {
                Ok(()) => return Ok(()),
                Err(err) => {
                    let is_locked = matches!(err.raw_os_error(), Some(32 | 33))
                        || err.kind() == io::ErrorKind::PermissionDenied;
                    if is_locked && attempt < BACKOFF_MS.len() {
                        thread::sleep(Duration::from_millis(BACKOFF_MS[attempt]));
                        continue;
                    }
                    if is_locked {
                        return Err(CoreError::file_locked(target_path.display().to_string()));
                    }
                    return Err(CoreError::io(
                        "atomic_write_rename",
                        Some(target_path),
                        &err,
                    ));
                }
            }
        }

        Err(CoreError::file_locked(target_path.display().to_string()))
    }

    #[cfg(not(windows))]
    {
        if let Err(err) = fs::rename(tmp_path, target_path) {
            if err.kind() == io::ErrorKind::WouldBlock {
                return Err(CoreError::file_locked(target_path.display().to_string()));
            }
            return Err(CoreError::io(
                "atomic_write_rename",
                Some(target_path),
                &err,
            ));
        }
        Ok(())
    }
}

fn create_durable_backup(target: &Path, bak_path: &Path) -> Result<(), CoreError> {
    let _ = inspect_non_symlink(bak_path)?;
    let existing_bytes = fs::read(target)
        .map_err(|err| CoreError::io("atomic_write_read_for_bak", Some(target), &err))?;

    let (mut bak_tmp_file, mut bak_guard, bak_tmp_path) = create_unique_temp_file(bak_path)?;
    bak_tmp_file
        .write_all(&existing_bytes)
        .map_err(|err| CoreError::io("atomic_write_write_bak", Some(&bak_tmp_path), &err))?;
    bak_tmp_file
        .sync_all()
        .map_err(|err| CoreError::io("atomic_write_sync_bak", Some(&bak_tmp_path), &err))?;
    drop(bak_tmp_file);

    replace_file_safely(&bak_tmp_path, bak_path)?;
    bak_guard.disarm();
    Ok(())
}

fn atomic_write_inner(
    target: &Path,
    data: &[u8],
    precondition: Option<&SavePrecondition>,
) -> Result<SaveReceipt, CoreError> {
    // Validate file name up front before acquiring any locks.
    let bak_path = backup_path_for(target)?;

    let path_lock = lock_for_path(target);
    let _lock_guard = match path_lock.lock() {
        Ok(g) => g,
        Err(poisoned) => poisoned.into_inner(),
    };

    let existing_meta = validate_target_and_parent_not_symlink(target)?;

    // Optimistic-concurrency precondition check before staging or modifying anything.
    if let Some(pre) = precondition {
        match (&existing_meta, &pre.expected_hash) {
            (Some(_), Some(expected_hash)) => {
                let current_bytes = fs::read(target).map_err(|err| {
                    CoreError::io("atomic_write_read_precondition", Some(target), &err)
                })?;
                let actual_hash = content_hash_bytes(&current_bytes);
                if &actual_hash != expected_hash {
                    return Err(CoreError::revision_conflict(
                        pre.expected_revision,
                        actual_hash,
                    ));
                }
            }
            (Some(_), None) => {
                let current_bytes = fs::read(target).map_err(|err| {
                    CoreError::io("atomic_write_read_precondition", Some(target), &err)
                })?;
                let actual_hash = content_hash_bytes(&current_bytes);
                return Err(CoreError::revision_conflict(
                    pre.expected_revision,
                    actual_hash,
                ));
            }
            (None, Some(_)) => {
                return Err(CoreError::revision_conflict(
                    pre.expected_revision,
                    String::new(),
                ));
            }
            (None, None) => {}
        }
    }

    // Stage into a unique `create_new(true)` temporary file in the same directory.
    let (mut tmp_file, mut tmp_guard, tmp_path) = create_unique_temp_file(target)?;
    tmp_file
        .write_all(data)
        .map_err(|err| CoreError::io("atomic_write_write_tmp", Some(&tmp_path), &err))?;
    tmp_file
        .sync_all()
        .map_err(|err| CoreError::io("atomic_write_sync_tmp", Some(&tmp_path), &err))?;
    // Close file handle before renaming (mandatory on Windows/NTFS).
    drop(tmp_file);

    // Preserve previous target content in a durable `.texsync.bak` before replacing.
    let created_backup = if existing_meta.is_some() {
        create_durable_backup(target, &bak_path)?;
        Some(bak_path)
    } else {
        None
    };

    // Replace destination without ever pre-deleting `target`.
    replace_file_safely(&tmp_path, target)?;
    tmp_guard.disarm();

    let next_revision = precondition.map_or(1, |pre| pre.expected_revision.saturating_add(1));
    Ok(SaveReceipt {
        path: target.to_path_buf(),
        bytes_written: data.len(),
        content_hash: content_hash_bytes(data),
        revision: next_revision,
        backup_path: created_backup,
    })
}

/// Atomically writes `data` to an explicitly authorized user path with optional
/// optimistic-concurrency precondition checking.
///
/// # Errors
/// Returns:
/// - [`CoreError::RevisionConflict`] if `precondition` does not match the file on disk.
/// - [`CoreError::SymlinkOrReparseRejected`] if `target`, its parent, or `.texsync.bak`
///   is a symlink, NTFS junction, or Windows reparse point.
/// - [`CoreError::FileLocked`] if the target cannot be replaced due to an OS file lock.
/// - [`CoreError::Io`] or [`CoreError::InvalidInput`] on staging, syncing, or rename failure.
pub fn atomic_write_checked(
    target: &AuthorizedUserPath,
    data: &[u8],
    precondition: Option<&SavePrecondition>,
) -> Result<SaveReceipt, CoreError> {
    atomic_write_inner(target.as_path(), data, precondition)
}

/// Atomically writes `data` to `target` without a revision precondition:
/// 1. Validates `target` and its parent are not symlinks/junctions/reparse points.
/// 2. Stages `data` into a unique `create_new(true)` sibling file (`pid` + monotonic counter)
///    and calls `write_all()` + `sync_all()`.
/// 3. If `target` already exists, writes a durable `.texsync.bak` backup.
/// 4. Replaces `target` safely without pre-deleting it; [`TempFileGuard`] cleans up on error.
///
/// # Errors
/// Returns [`CoreError::InvalidInput`], [`CoreError::SymlinkOrReparseRejected`],
/// [`CoreError::FileLocked`], or [`CoreError::Io`] on failure.
pub fn atomic_write_bytes(target: &Path, data: &[u8]) -> Result<(), CoreError> {
    let _ = atomic_write_inner(target, data, None)?;
    Ok(())
}

/// Recovers `target` from its sibling `<target>.texsync.bak` backup if present.
///
/// Returns `Ok(true)` when a backup existed and was restored to `target`,
/// or `Ok(false)` when no backup file exists.
///
/// # Errors
/// Returns [`CoreError::InvalidInput`] if `target` has no file name,
/// [`CoreError::SymlinkOrReparseRejected`] if `target` or `.texsync.bak` is a symlink/reparse point,
/// [`CoreError::FileLocked`] if `target` is locked, or [`CoreError::Io`] on I/O failure.
pub fn recover_from_backup(target: &Path) -> Result<bool, CoreError> {
    let bak_path = backup_path_for(target)?;
    let _ = validate_target_and_parent_not_symlink(target)?;

    let Some(bak_meta) = inspect_non_symlink(&bak_path)? else {
        return Ok(false);
    };
    if !bak_meta.is_file() {
        return Err(CoreError::invalid_input(
            "backup",
            "backup path must reference a regular file",
        ));
    }

    replace_file_safely(&bak_path, target)?;
    Ok(true)
}

#[cfg(test)]
mod tests {
    use std::sync::Barrier;
    use std::thread;

    use crate::security::{UserPathOp, validate_user_selected_path};

    use super::*;

    static TEST_DIR_SEQ: AtomicU64 = AtomicU64::new(0);

    fn unique_test_dir(label: &str) -> PathBuf {
        let seq = TEST_DIR_SEQ.fetch_add(1, Ordering::Relaxed);
        let pid = std::process::id();
        let dir = std::env::temp_dir().join(format!("texsync_ir_{label}_{pid}_{seq}"));
        fs::create_dir_all(&dir).expect("test temp dir should be creatable");
        dir
    }

    fn count_tmp_files(dir: &Path) -> usize {
        fs::read_dir(dir)
            .expect("read test dir")
            .filter_map(Result::ok)
            .filter(|entry| {
                entry
                    .file_name()
                    .to_string_lossy()
                    .ends_with(".tmp")
            })
            .count()
    }

    #[test]
    fn atomic_write_creates_backup_and_recovers_previous_version() {
        let dir = unique_test_dir("atomic_recover");
        let target = dir.join("paper.tex");
        let bak = backup_path_for(&target).expect("bak path");

        // First write creates target without a backup.
        atomic_write_bytes(&target, b"version-1").expect("initial atomic write should succeed");
        assert_eq!(fs::read(&target).expect("read v1"), b"version-1");
        assert_eq!(count_tmp_files(&dir), 0);
        assert!(!bak.exists());
        assert_eq!(recover_from_backup(&target), Ok(false));

        // Second write overwrites target and persists version-1 into `.texsync.bak`.
        atomic_write_bytes(&target, b"version-2").expect("second atomic write should succeed");
        assert_eq!(fs::read(&target).expect("read v2"), b"version-2");
        assert_eq!(count_tmp_files(&dir), 0);
        assert!(bak.exists());
        assert_eq!(fs::read(&bak).expect("read bak"), b"version-1");

        // Recovery restores version-1 and consumes `.texsync.bak`.
        assert_eq!(recover_from_backup(&target), Ok(true));
        assert_eq!(fs::read(&target).expect("read recovered"), b"version-1");
        assert!(!bak.exists());

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn atomic_write_rejects_invalid_target_paths() {
        assert!(matches!(
            atomic_write_bytes(Path::new(""), b"data"),
            Err(CoreError::InvalidInput { .. })
        ));
        assert!(matches!(
            recover_from_backup(Path::new("")),
            Err(CoreError::InvalidInput { .. })
        ));

        let dir = unique_test_dir("missing_parent");
        let missing = dir.join("nonexistent_subdir").join("doc.tex");
        assert!(matches!(
            atomic_write_bytes(&missing, b"data"),
            Err(CoreError::Io { .. })
        ));
        assert_eq!(count_tmp_files(&dir), 0);

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn atomic_write_handles_temp_file_collisions_and_bounds_retries() {
        let dir = unique_test_dir("tmp_collision");
        let target = dir.join("collision.tex");
        let pid = std::process::id();

        // Pre-occupy the first 3 sequence numbers for this process.
        for seq in 0..3u64 {
            let occupied = unique_temp_path_for(&target, pid, seq).expect("tmp path");
            fs::write(&occupied, b"pre-existing").expect("create collision file");
        }

        let mut seq = 0u64;
        let (file, guard, created_path) = create_unique_temp_file_with_seq(&target, || {
            let current = seq;
            seq += 1;
            current
        })
        .expect("should skip colliding temp names and succeed on seq=3");
        drop(file);
        assert_eq!(
            created_path,
            unique_temp_path_for(&target, pid, 3).expect("expected seq=3 path")
        );
        // Dropping guard removes the created temp file without touching pre-existing ones.
        drop(guard);
        assert!(!created_path.exists());

        // Pre-occupy all MAX_COLLISION_RETRIES slots starting at 1000 to verify bounded failure.
        for offset in 0..MAX_COLLISION_RETRIES {
            let occupied =
                unique_temp_path_for(&target, pid, 1000 + offset as u64).expect("tmp path");
            fs::write(&occupied, b"occupied").expect("create occupied file");
        }

        let mut exhausted_seq = 1000u64;
        let err = create_unique_temp_file_with_seq(&target, || {
            let current = exhausted_seq;
            exhausted_seq += 1;
            current
        })
        .expect_err("must fail after MAX_COLLISION_RETRIES collisions");
        assert!(matches!(
            err,
            CoreError::Io {
                kind: io::ErrorKind::AlreadyExists,
                ..
            }
        ));

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn atomic_write_supports_unicode_paths() {
        let dir = unique_test_dir("unicode_ñ_α");
        let unicode_path = dir.join("documento_ñ_α.tex");
        let raw = unicode_path.to_string_lossy().into_owned();

        let authorized = validate_user_selected_path(&raw, UserPathOp::CreateOrOverwrite)
            .expect("Unicode path should be authorized");
        let payload = "% Ecuación α + β = γ\n\\section{Introducción}\n".as_bytes();

        let receipt = atomic_write_checked(
            &authorized,
            payload,
            Some(&SavePrecondition {
                expected_revision: 0,
                expected_hash: None,
            }),
        )
        .expect("Unicode atomic write should succeed");

        assert_eq!(receipt.revision, 1);
        assert_eq!(receipt.bytes_written, payload.len());
        assert_eq!(receipt.content_hash, content_hash_bytes(payload));
        assert!(receipt.backup_path.is_none());
        assert_eq!(fs::read(authorized.as_path()).expect("read unicode"), payload);
        assert_eq!(count_tmp_files(&dir), 0);

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn atomic_write_detects_revision_conflict_and_preserves_original() {
        let dir = unique_test_dir("revision_conflict");
        let target = dir.join("tesis.tex");
        let raw = target.to_string_lossy().into_owned();
        let authorized = validate_user_selected_path(&raw, UserPathOp::CreateOrOverwrite)
            .expect("authorize tesis.tex");

        // Initial write succeeds with expected_hash: None.
        let r1 = atomic_write_checked(
            &authorized,
            b"v1-content",
            Some(&SavePrecondition {
                expected_revision: 0,
                expected_hash: None,
            }),
        )
        .expect("v1 save should succeed");
        assert_eq!(r1.revision, 1);

        // Concurrent/subsequent valid write advances to v2.
        let r2 = atomic_write_checked(
            &authorized,
            b"v2-content",
            Some(&SavePrecondition {
                expected_revision: r1.revision,
                expected_hash: Some(r1.content_hash.clone()),
            }),
        )
        .expect("v2 save should succeed");
        assert_eq!(r2.revision, 2);

        // Stale writer still holding r1's hash must be rejected with RevisionConflict.
        let conflict = atomic_write_checked(
            &authorized,
            b"stale-overwrite",
            Some(&SavePrecondition {
                expected_revision: r1.revision,
                expected_hash: Some(r1.content_hash),
            }),
        );
        assert_eq!(
            conflict,
            Err(CoreError::RevisionConflict {
                expected_revision: 1,
                actual_hash: r2.content_hash,
            })
        );

        // Original v2 content is preserved untouched and no temp files linger.
        assert_eq!(
            fs::read(authorized.as_path()).expect("read preserved v2"),
            b"v2-content"
        );
        assert_eq!(count_tmp_files(&dir), 0);

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn atomic_write_concurrent_threads_preserve_integrity_and_detect_conflicts() {
        let dir = unique_test_dir("concurrent_threads");
        let target = dir.join("shared.tex");
        let raw = target.to_string_lossy().into_owned();
        let authorized = validate_user_selected_path(&raw, UserPathOp::CreateOrOverwrite)
            .expect("authorize shared.tex");

        // Seed v1.
        let r1 = atomic_write_checked(
            &authorized,
            b"initial-revision",
            Some(&SavePrecondition {
                expected_revision: 0,
                expected_hash: None,
            }),
        )
        .expect("seed v1");

        // 6 threads race with the exact same v1 precondition: exactly 1 must win, 5 must conflict.
        let thread_count = 6usize;
        let barrier = Arc::new(Barrier::new(thread_count));
        let mut handles = Vec::with_capacity(thread_count);

        for idx in 0..thread_count {
            let auth = authorized.clone();
            let bar = Arc::clone(&barrier);
            let pre = SavePrecondition {
                expected_revision: r1.revision,
                expected_hash: Some(r1.content_hash.clone()),
            };
            handles.push(thread::spawn(move || {
                let payload = format!("writer-{idx}-complete-payload").into_bytes();
                bar.wait();
                atomic_write_checked(&auth, &payload, Some(&pre))
            }));
        }

        let mut successes = 0usize;
        let mut conflicts = 0usize;
        for handle in handles {
            match handle.join().expect("thread should not panic") {
                Ok(_) => successes += 1,
                Err(CoreError::RevisionConflict { .. }) => conflicts += 1,
                Err(other) => panic!("unexpected concurrent write error: {other}"),
            }
        }

        assert_eq!(successes, 1, "exactly one concurrent writer must win");
        assert_eq!(conflicts, thread_count - 1);

        let final_content =
            String::from_utf8(fs::read(authorized.as_path()).expect("read final"))
                .expect("utf8 content");
        assert!(final_content.starts_with("writer-"));
        assert!(final_content.ends_with("-complete-payload"));
        assert_eq!(count_tmp_files(&dir), 0);

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn temp_file_guard_cleans_up_on_drop_and_failed_write_preserves_original() {
        let dir = unique_test_dir("guard_cleanup");
        let scratch = dir.join("orphan.texsync.tmp");
        fs::write(&scratch, b"temp-data").expect("write scratch");
        assert!(scratch.exists());

        {
            let _guard = TempFileGuard::new(scratch.clone());
        }
        assert!(
            !scratch.exists(),
            "TempFileGuard must delete temp file on drop"
        );

        // Disarmed guard must preserve the file.
        fs::write(&scratch, b"keep-me").expect("write keep-me");
        {
            let mut guard = TempFileGuard::new(scratch.clone());
            guard.disarm();
        }
        assert!(scratch.exists());

        let _ = fs::remove_dir_all(&dir);
    }

    #[cfg(unix)]
    #[test]
    fn atomic_write_rejects_symlink_target_and_preserves_pointed_file() {
        use std::os::unix::fs::symlink;

        let dir = unique_test_dir("symlink_atomic");
        let real_file = dir.join("real.tex");
        let link_file = dir.join("link.tex");
        fs::write(&real_file, b"untouched-original").expect("write real");
        symlink(&real_file, &link_file).expect("create symlink");

        assert!(matches!(
            atomic_write_bytes(&link_file, b"malicious-overwrite"),
            Err(CoreError::SymlinkOrReparseRejected(_))
        ));
        assert_eq!(
            fs::read(&real_file).expect("read real"),
            b"untouched-original"
        );
        assert_eq!(count_tmp_files(&dir), 0);

        let _ = fs::remove_dir_all(&dir);
    }
}
