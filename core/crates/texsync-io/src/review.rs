use std::{
    env, fs, io,
    path::{Path, PathBuf},
    process::{Command, Stdio},
    thread,
    time::{Duration, Instant},
};

use crate::storage;

#[derive(Clone, Copy)]
pub enum LatexReviewer<'a> {
    ChkTex {
        executable: Option<&'a Path>,
    },
    Textidote {
        java: Option<&'a Path>,
        jar: &'a Path,
        language: &'a str,
    },
}

pub struct LatexNotice {
    pub line: u32,
    pub column: u32,
    pub rule: String,
    pub message: String,
}

const OUTPUT_LIMIT: u64 = 2 * 1024 * 1024;

pub fn review_latex(source: &str, reviewer: LatexReviewer<'_>) -> io::Result<Vec<LatexNotice>> {
    if source.len() > 2 * 1024 * 1024 {
        return Err(storage::invalid(
            "La revisión admite hasta 2 MB de código LaTeX.",
        ));
    }

    let dir = tempfile::tempdir()?;
    let input = dir.path().join("documento.tex");
    fs::write(&input, source)?;
    let mut command = match reviewer {
        LatexReviewer::ChkTex { executable } => {
            let binary = resolve_executable(executable, "chktex")?;
            let mut command = Command::new(&binary);
            if let Some(config) = binary
                .ancestors()
                .nth(3)
                .map(|root| root.join("texmf-dist/chktex/chktexrc"))
                .filter(|path| path.is_file())
            {
                command.arg("-l").arg(config);
            }
            command.args(["-q", "-I0", "-v0", "-s", "|", "documento.tex"]);
            command
        }
        LatexReviewer::Textidote {
            java,
            jar,
            language,
        } => {
            if !matches!(language, "es" | "en") {
                return Err(storage::invalid("Elige español o inglés para TeXtidote."));
            }
            if !jar.is_absolute()
                || !jar
                    .extension()
                    .is_some_and(|ext| ext.eq_ignore_ascii_case("jar"))
                || !jar.is_file()
            {
                return Err(storage::invalid("Selecciona el archivo JAR de TeXtidote."));
            }
            if source.contains(r"\input")
                || source.contains(r"\include")
                    && source
                        .split(r"\include")
                        .skip(1)
                        .any(|tail| !tail.starts_with("graphics"))
                || source.lines().any(|line| {
                    line.trim_start().starts_with("%!") && line.to_ascii_lowercase().contains("tex")
                })
            {
                return Err(storage::invalid(
                    "TeXtidote revisa un archivo principal sin instrucciones para abrir otros archivos.",
                ));
            }
            let mut command = Command::new(resolve_executable(java, "java")?);
            command
                .env_remove("JAVA_TOOL_OPTIONS")
                .env_remove("_JAVA_OPTIONS")
                .env_remove("JDK_JAVA_OPTIONS")
                .args(["-Dfile.encoding=UTF-8", "-jar"])
                .arg(jar)
                .args([
                    "--no-config",
                    "--encoding",
                    "utf-8",
                    "--output",
                    "singleline",
                    "--no-color",
                    "--check",
                    language,
                    "documento.tex",
                ]);
            command
        }
    };

    let log = dir.path().join("salida");
    let errors = dir.path().join("errores");
    command
        .current_dir(dir.path())
        .stdin(Stdio::null())
        .stdout(fs::File::create(&log)?)
        .stderr(fs::File::create(&errors)?);
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt as _;
        command.creation_flags(0x0800_0000);
    }
    let mut child = command.spawn()?;
    let started = Instant::now();
    let status = loop {
        if let Some(status) = child.try_wait()? {
            break status;
        }
        if started.elapsed() > Duration::from_secs(35)
            || [&log, &errors]
                .into_iter()
                .any(|file| fs::metadata(file).is_ok_and(|m| m.len() > OUTPUT_LIMIT))
        {
            let _ = child.kill();
            let _ = child.wait();
            return Err(io::Error::other(
                "La revisión excedió el tiempo o el tamaño de salida permitido.",
            ));
        }
        thread::sleep(Duration::from_millis(25));
    };
    let output = read_report(&log)?;
    let parse = match reviewer {
        LatexReviewer::ChkTex { .. } => parse_chktex,
        LatexReviewer::Textidote { .. } => parse_textidote,
    };
    let mut notices: Vec<_> = output.lines().filter_map(parse).take(500).collect();
    if matches!(reviewer, LatexReviewer::ChkTex { .. }) {
        let lines: Vec<_> = source.lines().collect();
        for notice in &mut notices {
            if let Some(line) = notice
                .line
                .checked_sub(1)
                .and_then(|index| lines.get(index as usize))
            {
                notice.column = utf16_column(line, notice.column);
            }
        }
    }
    let accepted_status = status.success()
        || matches!(reviewer, LatexReviewer::ChkTex { .. })
            && matches!(status.code(), Some(1 | 2))
            && !notices.is_empty();
    if !accepted_status || notices.is_empty() && !output.trim().is_empty() {
        let error = read_report(&errors)?;
        let detail = error
            .lines()
            .chain(output.lines())
            .find(|line| !line.trim().is_empty())
            .unwrap_or("");
        return Err(io::Error::other(format!(
            "El revisor no devolvió un resultado válido. {}",
            detail.chars().take(250).collect::<String>()
        )));
    }
    Ok(notices)
}

fn utf16_column(line: &str, column: u32) -> u32 {
    let offset = column.saturating_sub(1) as usize;
    let units = line
        .char_indices()
        .take_while(|(start, _)| *start < offset)
        .map(|(_, value)| value.len_utf16())
        .sum::<usize>();
    units as u32 + 1
}

fn read_report(path: &Path) -> io::Result<String> {
    if fs::metadata(path)?.len() > OUTPUT_LIMIT {
        return Err(io::Error::other("La salida de revisión superó 2 MB."));
    }
    Ok(String::from_utf8_lossy(&fs::read(path)?).into_owned())
}

fn resolve_executable(selected: Option<&Path>, name: &str) -> io::Result<PathBuf> {
    let file = if cfg!(windows) {
        format!("{name}.exe")
    } else {
        name.to_owned()
    };
    if let Some(path) = selected {
        if path.is_absolute()
            && path.is_file()
            && path
                .file_name()
                .is_some_and(|part| part.eq_ignore_ascii_case(&file))
        {
            return Ok(path.to_owned());
        }
        return Err(storage::invalid(
            "La ruta elegida no corresponde al ejecutable del revisor.",
        ));
    }
    let path = env::var_os("PATH").unwrap_or_default();
    let from_path = env::split_paths(&path)
        .filter(|dir| dir.is_absolute())
        .map(|dir| dir.join(&file));
    let tinytex = (name == "chktex" && cfg!(windows))
        .then(|| {
            env::var_os("APPDATA")
                .map(PathBuf::from)
                .map(|dir| dir.join("TinyTeX/bin/windows").join(&file))
        })
        .flatten();
    from_path
        .chain(tinytex)
        .find(|path| path.is_file())
        .ok_or_else(|| io::Error::new(io::ErrorKind::NotFound, format!("No se encontró {file}.")))
}

fn parse_chktex(row: &str) -> Option<LatexNotice> {
    let mut fields = row.splitn(5, '|');
    fields.next()?;
    let line = fields.next()?.trim().parse().ok()?;
    let column = fields.next()?.trim().parse().ok()?;
    Some(LatexNotice {
        line,
        column,
        rule: fields.next()?.trim().to_owned(),
        message: fields.next()?.trim().to_owned(),
    })
}

fn parse_textidote(row: &str) -> Option<LatexNotice> {
    let (location, message) = row.split_once("): ")?;
    let location = location.rsplit_once('(')?.1;
    let (line, column) = if location == "?" {
        (0, 0)
    } else {
        let (line, column) = location.strip_prefix('L')?.split_once('C')?;
        (line.parse().ok()?, column.split('-').next()?.parse().ok()?)
    };
    Some(LatexNotice {
        line,
        column,
        rule: String::new(),
        message: message.to_owned(),
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_both_reviewers_and_preserves_unmapped_grammar_warnings() {
        let chk = parse_chktex("documento.tex|4|10|8|Wrong length of dash.").unwrap();
        assert_eq!((chk.line, chk.column, chk.rule.as_str()), (4, 10, "8"));
        assert_eq!(utf16_column("áéí \\LaTeX prueba.", 14), 11);
        let grammar =
            parse_textidote("documento.tex(L12C3-L12C5): Verifica la concordancia.").unwrap();
        assert_eq!((grammar.line, grammar.column), (12, 3));
        assert_eq!(
            parse_textidote("documento.tex(?): Revisa el texto.")
                .unwrap()
                .line,
            0
        );
        assert!(parse_textidote("error: archivo inválido").is_none());
    }
}
