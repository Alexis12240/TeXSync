use std::fs::{self, File};
use std::io::{self, Read};
use std::path::{Component, Path};
use std::process::{Command, Stdio};
use std::thread;
use std::time::{Duration, Instant};

use image::{Rgb, RgbImage};

use crate::storage::{invalid, save_atomic};

const MAX_TEX: usize = 4 * 1024 * 1024;
const MAX_PDF: usize = 32 * 1024 * 1024;

pub struct Compilation {
    pub pdf: Option<Vec<u8>>,
    pub detail: String,
    pub positions: Vec<SourcePosition>,
    pub package_file: Option<String>,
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
            positions: Vec::new(),
            package_file: None,
        }
    }
}

pub fn compile_latex(
    source: &str,
    resources: Option<&Path>,
    output: Option<&Path>,
) -> io::Result<Compilation> {
    if source.len() > MAX_TEX {
        return Err(invalid("El código supera el límite de compilación."));
    }

    let Some(engine) = texsync_pkg::latex_engine() else {
        return Ok(Compilation::failure(
            "Instala un motor LaTeX para compilar esta fuente.",
        ));
    };
    let work = tempfile::tempdir()?;
    let root = work.path();
    let main = root.join("documento-externo.tex");
    fs::write(&main, source)?;
    if source.contains("tikz-cd") {
        stage_tikz_cd(root)?;
    }
    let missing = stage_graphics(source, resources, root, true)?;
    let transcript = root.join("consola.txt");
    let mut command = Command::new(engine);
    command
        .current_dir(root)
        .args([
            "-no-shell-escape",
            "-no-parse-first-line",
            "-interaction=nonstopmode",
            "-halt-on-error",
            "-file-line-error",
            "-synctex=-1",
            "documento-externo.tex",
        ])
        .env("openin_any", "p")
        .env("openout_any", "p")
        .env("TEXMFHOME", root)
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
    let passes = if source.contains(r"\bibitem{") && source.contains(r"\cite{") {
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
                return Ok(Compilation::failure(
                    "No se encontró pdfLaTeX en el equipo.",
                ));
            }
            Err(error) => return Err(error),
        };
        let status = loop {
            if let Some(status) = process.try_wait()? {
                break status;
            }
            if started.elapsed() > Duration::from_secs(18) {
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
        File::open(transcript)?
            .take(128 * 1024)
            .read_to_end(&mut log)?;
        let text = String::from_utf8_lossy(&log);
        let detail = text
            .lines()
            .find(|line| line.contains("LaTeX Error:"))
            .or_else(|| {
                text.lines()
                    .find(|line| line.starts_with("! ") || line.contains("documento-externo.tex:"))
            })
            .unwrap_or("pdfLaTeX no pudo compilar el documento.")
            .trim_start_matches("./")
            .replace("documento-externo.tex:", "Línea ");
        let mut result = Compilation::failure(detail);
        result.package_file = missing_package(&text).map(str::to_owned);
        return Ok(result);
    }
    let mut pdf = Vec::new();
    File::open(root.join("documento-externo.pdf"))?
        .take((MAX_PDF + 1) as u64)
        .read_to_end(&mut pdf)?;
    if pdf.len() > MAX_PDF || !pdf.starts_with(b"%PDF-") {
        return Err(invalid(
            "pdfLaTeX produjo un PDF inválido o demasiado grande.",
        ));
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
    let detail = if missing.is_empty() {
        String::new()
    } else {
        format!("Imagen de sustitución: {}.", missing.join(", "))
    };
    let positions = if output.is_none() {
        source_positions(&root.join("documento-externo.synctex"), source)
    } else {
        Vec::new()
    };
    Ok(Compilation {
        pdf: Some(pdf),
        detail,
        positions,
        package_file: None,
    })
}

fn missing_package(log: &str) -> Option<&str> {
    log.lines()
        .filter_map(|line| {
            let (_, rest) = line.split_once("LaTeX Error: File \x60")?;
            rest.split_once("' not found").map(|(file, _)| file)
        })
        .find(|file| texsync_pkg::package_for_missing_file(file).is_some())
}

fn source_positions(path: &Path, source: &str) -> Vec<SourcePosition> {
    let mut sync = String::new();
    let Ok(file) = File::open(path) else {
        return Vec::new();
    };
    if file
        .take(16 * 1024 * 1024)
        .read_to_string(&mut sync)
        .is_err()
    {
        return Vec::new();
    }
    let mut page = 0;
    let mut positions = Vec::new();
    let max_line = source.lines().count() as u32;
    // SyncTeX positions are in TeX scaled points. Windows PDF presents geometry in DIPs.
    const DIP_PER_SP: f32 = 96.0 / (72.27 * 65536.0);
    for entry in sync.lines() {
        if let Some(number) = entry.strip_prefix('{') {
            page = number.parse::<u32>().unwrap_or_default();
        }
        if entry.starts_with('}') {
            page = 0;
        }
        if page == 0 {
            continue;
        }
        let Some((location, coords)) = entry
            .strip_prefix("x1,")
            .and_then(|entry| entry.split_once(':'))
        else {
            continue;
        };
        let Some(line) = location
            .split(',')
            .next()
            .and_then(|value| value.parse::<u32>().ok())
            .filter(|line| (1..=max_line).contains(line))
        else {
            continue;
        };
        let mut coords = coords.split(',');
        let (Some(x), Some(y)) = (
            coords.next().and_then(|x| x.parse::<i32>().ok()),
            coords.next().and_then(|y| y.parse::<i32>().ok()),
        ) else {
            continue;
        };
        positions.push(SourcePosition {
            page: page - 1,
            line,
            x: x as f32 * DIP_PER_SP,
            y: y as f32 * DIP_PER_SP,
        });
        if positions.len() == 120_000 {
            break;
        }
    }
    positions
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

pub(crate) fn copy_source_graphics(
    source: &str,
    resources: Option<&Path>,
    destination: &Path,
) -> io::Result<()> {
    if resources.is_some() {
        stage_graphics(source, resources, destination, false)?;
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
    for (index, next) in source.match_indices(r"\includegraphics").take(128) {
        let offset = index + next.len();
        let mut rest = source[offset..].trim_start();
        if let Some(options) = rest.strip_prefix('[') {
            let Some((_, after)) = options.split_once(']') else {
                continue;
            };
            rest = after.trim_start();
        }
        let Some((name, _)) = rest.strip_prefix('{').and_then(|rest| rest.split_once('}')) else {
            continue;
        };
        let relative = Path::new(name);
        if !relative
            .components()
            .all(|part| matches!(part, Component::Normal(_)))
            || !relative.extension().is_some_and(|extension| {
                ["png", "jpg", "jpeg", "pdf"]
                    .iter()
                    .any(|known| extension.eq_ignore_ascii_case(known))
            })
        {
            continue;
        }
        if name.contains(':') || name.chars().any(char::is_control) {
            continue;
        }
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
        } else if substitute
            && !relative
                .extension()
                .expect("validated extension")
                .eq_ignore_ascii_case("pdf")
        {
            let image = RgbImage::from_fn(640, 420, |x, y| {
                if x < 3 || y < 3 || x > 636 || y > 416 || (x / 20 + y / 20) % 2 == 0 {
                    Rgb([223, 227, 232])
                } else {
                    Rgb([242, 244, 246])
                }
            });
            image.save(target).map_err(invalid)?;
            missing.push(name.to_owned());
        }
    }
    Ok(missing)
}

#[cfg(test)]
mod tests {
    use super::*;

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
        let result = compile_latex(source, None, None).unwrap();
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
