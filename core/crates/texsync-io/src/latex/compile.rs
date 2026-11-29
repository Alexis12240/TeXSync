use std::fs::{self, File};
use std::io::{self, Read};
use std::path::{Component, Path, PathBuf};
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
}

pub fn compile_latex(
    source: &str,
    resources: Option<&Path>,
    output: Option<&Path>,
) -> io::Result<Compilation> {
    if source.len() > MAX_TEX {
        return Err(invalid("El código supera el límite de compilación."));
    }

    let work = tempfile::tempdir()?;
    let root = work.path();
    let main = root.join("documento-externo.tex");
    fs::write(&main, source)?;
    if source.contains("tikz-cd") {
        stage_tikz_cd(root)?;
    }
    let missing = stage_graphics(source, resources, root, true)?;
    let engine = std::env::var_os("APPDATA")
        .map(PathBuf::from)
        .map(|directory| {
            directory
                .join("TinyTeX")
                .join("bin")
                .join("windows")
                .join("pdflatex.exe")
        })
        .filter(|path| path.is_file())
        .unwrap_or_else(|| {
            PathBuf::from(if cfg!(windows) {
                "pdflatex.exe"
            } else {
                "pdflatex"
            })
        });
    let transcript = root.join("consola.txt");
    let stdout = File::create(&transcript)?;
    let mut command = Command::new(engine);
    command
        .current_dir(root)
        .args([
            "-no-shell-escape",
            "-no-parse-first-line",
            "-interaction=nonstopmode",
            "-halt-on-error",
            "-file-line-error",
            "documento-externo.tex",
        ])
        .env("openin_any", "p")
        .env("openout_any", "p")
        .env("TEXMFHOME", root)
        .env("TEXINPUTS", if cfg!(windows) { ".;" } else { ".:" })
        .env("MKTEXPK", "0")
        .env("MKTEXTFM", "0")
        .env("MKTEXFMT", "0")
        .stdin(Stdio::null())
        .stderr(stdout.try_clone()?)
        .stdout(stdout);
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        command.creation_flags(0x08000000);
    }
    let mut process = match command.spawn() {
        Ok(process) => process,
        Err(error) if error.kind() == io::ErrorKind::NotFound => {
            return Ok(Compilation {
                pdf: None,
                detail: "No se encontró pdfLaTeX en el equipo.".into(),
            });
        }
        Err(error) => return Err(error),
    };
    let started = Instant::now();
    let status = loop {
        if let Some(status) = process.try_wait()? {
            break status;
        }
        if started.elapsed() > Duration::from_secs(18) {
            let _ = process.kill();
            let _ = process.wait();
            return Ok(Compilation {
                pdf: None,
                detail: "La compilación de LaTeX superó el tiempo disponible.".into(),
            });
        }
        thread::sleep(Duration::from_millis(35));
    };
    if !status.success() {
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
        return Ok(Compilation { pdf: None, detail });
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
    Ok(Compilation {
        pdf: Some(pdf),
        detail,
    })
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
    }
}
