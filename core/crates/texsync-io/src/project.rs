use std::fs::File;
use std::io::{self, Read, Write};
use std::path::Path;

use texsync_ir::Document;

use crate::storage;

const MAGIC: &[u8] = b"TSYNC\r\n\x01";
const MAX_BYTES: usize = 64 * 1024 * 1024;
const MAX_TITLE: usize = 1024;

pub fn save_project(document: &mut Document, path: &Path, title: &str) -> io::Result<()> {
    check_path(path)?;
    if title.len() > MAX_TITLE || title.chars().any(char::is_control) {
        return Err(storage::invalid("invalid project title"));
    }
    let bytes = document.snapshot();
    if bytes.len() + MAGIC.len() + 4 + title.len() > MAX_BYTES {
        return Err(storage::invalid("project exceeds the size limit"));
    }
    storage::save_atomic(path, |file| {
        file.write_all(MAGIC)?;
        file.write_all(&(title.len() as u32).to_le_bytes())?;
        file.write_all(title.as_bytes())?;
        file.write_all(&bytes)
    })
}

pub fn open_project(document: &mut Document, path: &Path) -> io::Result<String> {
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

fn check_path(path: &Path) -> io::Result<()> {
    if !path.is_absolute()
        || !path
            .extension()
            .and_then(|ext| ext.to_str())
            .is_some_and(|ext| ext.eq_ignore_ascii_case("tsync"))
    {
        return Err(storage::invalid("expected an absolute .tsync file path"));
    }
    Ok(())
}
