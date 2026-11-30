// SPDX-License-Identifier: Apache-2.0
use std::collections::BTreeSet;
use std::fs;
use std::io::{self, Write};
use std::path::{Path, PathBuf};

use texsync_ir::BibliographyEntry;
use texsync_ir::latex::TypesettingEngine;

use super::{citations, symbols};
use crate::storage::{invalid, save_atomic};

pub struct CitationProject {
    root: Option<PathBuf>,
    active: PathBuf,
    sources: Vec<(PathBuf, String)>,
    incomplete: bool,
}

impl CitationProject {
    pub fn read(source: &str, root: Option<&Path>, file: Option<&Path>) -> Self {
        let project = symbols::project(source, root, file, TypesettingEngine::Pdf);
        let mut sources = vec![(project.active_file.clone(), source.to_owned())];
        sources.extend(project.sources.into_iter().filter(|(path, _)| {
            path != &project.active_file && (extension(path, "tex") || extension(path, "bib"))
        }));
        let resolved: BTreeSet<_> = sources
            .iter()
            .map(|(path, _)| path.to_string_lossy().replace('\\', "/"))
            .collect();
        let incomplete = project.symbols.dependencies.values().flatten().any(|path| {
            (extension(Path::new(path), "tex") || extension(Path::new(path), "bib"))
                && !resolved.contains(path)
        });
        Self {
            root: root.and_then(|path| path.canonicalize().ok()),
            active: project.active_file,
            sources,
            incomplete,
        }
    }

    pub fn bibliography(&self) -> Vec<BibliographyEntry> {
        self.sources
            .iter()
            .filter(|(path, _)| extension(path, "bib"))
            .flat_map(|(_, text)| citations::parse_bibtex(text).unwrap_or_default())
            .collect()
    }

    pub fn usages(&self, key: &str) -> Vec<(String, std::ops::Range<usize>, u32)> {
        let mut usages = Vec::new();
        for (path, text) in self
            .sources
            .iter()
            .filter(|(path, _)| extension(path, "tex"))
        {
            let file = path.to_string_lossy().replace('\\', "/");
            let mut breaks = text
                .bytes()
                .enumerate()
                .filter_map(|(i, b)| (b == b'\n').then_some(i))
                .peekable();
            let mut line = 1;
            for span in citations::citation_usages(text, key) {
                while breaks.peek().is_some_and(|offset| *offset < span.start) {
                    breaks.next();
                    line += 1;
                }
                usages.push((file.clone(), span, line));
            }
        }
        usages
    }

    pub fn rewrite(
        &self,
        old: &str,
        new: Option<&str>,
        rename: bool,
        details: Option<&BibliographyEntry>,
    ) -> io::Result<String> {
        if details.is_some_and(|entry| !entry.valid()) {
            return Err(invalid("La entrada bibliográfica no es válida."));
        }
        if self.incomplete {
            return Err(invalid(
                "El proyecto contiene fuentes de citas sin resolver.",
            ));
        }
        let mut writes = Vec::new();
        let mut seen = BTreeSet::new();
        let mut draft = None;
        for (relative, snapshot) in &self.sources {
            if relative == &self.active {
                draft = Some(if rename && new == Some(old) {
                    snapshot.clone()
                } else {
                    citations::rewrite_citation_source(snapshot, old, new, rename)
                        .ok_or_else(|| invalid("Clave de cita no válida."))?
                });
                continue;
            }
            let Some(root) = &self.root else {
                return Err(invalid("Falta la raíz del proyecto."));
            };
            let path = root.join(relative).canonicalize()?;
            if !path.starts_with(root) || !seen.insert(path.clone()) {
                return Err(invalid("Ruta de cita fuera del proyecto o duplicada."));
            }
            let original = fs::read_to_string(&path)?;
            if original.trim_start_matches('\u{feff}') != snapshot {
                return Err(invalid("Un archivo de citas cambió durante la operación."));
            }
            let revised = if extension(relative, "bib") {
                citations::rewrite_bibtex(&original, old, new, rename, details).map_err(invalid)?
            } else if rename && new == Some(old) {
                original.clone()
            } else {
                citations::rewrite_citation_source(&original, old, new, rename)
                    .ok_or_else(|| invalid("Clave de cita no válida."))?
            };
            if revised != original {
                writes.push((path, original, revised));
            }
        }
        let draft = draft.ok_or_else(|| invalid("No hay fuente activa."))?;
        for (index, (path, before, after)) in writes.iter().enumerate() {
            let write = fs::read_to_string(path).and_then(|current| {
                if current != *before {
                    return Err(invalid("Un archivo de citas cambió durante la operación."));
                }
                save_atomic(path, |file| file.write_all(after.as_bytes()))
            });
            if let Err(error) = write {
                for (path, before, after) in writes[..index].iter().rev() {
                    if fs::read_to_string(path).ok().as_ref() == Some(after) {
                        save_atomic(path, |file| file.write_all(before.as_bytes()))?;
                    }
                }
                return Err(error);
            }
        }
        Ok(draft)
    }
}

fn extension(path: &Path, expected: &str) -> bool {
    path.extension()
        .is_some_and(|ext| ext.eq_ignore_ascii_case(expected))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn changes_keys_across_referenced_files_and_preserves_the_active_draft() {
        let dir = tempfile::tempdir().unwrap();
        let root = dir.path();
        let source = "\\input{chapter}\r\n\\bibliography{refs}\r\n\\cite{old}";
        fs::write(
            root.join("chapter.tex"),
            "% \\cite{old}\r\n\\cite{old,other}\r\n",
        )
        .unwrap();
        fs::write(root.join("refs.bib"), "\u{feff}% nota\r\n@article{old, title={Un título}, year=2026}\r\n@book{other, title={Otro}, year=2025}\r\n").unwrap();
        let read = |text| CitationProject::read(text, Some(root), Some(Path::new("main.tex")));
        let project = read(source);
        assert_eq!(project.bibliography().len(), 2);
        assert_eq!(project.usages("old").len(), 2);

        let renamed = project.rewrite("old", Some("renamed"), true, None).unwrap();
        assert!(renamed.ends_with(r"\cite{renamed}"));
        assert_eq!(
            fs::read_to_string(root.join("chapter.tex")).unwrap(),
            "% \\cite{old}\r\n\\cite{renamed,other}\r\n"
        );
        let bib = fs::read_to_string(root.join("refs.bib")).unwrap();
        assert!(bib.starts_with("\u{feff}% nota\r\n@article{renamed,"));
        let deleted = read(&renamed)
            .rewrite("renamed", Some("other"), false, None)
            .unwrap();
        assert!(deleted.ends_with(r"\cite{other}"));
        assert_eq!(read(&deleted).bibliography()[0].key, "other");
        assert!(
            fs::read_to_string(root.join("chapter.tex"))
                .unwrap()
                .ends_with("\\cite{other}\r\n")
        );
    }

    #[test]
    fn missing_dependencies_prevent_writes() {
        let dir = tempfile::tempdir().unwrap();
        let root = dir.path();
        fs::write(root.join("chapter.tex"), r"\cite{old}").unwrap();
        let project = CitationProject::read(
            r"\input{chapter}\input{missing}",
            Some(root),
            Some(Path::new("main.tex")),
        );
        assert!(project.rewrite("old", Some("updated"), true, None).is_err());
        assert_eq!(
            fs::read_to_string(root.join("chapter.tex")).unwrap(),
            r"\cite{old}"
        );
    }
}
