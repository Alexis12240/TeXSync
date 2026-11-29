use std::fs::File;
use std::io::{self, Read, Write};
use std::path::Path;
use texsync_ir::AcademicBlock;

use texsync_ir::Document;

use crate::storage;

const MAGIC: &[u8] = b"TSYNC\r\n\x01";
const MAX_BYTES: usize = 64 * 1024 * 1024;
const MAX_TITLE: usize = 1024;

pub fn create_workspace(document: &mut Document, root: &Path, title: &str) -> io::Result<()> {
    if !root.is_absolute() || is_snapshot_path(root) {
        return Err(storage::invalid("expected a new TeXSync folder"));
    }
    std::fs::create_dir(root)?;
    storage::save_atomic(&root.join(".texsync"), |file| file.write_all(MAGIC))?;
    save_project(document, root, title)
}

pub fn save_project(document: &mut Document, path: &Path, title: &str) -> io::Result<()> {
    if !path.is_absolute() {
        return Err(storage::invalid("expected an absolute project path"));
    }
    let workspace = if is_snapshot_path(path) {
        path.parent().filter(|root| {
            path.file_name()
                .is_some_and(|name| name == "proyecto.tsync")
                && is_workspace(root)
        })
    } else {
        if !is_workspace(path) {
            return Err(storage::invalid(
                "choose a new folder for this TeXSync project",
            ));
        }
        Some(path)
    };
    let destination = workspace.map(|root| root.join("proyecto.tsync"));
    let destination = destination.as_deref().unwrap_or(path);
    check_path(destination)?;
    if title.len() > MAX_TITLE || title.chars().any(char::is_control) {
        return Err(storage::invalid("invalid project title"));
    }
    let bytes = document.snapshot();
    if bytes.len() + MAGIC.len() + 4 + title.len() > MAX_BYTES {
        return Err(storage::invalid("project exceeds the size limit"));
    }
    if let Some(root) = workspace {
        let figures = root.join("figuras");
        if !figures.exists() {
            std::fs::create_dir(&figures)?;
        }
        if std::fs::symlink_metadata(&figures)?
            .file_type()
            .is_symlink()
        {
            return Err(storage::invalid(
                "the project figures directory must be local to the project",
            ));
        }
        for (index, item) in document.academic().iter().enumerate() {
            if let AcademicBlock::Figure { bytes, .. } = &item.block {
                let asset = root.join(crate::figure_name(index, bytes));
                storage::save_atomic(&asset, |file| file.write_all(bytes))?;
            }
        }
        storage::save_atomic(&root.join("documento.tex"), |file| {
            file.write_all(crate::latex_source(document).as_bytes())
        })?;
    }
    storage::save_atomic(destination, |file| {
        file.write_all(MAGIC)?;
        file.write_all(&(title.len() as u32).to_le_bytes())?;
        file.write_all(title.as_bytes())?;
        file.write_all(&bytes)
    })
}

pub fn open_project(document: &mut Document, path: &Path) -> io::Result<String> {
    let snapshot = path
        .is_absolute()
        .then(|| path.join("proyecto.tsync"))
        .filter(|_| is_workspace(path));
    let path = snapshot.as_deref().unwrap_or(path);
    check_path(path)?;
    let mut bytes = Vec::new();
    File::open(path)?
        .take((MAX_BYTES + 1) as u64)
        .read_to_end(&mut bytes)?;
    if bytes.len() > MAX_BYTES {
        return Err(storage::invalid("project exceeds the size limit"));
    }
    let (size, data) = bytes
        .strip_prefix(MAGIC)
        .and_then(<[u8]>::split_first_chunk::<4>)
        .ok_or_else(|| storage::invalid("unknown project format"))?;
    let size = u32::from_le_bytes(*size) as usize;
    let (title, snapshot) = data
        .split_at_checked(size)
        .filter(|_| size <= MAX_TITLE)
        .ok_or_else(|| storage::invalid("invalid project metadata"))?;
    let title = std::str::from_utf8(title).map_err(storage::invalid)?;
    if title.chars().any(char::is_control) {
        return Err(storage::invalid("invalid project title"));
    }
    document
        .restore(snapshot)
        .map_err(|_| storage::invalid("invalid document snapshot"))?;
    Ok(title.to_owned())
}

fn is_workspace(path: &Path) -> bool {
    File::open(path.join(".texsync")).is_ok_and(|file| {
        let mut marker = Vec::new();
        file.take((MAGIC.len() + 1) as u64)
            .read_to_end(&mut marker)
            .is_ok()
            && marker == MAGIC
    })
}

fn is_snapshot_path(path: &Path) -> bool {
    path.extension()
        .and_then(|ext| ext.to_str())
        .is_some_and(|ext| ext.eq_ignore_ascii_case("tsync"))
}

fn check_path(path: &Path) -> io::Result<()> {
    if !path.is_absolute() || !is_snapshot_path(path) {
        return Err(storage::invalid("expected an absolute .tsync file path"));
    }
    Ok(())
}
