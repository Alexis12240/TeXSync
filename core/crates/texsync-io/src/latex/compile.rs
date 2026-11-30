use std::collections::{BTreeMap, BTreeSet};
use std::fs::{self, File};
use std::io::{self, Read};
use std::path::{Component, Path};
use std::process::{Command, Stdio};
use std::thread;
use std::time::{Duration, Instant};

use image::{Rgb, RgbImage};

use crate::storage::{invalid, save_atomic};

const MAX_TEX: usize = 4 * 1024 * 1024;
const MAX_PDF: usize = 128 * 1024 * 1024;
const MAX_GRAPHICS: usize = 512;

pub struct Compilation {
    pub pdf: Option<Vec<u8>>,
    pub detail: String,
    pub error_line: u32,
    pub positions: Vec<SourcePosition>,
    pub synctex: Option<Vec<u8>>,
    pub sync_input: Option<String>,
    pub log: String,
    pub package_file: Option<String>,
    pub needs_lua_consent: bool,
}

#[derive(Debug)]
pub struct SourcePosition {
    pub page: u32,
    pub line: u32,
    pub x: f32,
    pub y: f32,
}

impl Compilation {
    fn failure(detail: impl Into<String>) -> Self {
        Self {
            pdf: None,
            detail: detail.into(),
            error_line: 0,
            positions: Vec::new(),
            synctex: None,
            sync_input: None,
            log: String::new(),
            package_file: None,
            needs_lua_consent: false,
        }
    }
}

#[derive(Default)]
pub struct CompileOptions<'a> {
    pub allow_lua: bool,
    pub fast_preview: bool,
    pub default_engine: Option<&'a str>,
    pub disable_synctex: bool,
    pub allow_default_lua: bool,
    pub source_file: Option<&'a str>,
}

pub fn compile_latex(
    source: &str,
    resources: Option<&Path>,
    output: Option<&Path>,
    options: CompileOptions<'_>,
) -> io::Result<Compilation> {
    if source.len() > MAX_TEX {
        return Err(invalid("El código supera el límite de compilación."));
    }

    let graph = super::symbols::project(
        source,
        resources,
        options.source_file.map(Path::new),
        texsync_ir::latex::TypesettingEngine::Pdf,
    );
    let main_source = graph
        .root_source
        .as_ref()
        .and_then(|path| {
            graph
                .sources
                .iter()
                .find(|(candidate, _)| candidate == path)
                .map(|(_, text)| text.as_str())
        })
        .unwrap_or(source);
    let requested = match compiler(main_source) {
        Ok(program) => program,
        Err(detail) => return Ok(Compilation::failure(detail)),
    };
    let program = requested.or(options.default_engine).unwrap_or("pdflatex");
    if !matches!(program, "pdflatex" | "xelatex" | "lualatex") {
        return Err(invalid("Motor LaTeX no compatible."));
    }
    if program == "lualatex"
        && !(options.allow_lua || requested.is_none() && options.allow_default_lua)
    {
        let mut result = Compilation::failure(
            "Esta fuente pide LuaLaTeX. Si confías en el documento, habilítalo para actualizar la vista en esta sesión.",
        );
        result.needs_lua_consent = true;
        return Ok(result);
    }
    let Some(engine) = texsync_pkg::latex_engine(program) else {
        return Ok(Compilation::failure(format!(
            "No se encontró {program}. Instala el motor que pide la fuente y vuelve a compilar."
        )));
    };
    let work = tempfile::tempdir()?;
    let root = work.path();
    let main = root.join("documento-externo.tex");
    let (staged, typography) = stage_class_typography(main_source, program);
    fs::write(&main, staged.as_bytes())?;
    for (relative, text) in &graph.sources {
        if graph.root_source.as_ref() != Some(relative)
            && relative != Path::new("documento-externo.tex")
        {
            write_dependency(root, relative, text)?;
        }
    }
    if graph.root_source.is_some() && graph.active_file != Path::new("documento-externo.tex") {
        write_dependency(root, &graph.active_file, source)?;
    }
    if source.contains("tikz-cd")
        || graph
            .sources
            .iter()
            .any(|(_, text)| text.contains("tikz-cd"))
    {
        stage_tikz_cd(root)?;
    }
    let mut missing = stage_graphics(source, resources, root, output.is_none())?;
    for (path, text) in &graph.sources {
        if path.extension().is_some_and(|extension| extension == "tex") {
            missing.extend(stage_graphics(text, resources, root, output.is_none())?);
        }
    }
    missing.sort_unstable();
    missing.dedup();
    if output.is_some() && !missing.is_empty() {
        return Ok(Compilation::failure(format!(
            "Agrega estos recursos antes de exportar: {}.",
            missing_graphics_summary(&missing)
        )));
    }
    let transcript = root.join("consola.txt");
    let mut command = Command::new(engine);
    if program == "lualatex" {
        command.arg("--nosocket");
    }
    command
        .current_dir(root)
        .args([
            "-no-shell-escape",
            "-no-parse-first-line",
            "-interaction=nonstopmode",
            "-halt-on-error",
            "-file-line-error",
            if options.disable_synctex {
                "-synctex=0"
            } else {
                "-synctex=1"
            },
            "documento-externo.tex",
        ])
        .env("openin_any", "p")
        .env("openout_any", "p")
        .env(
            "TEXMFHOME",
            texsync_pkg::latex_package_tree().unwrap_or_else(|| root.to_owned()),
        )
        .env("TEXINPUTS", if cfg!(windows) { ".;" } else { ".:" })
        .env("MKTEXPK", "0")
        .env("MKTEXTFM", "0")
        .env("MKTEXFMT", "0")
        .stdin(Stdio::null());
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        command.creation_flags(0x08000000);
    }
    let started = Instant::now();
    let references = [
        r"\cite{",
        r"\ref{",
        r"\pageref{",
        r"\tableofcontents",
        r"\listoffigures",
        "lastpage",
    ]
    .iter()
    .any(|command| source.contains(command));
    let passes = if references && !options.fast_preview {
        2
    } else {
        1
    };
    for _ in 0..passes {
        let stdout = File::create(&transcript)?;
        command.stderr(stdout.try_clone()?).stdout(stdout);
        let mut process = match command.spawn() {
            Ok(process) => process,
            Err(error) if error.kind() == io::ErrorKind::NotFound => {
                return Ok(Compilation::failure(format!(
                    "No se encontró {program} en el equipo."
                )));
            }
            Err(error) => return Err(error),
        };
        let status = loop {
            if let Some(status) = process.try_wait()? {
                break status;
            }
            if started.elapsed() > Duration::from_secs(45) {
                let _ = process.kill();
                let _ = process.wait();
                return Ok(Compilation::failure(
                    "La compilación de LaTeX superó el tiempo disponible.",
                ));
            }
            thread::sleep(Duration::from_millis(35));
        };
        if status.success() {
            continue;
        }
        let mut log = Vec::new();
        let mut file = File::open(&transcript)?;
        let start = file.metadata()?.len().saturating_sub(256 * 1024);
        std::io::Seek::seek(&mut file, std::io::SeekFrom::Start(start))?;
        file.take(256 * 1024).read_to_end(&mut log)?;
        let text = String::from_utf8_lossy(&log);
        let detail = text
            .lines()
            .find(|line| line.contains("LaTeX Error:"))
            .or_else(|| {
                text.lines()
                    .find(|line| line.starts_with('!') || line.contains("documento-externo.tex:"))
            })
            .unwrap_or("El motor LaTeX terminó antes de generar el PDF.")
            .trim_start_matches("./")
            .replace("documento-externo.tex:", "Línea ");
        let mut result = Compilation::failure(detail);
        result.package_file = missing_package(&text).map(str::to_owned);
        result.error_line = text
            .lines()
            .find_map(|line| {
                let (_, location) = line.split_once("documento-externo.tex:")?;
                let (line, _) = location.split_once(':')?;
                line.parse().ok()
            })
            .unwrap_or(0);
        result.log = log_tail(&transcript);
        return Ok(result);
    }
    let mut pdf = Vec::new();
    let pdf_file = match File::open(root.join("documento-externo.pdf")) {
        Ok(file) => file,
        Err(error) if error.kind() == io::ErrorKind::NotFound => {
            let mut result = Compilation::failure(
                "La compilación no produjo páginas. Agrega contenido al documento para generar el PDF.",
            );
            result.log = log_tail(&transcript);
            return Ok(result);
        }
        Err(error) => return Err(error),
    };
    pdf_file.take((MAX_PDF + 1) as u64).read_to_end(&mut pdf)?;
    if pdf.len() > MAX_PDF {
        return Ok(Compilation::failure(
            "El PDF compilado supera el límite de 128 MiB de TeXSync.",
        ));
    }
    if !pdf.starts_with(b"%PDF-") {
        return Ok(Compilation::failure(format!(
            "{program} produjo un PDF inválido."
        )));
    }
    if let Some(path) = output {
        if !path.is_absolute()
            || !path
                .extension()
                .is_some_and(|ext| ext.eq_ignore_ascii_case("pdf"))
        {
            return Err(invalid("Elige una ruta PDF válida."));
        }
        save_atomic(path, |file| std::io::Write::write_all(file, &pdf))?;
    }
    let detail = if !missing.is_empty() {
        format!(
            "Vista previa con recursos faltantes: {}. Vincula la carpeta que contiene esos archivos.",
            missing_graphics_summary(&missing)
        )
    } else if references && options.fast_preview {
        "Vista rápida. Usa Compilar para actualizar las referencias cruzadas.".into()
    } else {
        String::new()
    };
    let detail = match (typography, detail.is_empty()) {
        (Some(typography), false) => format!("{typography} {detail}"),
        (Some(typography), true) => typography,
        (None, _) => detail,
    };
    let input = if graph.root_source.is_some() {
        graph.active_file.to_string_lossy().into_owned()
    } else {
        "documento-externo.tex".to_owned()
    };
    let synctex = if output.is_none() && !options.disable_synctex {
        ["documento-externo.synctex.gz", "documento-externo.synctex"]
            .into_iter()
            .find_map(|name| {
                let file = File::open(root.join(name)).ok()?;
                let mut bytes = Vec::new();
                file.take(16 * 1024 * 1024 + 1)
                    .read_to_end(&mut bytes)
                    .ok()?;
                (bytes.len() <= 16 * 1024 * 1024).then_some(bytes)
            })
    } else {
        None
    };
    let positions = synctex
        .as_deref()
        .and_then(|bytes| super::synctex::SyncTexIndex::parse(bytes).ok())
        .map(|index| {
            index
                .baseline_samples(&input, source.lines().count() as u32)
                .take(120_000)
                .map(|(page, line, x, y)| SourcePosition { page, line, x, y })
                .collect()
        })
        .unwrap_or_default();
    Ok(Compilation {
        pdf: Some(pdf),
        detail,
        error_line: 0,
        positions,
        sync_input: synctex.as_ref().map(|_| input),
        synctex,
        log: log_tail(&transcript),
        package_file: None,
        needs_lua_consent: false,
    })
}

fn log_tail(path: &Path) -> String {
    use std::io::{Seek, SeekFrom};
    const LIMIT: u64 = 36 * 1024;
    let read = || -> io::Result<String> {
        let mut file = File::open(path)?;
        let start = file.metadata()?.len().saturating_sub(LIMIT);
        file.seek(SeekFrom::Start(start))?;
        let mut bytes = Vec::new();
        file.take(LIMIT).read_to_end(&mut bytes)?;
        Ok(String::from_utf8_lossy(&bytes).into_owned())
    };
    read().unwrap_or_default()
}

fn stage_class_typography<'a>(
    source: &'a str,
    program: &str,
) -> (std::borrow::Cow<'a, str>, Option<String>) {
    use std::borrow::Cow;

    let header = source.split(r"\begin{document}").next().unwrap_or(source);
    let declaration = header
        .split_inclusive('\n')
        .scan(0, |offset, line| {
            let candidate = line.trim_start_matches('\u{feff}').trim_start();
            let start = *offset + line.len() - candidate.len();
            *offset += line.len();
            Some((start, candidate))
        })
        .find(|(_, line)| line.starts_with(r"\documentclass"));
    let Some((start, _)) = declaration else {
        return (Cow::Borrowed(source), None);
    };
    let rest = &source[start + r"\documentclass".len()..];
    let Some((options, rest)) = group_prefix(rest, '[', ']') else {
        return (Cow::Borrowed(source), None);
    };
    let options = options
        .lines()
        .map(|line| line.split('%').next().unwrap_or_default())
        .collect::<Vec<_>>()
        .join(" ");
    let Some(option) = options.split(',').map(str::trim).find_map(|option| {
        let size = option.strip_suffix("pt")?.trim();
        size.parse::<f64>()
            .ok()
            .filter(|value| (8.0..=72.0).contains(value))
    }) else {
        return (Cow::Borrowed(source), None);
    };
    if matches!(option, 10.0 | 11.0 | 12.0) {
        return (Cow::Borrowed(source), None);
    }

    let Some((class, tail)) = group_prefix(rest, '{', '}') else {
        return (Cow::Borrowed(source), None);
    };
    let extended = match class.trim() {
        "article" => "extarticle",
        "report" => "extreport",
        "book" => "extbook",
        _ => return (Cow::Borrowed(source), None),
    };
    let class_end = source.len() - tail.len();
    let class_start = class_end - 1 - class.len();
    let mut staged = source[..class_start].to_owned();
    let standard_extension = matches!(option, 8.0 | 9.0 | 14.0 | 17.0 | 20.0);
    if standard_extension {
        staged.push_str(&class.replacen(class.trim(), extended, 1));
    } else {
        staged.push_str(class);
    }
    staged.push('}');
    // Later font packages can still select a different family. Keep the line count for SyncTeX.
    if program == "pdflatex" && !header.contains("{lmodern}") {
        staged.push_str(r"\RequirePackage{lmodern}");
    }
    let detail = if standard_extension {
        format!("Se aplicó {option} pt con la clase {extended} en la compilación.")
    } else {
        let leading = option * 1.2;
        use std::fmt::Write;
        write!(
            staged,
            r"\AtBeginDocument{{\fontsize{{{option}}}{{{leading:.2}}}\selectfont}}"
        )
        .expect("writing to a String cannot fail");
        format!("Se aplicó {option} pt al texto del documento.")
    };
    staged.push_str(tail);
    (Cow::Owned(staged), Some(detail))
}

fn missing_graphics_summary(missing: &[String]) -> String {
    let shown = missing[..missing.len().min(3)].join(", ");
    if missing.len() <= 3 {
        shown
    } else {
        format!("{} archivos ({shown}, …)", missing.len())
    }
}

pub(super) fn compiler(source: &str) -> Result<Option<&'static str>, String> {
    for line in source.trim_start_matches('\u{feff}').lines().take(32) {
        let line = line.trim_start();
        if !line.is_empty() && !line.starts_with('%') {
            break;
        }
        let Some((key, value)) = line
            .strip_prefix('%')
            .and_then(|line| line.trim_start().strip_prefix('!'))
            .and_then(|line| line.split_once('='))
        else {
            continue;
        };
        let key = key.split_whitespace().collect::<Vec<_>>();
        if key.len() != 2
            || !key[0].eq_ignore_ascii_case("tex")
            || !key[1].eq_ignore_ascii_case("program")
        {
            continue;
        }
        return match value.trim().to_ascii_lowercase().as_str() {
            "pdflatex" => Ok(Some("pdflatex")),
            "xelatex" => Ok(Some("xelatex")),
            "lualatex" | "luahblatex" => Ok(Some("lualatex")),
            _ => Err("La directiva % !TeX program especifica un motor no compatible.".into()),
        };
    }
    Ok(None)
}

fn missing_package(log: &str) -> Option<&str> {
    log.lines()
        .filter_map(|line| {
            let (_, rest) = line.split_once("LaTeX Error: File ")?;
            rest.strip_prefix(['\x60', '\''])?
                .split_once("' not found")
                .map(|(file, _)| file)
        })
        .find(|file| super::advisor::valid_package_file(file))
}

fn write_dependency(root: &Path, relative: &Path, text: &str) -> io::Result<()> {
    let target = root.join(relative);
    let parent = target
        .parent()
        .ok_or_else(|| invalid("Ruta de dependencia inválida."))?;
    let existing = parent
        .ancestors()
        .find(|path| path.exists())
        .and_then(|path| path.canonicalize().ok());
    if !existing
        .zip(root.canonicalize().ok())
        .is_some_and(|(parent, root)| parent.starts_with(root))
    {
        return Err(invalid(
            "La dependencia debe permanecer dentro del proyecto.",
        ));
    }
    fs::create_dir_all(parent)?;
    if !target.exists() {
        save_atomic(&target, |file| {
            std::io::Write::write_all(file, text.as_bytes())
        })?;
    }
    Ok(())
}

fn stage_tikz_cd(root: &Path) -> io::Result<()> {
    let mut archive = zip::ZipArchive::new(std::io::Cursor::new(texsync_pkg::TIKZ_CD_DISTRIBUTION))
        .map_err(invalid)?;
    for file in ["tikz-cd.sty", "tikzlibrarycd.code.tex"] {
        let mut entry = archive
            .by_name(&format!("tikz-cd/{file}"))
            .map_err(invalid)?;
        io::copy(&mut entry, &mut File::create(root.join(file))?)?;
    }
    Ok(())
}

pub(crate) fn copy_source_resources(
    source: &str,
    resources: Option<&Path>,
    destination: &Path,
) -> io::Result<()> {
    if resources.is_some() {
        let project = super::symbols::project(
            source,
            resources,
            None,
            texsync_ir::latex::TypesettingEngine::Pdf,
        );
        stage_graphics(source, resources, destination, false)?;
        for (path, text) in project.sources {
            write_dependency(destination, &path, &text)?;
            if path.extension().is_some_and(|extension| extension == "tex") {
                stage_graphics(&text, resources, destination, false)?;
            }
        }
    }
    Ok(())
}

fn stage_graphics(
    source: &str,
    resources: Option<&Path>,
    destination: &Path,
    substitute: bool,
) -> io::Result<Vec<String>> {
    let resources = resources
        .and_then(|path| path.canonicalize().ok())
        .filter(|path| path.is_dir());
    let destination = destination.canonicalize()?;
    let mut missing = Vec::new();
    let names = referenced_graphics(source, resources.as_deref());
    let mut placeholders = BTreeMap::new();
    for name in names.into_iter().take(MAX_GRAPHICS) {
        let relative = Path::new(&name);
        let target = destination.join(relative);
        if target.is_file() {
            continue;
        }
        let parent = target.parent().expect("asset belongs to staging directory");
        if !parent
            .ancestors()
            .find(|candidate| candidate.exists())
            .and_then(|candidate| candidate.canonicalize().ok())
            .is_some_and(|candidate| candidate.starts_with(&destination))
        {
            continue;
        }
        fs::create_dir_all(parent)?;
        let asset = resources.as_ref().and_then(|root| {
            root.join(relative).canonicalize().ok().filter(|path| {
                path.starts_with(root)
                    && path
                        .metadata()
                        .is_ok_and(|meta| meta.is_file() && meta.len() <= 8 * 1024 * 1024)
            })
        });
        if let Some(asset) = asset {
            fs::copy(asset, target)?;
        } else {
            let format = relative
                .extension()
                .and_then(|value| value.to_str())
                .unwrap_or("")
                .to_ascii_lowercase();
            missing.push(name);
            if !substitute {
                continue;
            }
            if let Some(template) = placeholders.get(&format) {
                fs::copy(template, &target)?;
            } else {
                if format == "pdf" {
                    fs::write(&target, crate::pdf::missing_picture()?)?;
                } else {
                    let image = RgbImage::from_fn(320, 210, |x, y| {
                        if (x / 10 + y / 10) % 2 == 0 {
                            Rgb([223, 227, 232])
                        } else {
                            Rgb([242, 244, 246])
                        }
                    });
                    image.save(&target).map_err(invalid)?;
                }
                placeholders.insert(format, target);
            }
        }
    }
    Ok(missing)
}

fn referenced_graphics(source: &str, resources: Option<&Path>) -> BTreeSet<String> {
    let mut names = BTreeSet::new();
    let mut image_macros = BTreeMap::<&str, BTreeSet<usize>>::new();
    for (command, rest) in latex_commands(source) {
        if command == "includegraphics" {
            if let Some(path) = graphics_argument(rest) {
                add_graphics_path(path, resources, &mut names);
            }
        } else if matches!(command, "newcommand" | "renewcommand" | "providecommand") {
            let Some((name, rest)) = group_prefix(rest.trim_start_matches('*'), '{', '}') else {
                continue;
            };
            let Some(name) = name.trim().strip_prefix('\\') else {
                continue;
            };
            let Some((_, rest)) = group_prefix(rest, '[', ']') else {
                continue;
            };
            let Some((body, _)) = group_prefix(rest, '{', '}') else {
                continue;
            };
            let arguments: BTreeSet<_> = latex_commands(body)
                .filter(|(tag, _)| *tag == "includegraphics")
                .filter_map(|(_, rest)| graphics_argument(rest))
                .filter_map(|value| value.strip_prefix('#')?.parse::<usize>().ok())
                .filter(|index| (1..=9).contains(index))
                .collect();
            if !arguments.is_empty() {
                image_macros.insert(name, arguments);
            }
        }
    }
    if !image_macros.is_empty() {
        for (command, mut rest) in latex_commands(source) {
            let Some(arguments) = image_macros.get(command) else {
                continue;
            };
            if let Some(last) = arguments.last() {
                for index in 1..=*last {
                    let Some((path, after)) = group_prefix(rest, '{', '}') else {
                        break;
                    };
                    if arguments.contains(&index) {
                        add_graphics_path(path, resources, &mut names);
                    }
                    rest = after;
                }
            }
        }
    }
    names
}

fn latex_commands(source: &str) -> impl Iterator<Item = (&str, &str)> {
    source.match_indices('\\').filter_map(|(offset, _)| {
        let tail = &source[offset + 1..];
        let rest = tail.trim_start_matches(|ch: char| ch.is_ascii_alphabetic() || ch == '@');
        (tail.len() != rest.len()).then(|| (&tail[..tail.len() - rest.len()], rest))
    })
}

fn group_prefix(input: &str, open: char, close: char) -> Option<(&str, &str)> {
    let body = input.trim_start().strip_prefix(open)?;
    let mut depth = 1;
    let mut escaped = false;
    for (index, ch) in body.char_indices() {
        if escaped {
            escaped = false;
        } else if ch == '\\' {
            escaped = true;
        } else if ch == open {
            depth += 1;
        } else if ch == close {
            depth -= 1;
            if depth == 0 {
                return Some((&body[..index], &body[index + ch.len_utf8()..]));
            }
        }
    }
    None
}

fn graphics_argument(input: &str) -> Option<&str> {
    let start = input.trim_start_matches('*');
    let rest = group_prefix(start, '[', ']').map_or(start, |(_, rest)| rest);
    group_prefix(rest, '{', '}').map(|(path, _)| path.trim())
}

fn add_graphics_path(name: &str, resources: Option<&Path>, names: &mut BTreeSet<String>) {
    let relative = Path::new(name);
    if names.len() >= MAX_GRAPHICS
        || name.contains(':')
        || name.chars().any(char::is_control)
        || !relative
            .components()
            .all(|part| matches!(part, Component::Normal(_)))
        || !relative.extension().is_some_and(|extension| {
            ["png", "jpg", "jpeg", "pdf"]
                .iter()
                .any(|known| extension.eq_ignore_ascii_case(known))
        })
    {
        return;
    }
    if name.contains('#') {
        if let Some(root) = resources {
            include_parameterized_graphics(root, relative, names);
        }
    } else {
        names.insert(name.to_owned());
    }
}

fn include_parameterized_graphics(root: &Path, pattern: &Path, names: &mut BTreeSet<String>) {
    let Some((directory, prefix, suffix)) = pattern.parent().and_then(|directory| {
        let (prefix, rest) = pattern.file_name()?.to_str()?.split_once('#')?;
        let (number, suffix) = rest.split_at_checked(1)?;
        (number.as_bytes()[0].is_ascii_digit() && !suffix.contains('#'))
            .then_some((directory, prefix, suffix))
    }) else {
        return;
    };
    let Some(folder) = root
        .join(directory)
        .canonicalize()
        .ok()
        .filter(|folder| folder.starts_with(root))
    else {
        return;
    };
    if let Ok(entries) = fs::read_dir(folder) {
        for entry in entries.take(256).flatten() {
            if names.len() >= MAX_GRAPHICS {
                break;
            }
            let file = entry.file_name();
            if file.to_str().is_some_and(|file| {
                file.starts_with(prefix)
                    && file.ends_with(suffix)
                    && !file.chars().any(char::is_control)
            }) && entry.file_type().is_ok_and(|kind| kind.is_file())
                && let Some(relative) = directory.join(file).to_str()
            {
                names.insert(relative.replace('\\', "/"));
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    #[ignore = "requires an installed pdfLaTeX"]
    fn blank_source_reports_no_pages_without_an_io_error() {
        let source = concat!(
            "\\documentclass[a4paper,11pt]{article}\n",
            "\\usepackage[T1]{fontenc}\n",
            "\\usepackage{amsmath,graphicx}\n",
            "\\usepackage[margin=2.5cm]{geometry}\n",
            "\\begin{document}\n\\renewcommand{\\figurename}{Figura}\n\n\\end{document}\n"
        );
        let result = compile_latex(source, None, None, CompileOptions::default()).unwrap();
        assert!(result.pdf.is_none());
        assert!(result.detail.contains("no produjo páginas"));
        assert!(!result.log.is_empty());
    }

    #[test]
    fn selects_only_supported_header_directives_and_requires_lua_consent() {
        let source = "% !TeX program = LuaLaTeX\r\n\\documentclass{article}";
        assert_eq!(compiler(source).unwrap(), Some("lualatex"));
        assert!(
            compile_latex(source, None, None, CompileOptions::default())
                .unwrap()
                .needs_lua_consent
        );
        assert_eq!(
            compiler("% !TEX program = xelatex").unwrap(),
            Some("xelatex")
        );
        assert!(compiler("% !TeX program = cmd.exe").is_err());
        assert_eq!(
            compiler("\\documentclass{article}\n% !TEX program = xelatex").unwrap(),
            None
        );
    }

    #[test]
    fn stages_parameterized_pdf_graphics_and_reports_missing_assets() {
        let resources = tempfile::tempdir().unwrap();
        let output = tempfile::tempdir().unwrap();
        fs::create_dir(resources.path().join("brand")).unwrap();
        fs::write(resources.path().join("brand/Logo-Blue.pdf"), b"test image").unwrap();
        fs::write(resources.path().join("brand/other.pdf"), b"other image").unwrap();
        let source = r"\includegraphics{brand/Logo-#1.pdf}\includegraphics{brand/Missing.pdf}";
        assert_eq!(
            stage_graphics(source, Some(resources.path()), output.path(), true).unwrap(),
            ["brand/Missing.pdf"]
        );
        assert_eq!(
            fs::read(output.path().join("brand/Logo-Blue.pdf")).unwrap(),
            b"test image"
        );
        assert!(!output.path().join("brand/other.pdf").exists());
        assert!(
            fs::read(output.path().join("brand/Missing.pdf"))
                .unwrap()
                .starts_with(b"%PDF-")
        );
    }

    #[test]
    fn stages_more_than_128_images_passed_through_a_wrapper() {
        let output = tempfile::tempdir().unwrap();
        let mut source = String::from(
            r"\newcommand{\Photo}[2]{\begin{center}\includegraphics[height=#2]{#1}\end{center}}",
        );
        for index in 0..132 {
            source.push_str(&format!("\n\\Photo{{recursos/{index:03}.jpg}}{{8cm}}"));
        }
        source.push_str("\n\\Photo{../outside.jpg}{8cm}");
        let missing = stage_graphics(&source, None, output.path(), true).unwrap();
        assert_eq!(missing.len(), 132);
        assert!(output.path().join("recursos/131.jpg").is_file());
        assert!(!missing.iter().any(|path| path.contains("outside")));
    }

    #[test]
    fn stages_extended_size_for_the_legacy_scaffold_without_shifting_source_lines() {
        let source = r"\documentclass[a4paper,17pt]{article}
\usepackage[T1]{fontenc}
\usepackage{amsmath,graphicx}
\usepackage[margin=2.5cm]{geometry}
\begin{document}
\renewcommand{\figurename}{Figura}
Texto de prueba.
\end{document}";
        let (staged, notice) = stage_class_typography(source, "pdflatex");
        assert!(staged.starts_with(r"\documentclass[a4paper,17pt]{extarticle}"));
        assert!(staged.contains(r"\RequirePackage{lmodern}"));
        assert_eq!(staged.lines().count(), source.lines().count());
        assert!(notice.unwrap().contains("17 pt"));

        let custom = format!(
            "% Comentario\n{}",
            source.replace("a4paper,17pt]{article}", "letterpaper,\n 17pt ] {report}")
        );
        assert!(
            stage_class_typography(&custom, "xelatex")
                .0
                .contains("{extreport}")
        );
        let custom = source.replace("17pt", "16.5pt");
        assert!(
            stage_class_typography(&custom, "pdflatex")
                .0
                .contains(r"\fontsize{16.5}{19.80}")
        );
    }

    #[test]
    fn recognizes_missing_packages_only_in_compiler_errors() {
        assert_eq!(
            missing_package("! LaTeX Error: File `tikz.sty\' not found."),
            Some("tikz.sty")
        );
        assert_eq!(
            missing_package("LaTeX Warning: File `tikz.sty\' not found."),
            None
        );
        assert_eq!(
            missing_package("! LaTeX Error: File `diagram.jpg\' not found."),
            None
        );
    }

    #[test]
    #[ignore = "requires an installed LuaLaTeX and resources declared by TEXSYNC_TEST_LATEX"]
    fn compiles_a_local_lualatex_project_with_its_resources() {
        let source = std::path::PathBuf::from(
            std::env::var_os("TEXSYNC_TEST_LATEX").expect("path to a local .tex file"),
        );
        let result = compile_latex(
            &fs::read_to_string(&source).unwrap(),
            source.parent(),
            None,
            CompileOptions {
                allow_lua: true,
                ..CompileOptions::default()
            },
        )
        .unwrap();
        assert!(result.pdf.is_some(), "{}", result.detail);
        assert!(result.detail.is_empty(), "{}", result.detail);
        assert!(!result.positions.is_empty(), "expected SyncTeX positions");
        eprintln!(
            "PDF compilado: {} bytes, {} posiciones de origen",
            result.pdf.unwrap().len(),
            result.positions.len()
        );
    }

    #[test]
    #[ignore = "requires an installed pdfLaTeX with PGF and standard packages"]
    fn compiles_a_complete_document_with_multicols_and_tikz() {
        let source = r#"\documentclass[11pt]{article}
\usepackage[margin=1in]{geometry}
\usepackage{amsmath,graphicx,tikz-cd,multicol}
\begin{document}
\section*{Prueba de un documento completo}
\begin{multicols}{2}
\[
\mathcal{L}\left\{t\cos(at)\right\}
= \frac{s^2-a^2}{(s^2+a^2)^2}
\]
\begin{center}
\resizebox{0.5\linewidth}{!}{\begin{tabular}{|c|c|}\hline A&B\\\hline C&D\\\hline\end{tabular}}
\end{center}
\columnbreak
\includegraphics[width=\linewidth]{diagram.jpg}
\[
\begin{tikzcd}[column sep=1.5em,ampersand replacement=\&]
A \arrow[r, "f"] \arrow[dr, "g"'] \& B \arrow[d, "h"]\\
\& C
\end{tikzcd}
\]
\end{multicols}
\end{document}
"#;
        let result = compile_latex(source, None, None, CompileOptions::default()).unwrap();
        assert!(result.pdf.is_some(), "{}", result.detail);
        assert!(result.detail.contains("diagram.jpg"));
        assert!(
            result
                .positions
                .iter()
                .any(|position| position.page == 0 && position.line == 5)
        );
    }
}
