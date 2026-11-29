use std::fs::File;
use std::io::{self, Read, Write};
use std::path::Path;

use serde::{Deserialize, Serialize};

use crate::storage::{invalid, save_atomic};

#[derive(Serialize, Deserialize)]
pub struct RecentProject {
    pub path: String,
    pub title: String,
    pub preview: String,
}

pub fn recent_projects(index: &Path) -> io::Result<Vec<RecentProject>> {
    if !index.is_absolute() {
        return Err(invalid("expected an absolute recent-project index path"));
    }
    let file = match File::open(index) {
        Ok(file) => file,
        Err(error) if error.kind() == io::ErrorKind::NotFound => return Ok(Vec::new()),
        Err(error) => return Err(error),
    };
    let mut data = Vec::new();
    file.take(256 * 1024).read_to_end(&mut data)?;
    let mut list: Vec<RecentProject> = serde_json::from_slice(&data).map_err(invalid)?;
    list.truncate(24);
    Ok(list)
}

pub fn remember_project(index: &Path, project: RecentProject) -> io::Result<()> {
    if !Path::new(&project.path).is_absolute() {
        return Err(invalid("expected an absolute project path"));
    }
    let mut list = recent_projects(index)?;
    list.retain(|entry| !entry.path.eq_ignore_ascii_case(&project.path));
    list.insert(0, project);
    list.truncate(24);
    std::fs::create_dir_all(
        index
            .parent()
            .ok_or_else(|| invalid("missing project index directory"))?,
    )?;
    save_atomic(index, |file| {
        file.write_all(&serde_json::to_vec(&list).map_err(invalid)?)
    })
}
