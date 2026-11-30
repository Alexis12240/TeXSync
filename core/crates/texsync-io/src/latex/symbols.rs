// SPDX-License-Identifier: Apache-2.0
use std::collections::BTreeSet;
use std::fs::{self, File};
use std::io::Read;
use std::path::{Component, Path, PathBuf};

use texsync_ir::latex::{ProjectSymbolTable, TypesettingEngine};

use super::compile::compiler;
use super::syntax::{argument, commands, group};

const MAX_FILES: usize = 128;
const MAX_TEXT: u64 = 2 * 1024 * 1024;

pub(super) struct Project {
    pub symbols: ProjectSymbolTable,
    pub sources: Vec<(PathBuf, String)>,
    pub root_source: Option<PathBuf>,
    pub active_file: PathBuf,
}

pub(super) fn project(
    source: &str,
    root: Option<&Path>,
    file: Option<&Path>,
    preferred: TypesettingEngine,
) -> Project {
    let root = root
        .filter(|path| path.is_absolute())
        .and_then(|path| path.canonicalize().ok());
    let file = file
        .filter(|path| relative(path))
        .unwrap_or_else(|| Path::new("documento.tex"));
    let mut result = Project {
        symbols: ProjectSymbolTable {
            engine: preferred,
            ..ProjectSymbolTable::default()
        },
        sources: Vec::new(),
        root_source: None,
        active_file: file.to_path_buf(),
    };
    let mut seen = BTreeSet::from([file.to_path_buf()]);
    let root_directive = source.lines().take(24).find_map(|line| {
        let comment = line.trim().strip_prefix('%')?.trim().strip_prefix('!')?;
        let (key, value) = comment.split_once('=')?;
        key.trim()
            .eq_ignore_ascii_case("tex root")
            .then_some(value.trim())
    });
    if let Some(entry) = root_directive.and_then(|name| link(file, name, "tex"))
        && let Some(text) = read(root.as_deref(), &entry)
    {
        result.root_source = Some(entry.clone());
        seen.insert(entry.clone());
        result.sources.push((entry, text));
    }
    let mut total = source.len();
    let mut pending = vec![(file.to_path_buf(), source.to_owned())];
    if let Some(entry) = result.sources.first() {
        pending.push(entry.clone());
    }
    while let Some((current, text)) = pending.pop() {
        if let Ok(Some(program)) = compiler(&text)
            && (result.root_source.as_ref() == Some(&current)
                || current == file && result.root_source.is_none())
        {
            result.symbols.engine = match program {
                "xelatex" => TypesettingEngine::Xe,
                "lualatex" => TypesettingEngine::Lua,
                _ => TypesettingEngine::Pdf,
            };
        }
        for command in commands(&text) {
            let Some(span) = argument(&text, command.span.end) else {
                continue;
            };
            let value = text[span.clone()].trim();
            match command.name.trim_end_matches('*') {
                "documentclass" if result.symbols.document_class.is_none() => {
                    result.symbols.document_class = Some(value.to_owned());
                    add_local_dependency(
                        root.as_deref(),
                        &current,
                        value,
                        "cls",
                        &mut seen,
                        &mut result,
                    );
                    if let Some(options) = group(&text, command.span.end, b'[', b']') {
                        result.symbols.languages.extend(
                            comma_values(&text[options])
                                .filter(|item| {
                                    item.chars().all(|ch| ch.is_alphabetic() || ch == '-')
                                })
                                .map(str::to_owned),
                        );
                    }
                }
                "usepackage" | "RequirePackage" => {
                    result
                        .symbols
                        .packages
                        .extend(comma_values(value).map(str::to_owned));
                    for package in comma_values(value) {
                        add_local_dependency(
                            root.as_deref(),
                            &current,
                            package,
                            "sty",
                            &mut seen,
                            &mut result,
                        );
                    }
                    if comma_values(value).any(|package| matches!(package, "babel" | "polyglossia"))
                        && let Some(options) = group(&text, command.span.end, b'[', b']')
                    {
                        result
                            .symbols
                            .languages
                            .extend(comma_values(&text[options]).map(str::to_owned));
                    }
                }
                "setdefaultlanguage" | "setotherlanguage" | "babelprovide" => {
                    result.symbols.languages.insert(value.to_owned());
                }
                "newcommand" | "renewcommand" | "providecommand" | "DeclareMathOperator" => {
                    if let Some(name) = value.strip_prefix('\\') {
                        result
                            .symbols
                            .macros
                            .insert(name.to_owned(), arity(&text, span.end + 1));
                    }
                }
                "newenvironment" | "renewenvironment" => {
                    result
                        .symbols
                        .environments
                        .insert(value.to_owned(), arity(&text, span.end + 1));
                }
                "label" => {
                    result.symbols.labels.insert(value.to_owned());
                }
                "bibitem" => {
                    result.symbols.has_bibliography = true;
                    result.symbols.citations.insert(value.to_owned());
                }
                "input" | "include" | "subfile" | "import" | "subimport" | "addbibresource"
                | "bibliography" => {
                    let bibliography = matches!(command.name, "addbibresource" | "bibliography");
                    let ext = if bibliography { "bib" } else { "tex" };
                    let paths = if matches!(command.name, "import" | "subimport") {
                        group(&text, span.end + 1, b'{', b'}')
                            .into_iter()
                            .map(|name| {
                                format!("{}/{}", value.trim_end_matches('/'), text[name].trim())
                            })
                            .collect()
                    } else {
                        comma_values(value).map(str::to_owned).collect::<Vec<_>>()
                    };
                    for name in paths {
                        let Some(path) = link(&current, &name, ext) else {
                            continue;
                        };
                        result
                            .symbols
                            .dependencies
                            .entry(slash(&current))
                            .or_default()
                            .insert(slash(&path));
                        if seen.len() >= MAX_FILES
                            || total >= 8 * 1024 * 1024
                            || !seen.insert(path.clone())
                        {
                            continue;
                        }
                        let Some(contents) = read(root.as_deref(), &path) else {
                            continue;
                        };
                        total += contents.len();
                        if bibliography {
                            result.symbols.has_bibliography = true;
                            bib_keys(&contents, &mut result.symbols.citations);
                        } else {
                            pending.push((path.clone(), contents.clone()));
                        }
                        result.sources.push((path, contents));
                    }
                }
                _ => {}
            }
        }
    }
    result
}

fn add_local_dependency(
    root: Option<&Path>,
    current: &Path,
    name: &str,
    extension: &str,
    seen: &mut BTreeSet<PathBuf>,
    project: &mut Project,
) {
    if seen.len() < MAX_FILES
        && let Some(path) = link(current, name, extension)
        && !seen.contains(&path)
        && project
            .sources
            .iter()
            .map(|(_, text)| text.len())
            .sum::<usize>()
            < 8 * 1024 * 1024
        && let Some(contents) = read(root, &path)
    {
        seen.insert(path.clone());
        project
            .symbols
            .dependencies
            .entry(slash(current))
            .or_default()
            .insert(slash(&path));
        project.sources.push((path, contents));
    }
}

fn arity(source: &str, at: usize) -> u8 {
    group(source, at, b'[', b']')
        .and_then(|span| source[span].trim().parse().ok())
        .unwrap_or(0)
}

pub(super) fn comma_values(text: &str) -> impl Iterator<Item = &str> {
    text.split(',')
        .map(str::trim)
        .filter(|value| !value.is_empty())
}

fn bib_keys(source: &str, keys: &mut BTreeSet<String>) {
    for entry in source.split('@').skip(1) {
        let Some(open) = entry.find(['{', '(']) else {
            continue;
        };
        if matches!(
            entry[..open].trim().to_ascii_lowercase().as_str(),
            "string" | "comment" | "preamble"
        ) {
            continue;
        }
        let Some((key, _)) = entry[open + 1..].split_once(',') else {
            continue;
        };
        let key = key.trim();
        if !key.is_empty()
            && !key
                .chars()
                .any(|ch| ch.is_whitespace() || "{}()".contains(ch))
        {
            keys.insert(key.to_owned());
        }
    }
}

fn relative(path: &Path) -> bool {
    !path.as_os_str().is_empty()
        && path
            .components()
            .all(|component| matches!(component, Component::Normal(_)))
}

fn link(current: &Path, value: &str, ext: &str) -> Option<PathBuf> {
    if value.is_empty()
        || value.contains(['\\', ':', '{', '}', '#', '%', '\0'])
        || Path::new(value).is_absolute()
    {
        return None;
    }
    let mut path = current.parent()?.to_path_buf();
    for part in Path::new(value).components() {
        match part {
            Component::Normal(name) => path.push(name),
            Component::CurDir => {}
            Component::ParentDir if path.pop() => {}
            _ => return None,
        }
    }
    if path.extension().is_none() {
        path.set_extension(ext);
    }
    (relative(&path)
        && path
            .extension()
            .is_some_and(|suffix| suffix.eq_ignore_ascii_case(ext)))
    .then_some(path)
}

fn read(root: Option<&Path>, path: &Path) -> Option<String> {
    let root = root?;
    let target = root.join(path).canonicalize().ok()?;
    if !target.starts_with(root) || !target.is_file() {
        return None;
    }
    let mut text = String::new();
    File::open(target)
        .ok()?
        .take(MAX_TEXT + 1)
        .read_to_string(&mut text)
        .ok()?;
    (text.len() as u64 <= MAX_TEXT).then(|| text.trim_start_matches('\u{feff}').to_owned())
}

fn slash(path: &Path) -> String {
    path.to_string_lossy().replace('\\', "/")
}

pub(super) fn asset_paths(root: Option<&Path>) -> BTreeSet<String> {
    let Some(root) = root
        .filter(|path| path.is_absolute())
        .and_then(|path| path.canonicalize().ok())
    else {
        return BTreeSet::new();
    };
    let mut assets = BTreeSet::new();
    let mut pending: Vec<_> = ["assets", "figuras", ".texsync/staging/assets"]
        .iter()
        .map(|part| (root.join(part), 0))
        .collect();
    let mut visited = BTreeSet::new();
    while let Some((folder, depth)) = pending.pop() {
        let Ok(canonical) = folder.canonicalize() else {
            continue;
        };
        if !canonical.starts_with(&root) || !visited.insert(canonical) || visited.len() > MAX_FILES
        {
            continue;
        }
        let Ok(entries) = fs::read_dir(folder) else {
            continue;
        };
        for entry in entries.flatten().take(512) {
            let path = entry.path();
            let Ok(kind) = entry.file_type() else {
                continue;
            };
            if kind.is_dir() && depth < 5 {
                pending.push((path, depth + 1));
            } else if kind.is_file()
                && path
                    .extension()
                    .and_then(|ext| ext.to_str())
                    .is_some_and(|ext| {
                        ["png", "jpg", "jpeg", "pdf", "eps", "svg"]
                            .iter()
                            .any(|item| ext.eq_ignore_ascii_case(item))
                    })
                && let Ok(name) = path.strip_prefix(&root)
            {
                assets.insert(slash(name));
            }
        }
    }
    assets
}
