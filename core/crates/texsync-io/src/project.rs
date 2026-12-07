use std::fs::File;
use std::io::{self, Read, Write};
use std::path::Path;
use texsync_ir::AcademicBlock;

use texsync_ir::Document;

use crate::storage;

const WORKSPACE_MARKER: &str = ".texsync-workspace";
const MAGIC: &[u8] = b"TSYNC\r\n\x01";
const MAX_BYTES: usize = 64 * 1024 * 1024;
const MAX_TITLE: usize = 1024;

pub fn create_workspace(
    document: &mut Document,
    root: &Path,
    title: &str,
    source: Option<&str>,
    resources: Option<&Path>,
) -> io::Result<()> {
    if !root.is_absolute() || is_snapshot_path(root) {
        return Err(storage::invalid("expected a new TeXSync folder"));
    }
    std::fs::create_dir(root)?;
    storage::save_atomic(&root.join(WORKSPACE_MARKER), |file| file.write_all(MAGIC))?;
    save_project(document, root, title, source, resources)
}

pub fn save_project(
    document: &mut Document,
    path: &Path,
    title: &str,
    source: Option<&str>,
    resources: Option<&Path>,
) -> io::Result<()> {
    if !path.is_absolute() {
        return Err(storage::invalid("expected an absolute project path"));
    }
    let workspace = workspace_root(path);
    if workspace.is_none() && (!is_snapshot_path(path) || source.is_some()) {
        return Err(storage::invalid(
            "La fuente necesita una carpeta de proyecto TeXSync.",
        ));
    }
    if source.is_some_and(|text| text.len() > 4 * 1024 * 1024) {
        return Err(storage::invalid(
            "La fuente externa supera el límite de tamaño.",
        ));
    }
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
        let legacy = root.join(".texsync");
        if has_marker(&legacy) && !root.join(WORKSPACE_MARKER).exists() {
            match std::fs::rename(&legacy, root.join(WORKSPACE_MARKER)) {
                Ok(()) => {}
                Err(_) if has_marker(&root.join(WORKSPACE_MARKER)) => {}
                Err(error) => return Err(error),
            }
        }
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
            if let AcademicBlock::Figure { bytes, format, .. } = &item.block {
                let asset = root.join(crate::figure_name(index, bytes, format.as_ref()));
                storage::save_atomic(&asset, |file| file.write_all(bytes))?;
            }
        }
        let marker = root.join(".texsync-externo");
        if let Some(source) = source {
            crate::latex::copy_source_resources(source, resources, root)?;
            storage::save_atomic(&root.join("documento.tex"), |file| {
                file.write_all(source.as_bytes())
            })?;
            storage::save_atomic(&marker, |file| file.write_all(MAGIC))?;
        } else {
            storage::save_atomic(&root.join("documento.tex"), |file| {
                file.write_all(crate::latex_source(document).as_bytes())
            })?;
            if marker.is_file() {
                std::fs::remove_file(marker)?;
            }
        }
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

pub fn project_source(path: &Path) -> io::Result<Option<String>> {
    let Some(root) = workspace_root(path).filter(|root| root.join(".texsync-externo").is_file())
    else {
        return Ok(None);
    };
    read_source(&root.join("documento.tex")).map(Some)
}

pub fn read_source(path: &Path) -> io::Result<String> {
    if !path.is_absolute()
        || !path
            .extension()
            .is_some_and(|ext| ext.eq_ignore_ascii_case("tex"))
    {
        return Err(storage::invalid("Se esperaba un archivo .tex."));
    }
    const MAX: usize = 4 * 1024 * 1024;
    let mut bytes = Vec::new();
    File::open(path)?
        .take((MAX + 1) as u64)
        .read_to_end(&mut bytes)?;
    if bytes.len() > MAX {
        return Err(storage::invalid("La fuente supera el límite de tamaño."));
    }
    String::from_utf8(bytes)
        .map(|source| source.trim_start_matches('\u{feff}').to_owned())
        .map_err(storage::invalid)
}

fn workspace_root(path: &Path) -> Option<&Path> {
    let root = if is_snapshot_path(path) {
        if !path
            .file_name()
            .is_some_and(|name| name == "proyecto.tsync")
        {
            return None;
        }
        path.parent()?
    } else {
        path
    };
    is_workspace(root).then_some(root)
}

fn is_workspace(path: &Path) -> bool {
    has_marker(&path.join(WORKSPACE_MARKER)) || has_marker(&path.join(".texsync"))
}

fn has_marker(path: &Path) -> bool {
    File::open(path).is_ok_and(|file| {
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
