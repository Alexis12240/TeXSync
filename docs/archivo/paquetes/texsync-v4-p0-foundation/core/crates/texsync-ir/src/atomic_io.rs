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

//! Crash-safe atomic file writes with durable `.texsync.tmp` staging and `.texsync.bak` recovery.

use std::ffi::OsString;
use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};

use crate::error::CoreError;

const TMP_SUFFIX: &str = ".texsync.tmp";
const BAK_SUFFIX: &str = ".texsync.bak";

/// Computes the sibling temporary staging path (`<target>.texsync.tmp`).
///
/// # Errors
/// Returns [`CoreError::InvalidInput`] if `target` has no file name.
pub fn temp_path_for(target: &Path) -> Result<PathBuf, CoreError> {
    append_suffix(target, TMP_SUFFIX)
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

/// Atomically writes `data` to `target`:
/// 1. Writes all bytes to `<target>.texsync.tmp` and calls `sync_all()`.
/// 2. If `target` already exists, copies it to `<target>.texsync.bak` and calls `sync_all()`.
/// 3. Atomically renames `<target>.texsync.tmp` onto `target`.
///
/// On failure while staging, best-effort cleanup removes the temporary file.
///
/// # Errors
/// Returns [`CoreError::InvalidInput`] if `target` has no file name, or [`CoreError::Io`]
/// if staging, syncing, backing up, or renaming fails.
pub fn atomic_write_bytes(target: &Path, data: &[u8]) -> Result<(), CoreError> {
    let tmp_path = temp_path_for(target)?;
    let bak_path = backup_path_for(target)?;

    // Stage and flush the new contents to `.texsync.tmp`.
    let stage_result = (|| -> Result<(), CoreError> {
        let mut tmp_file = File::create(&tmp_path)
            .map_err(|err| CoreError::io("atomic_write_create_tmp", Some(&tmp_path), &err))?;
        tmp_file
            .write_all(data)
            .map_err(|err| CoreError::io("atomic_write_write_tmp", Some(&tmp_path), &err))?;
        tmp_file
            .sync_all()
            .map_err(|err| CoreError::io("atomic_write_sync_tmp", Some(&tmp_path), &err))?;
        Ok(())
    })();

    if let Err(err) = stage_result {
        let _ = fs::remove_file(&tmp_path);
        return Err(err);
    }

    // Create durable backup if destination already exists.
    if target.exists() {
        let backup_result = (|| -> Result<(), CoreError> {
            let _ = fs::copy(target, &bak_path)
                .map_err(|err| CoreError::io("atomic_write_create_bak", Some(&bak_path), &err))?;
            let bak_file = File::open(&bak_path)
                .map_err(|err| CoreError::io("atomic_write_open_bak", Some(&bak_path), &err))?;
            bak_file
                .sync_all()
                .map_err(|err| CoreError::io("atomic_write_sync_bak", Some(&bak_path), &err))?;
            Ok(())
        })();

        if let Err(err) = backup_result {
            let _ = fs::remove_file(&tmp_path);
            return Err(err);
        }
    }

    // Atomically swap staged file into place.
    if let Err(err) = fs::rename(&tmp_path, target) {
        let _ = fs::remove_file(&tmp_path);
        return Err(CoreError::io("atomic_write_rename", Some(target), &err));
    }

    Ok(())
}

/// Recovers `target` from its sibling `<target>.texsync.bak` backup if present.
///
/// Returns `Ok(true)` when a backup existed and was atomically restored to `target`,
/// or `Ok(false)` when no backup file exists.
///
/// # Errors
/// Returns [`CoreError::InvalidInput`] if `target` has no file name, or [`CoreError::Io`]
/// if renaming the backup into place fails.
pub fn recover_from_backup(target: &Path) -> Result<bool, CoreError> {
    let bak_path = backup_path_for(target)?;
    if !bak_path.exists() {
        return Ok(false);
    }

    fs::rename(&bak_path, target)
        .map_err(|err| CoreError::io("recover_from_backup_rename", Some(target), &err))?;
    Ok(true)
}

#[cfg(test)]
mod tests {
    use std::sync::atomic::{AtomicU64, Ordering};

    use super::*;

    static TEST_DIR_SEQ: AtomicU64 = AtomicU64::new(0);

    fn unique_test_dir(label: &str) -> PathBuf {
        let seq = TEST_DIR_SEQ.fetch_add(1, Ordering::Relaxed);
        let pid = std::process::id();
        let dir = std::env::temp_dir().join(format!("texsync_ir_{label}_{pid}_{seq}"));
        fs::create_dir_all(&dir).expect("test temp dir should be creatable");
        dir
    }

    #[test]
    fn atomic_write_creates_backup_and_recovers_previous_version() {
        let dir = unique_test_dir("atomic_recover");
        let target = dir.join("paper.tex");
        let tmp = temp_path_for(&target).expect("tmp path");
        let bak = backup_path_for(&target).expect("bak path");

        // First write creates target without a backup.
        atomic_write_bytes(&target, b"version-1").expect("initial atomic write should succeed");
        assert_eq!(fs::read(&target).expect("read v1"), b"version-1");
        assert!(!tmp.exists());
        assert!(!bak.exists());
        assert_eq!(recover_from_backup(&target), Ok(false));

        // Second write overwrites target and persists version-1 into `.texsync.bak`.
        atomic_write_bytes(&target, b"version-2").expect("second atomic write should succeed");
        assert_eq!(fs::read(&target).expect("read v2"), b"version-2");
        assert!(!tmp.exists());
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

        // Missing parent directory returns CoreError::Io without leaving a `.tmp` file.
        let dir = unique_test_dir("missing_parent");
        let missing = dir.join("nonexistent_subdir").join("doc.tex");
        assert!(matches!(
            atomic_write_bytes(&missing, b"data"),
            Err(CoreError::Io { .. })
        ));

        let _ = fs::remove_dir_all(&dir);
    }
}
