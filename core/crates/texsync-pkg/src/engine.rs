use std::fs::{self, File, OpenOptions};
use std::io;
#[cfg(windows)]
use std::io::Read;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::thread;
use std::time::{Duration, Instant};

#[cfg(windows)]
use sha2::{Digest, Sha256};

#[cfg(windows)]
const BUNDLE: &str = "https://github.com/rstudio/tinytex-releases/releases/download/v2026.11/TinyTeX-1-windows-v2026.11.exe";
#[cfg(windows)]
const DIGEST: &str = "375e8adec0177cd9ec6a1f8c76efe0c22b1a0c260e76a00386bcea52d88e5354";

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum EngineStatus {
    Missing,
    Managed,
    Existing,
}

pub fn engine_status() -> EngineStatus {
    match locate("pdflatex") {
        Some((_, status)) => status,
        None => EngineStatus::Missing,
    }
}

pub fn latex_package_tree() -> Option<PathBuf> {
    Some(engine_directory().ok()?.parent()?.join("texmf"))
}

pub fn can_install_latex_packages() -> bool {
    locate("pdflatex")
        .and_then(|(engine, _)| texlive_root(&engine))
        .is_some()
}

fn texlive_root(engine: &Path) -> Option<PathBuf> {
    let root = engine.parent()?.parent()?.parent()?;
    (root.join("texmf-dist/scripts/texlive/tlmgr.pl").is_file()
        && root.join("tlpkg/tlperl/bin/perl.exe").is_file())
    .then(|| root.to_owned())
}

pub fn latex_engine(program: &str) -> Option<PathBuf> {
    locate(program).map(|(path, _)| path)
}

fn locate(program: &str) -> Option<(PathBuf, EngineStatus)> {
    let name = if cfg!(windows) {
        format!("{program}.exe")
    } else {
        program.to_owned()
    };
    let managed = engine_directory()
        .ok()
        .map(|path| path.join("bin/windows").join(&name));
    let existing = std::env::var_os("APPDATA")
        .map(|root| PathBuf::from(root).join("TinyTeX/bin/windows").join(&name));
    resolve_engine(
        managed,
        existing,
        &name,
        std::env::var_os("PATH").as_deref(),
    )
}

fn resolve_engine(
    managed: Option<PathBuf>,
    existing: Option<PathBuf>,
    name: &str,
    path: Option<&std::ffi::OsStr>,
) -> Option<(PathBuf, EngineStatus)> {
    [
        (managed, EngineStatus::Managed),
        (existing, EngineStatus::Existing),
    ]
    .into_iter()
    .find_map(|(candidate, status)| candidate.filter(|p| p.is_file()).map(|p| (p, status)))
    .or_else(|| {
        std::env::split_paths(path?)
            .filter(|dir| dir.is_absolute())
            .map(|dir| dir.join(name))
            .find(|p| p.is_file())
            .map(|p| (p, EngineStatus::Existing))
    })
}

fn engine_directory() -> io::Result<PathBuf> {
    let root = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .filter(|path| path.is_absolute())
        .ok_or_else(|| io::Error::other("No se encontró la carpeta local de TeXSync."))?;
    Ok(root.join("TeXSync/latex/TinyTeX"))
}

#[cfg(windows)]
pub fn install_engine() -> io::Result<EngineStatus> {
    let destination = engine_directory()?;
    let parent = destination.parent().expect("engine has a parent");
    let _lock = package_lock(parent)?;
    let status = engine_status();
    if status != EngineStatus::Missing {
        return Ok(status);
    }
    if destination.exists() {
        return Err(io::Error::other(
            "La carpeta del motor existe y no se puede usar. Revisa la instalación local de TeXSync.",
        ));
    }
    let staging = tempfile::tempdir_in(parent)?;
    let archive = staging.path().join("tinytex.exe");
    let mut curl = crate::fonts::system_curl()?;
    curl.args([
        "--disable",
        "--proto",
        "=https",
        "--proto-redir",
        "=https",
        "--location",
        "--fail",
        "--silent",
        "--connect-timeout",
        "12",
        "--max-filesize",
        "80000000",
        "--output",
    ])
    .arg(&archive)
    .arg(BUNDLE);
    run(
        &mut curl,
        Duration::from_secs(600),
        "No se pudo descargar el motor LaTeX. Revisa tu conexión y vuelve a intentar.",
    )?;
    let mut file = File::open(&archive)?;
    let mut digest = Sha256::new();
    let mut chunk = [0; 32 * 1024];
    loop {
        let length = file.read(&mut chunk)?;
        if length == 0 {
            break;
        }
        digest.update(&chunk[..length]);
    }
    if hex::encode(digest.finalize()) != DIGEST {
        return Err(io::Error::other(
            "La descarga no coincide con la versión verificada de TinyTeX.",
        ));
    }
    drop(file);

    let mut extract = hidden_command(&archive);
    extract.arg("-y").current_dir(staging.path());
    run(
        &mut extract,
        Duration::from_secs(180),
        "No se pudo preparar el motor LaTeX.",
    )?;
    let prepared = staging.path().join("TinyTeX");
    let mut probe = hidden_command(&prepared.join("bin/windows/pdflatex.exe"));
    probe.arg("--version");
    run(
        &mut probe,
        Duration::from_secs(10),
        "El motor LaTeX no pudo iniciarse.",
    )?;
    fs::rename(prepared, destination)?;
    Ok(EngineStatus::Managed)
}

#[cfg(not(windows))]
pub fn install_engine() -> io::Result<EngineStatus> {
    Err(io::Error::new(
        io::ErrorKind::Unsupported,
        "La instalación integrada está disponible para Windows.",
    ))
}

pub fn package_for_missing_file(filename: &str) -> Option<&'static str> {
    match filename {
        "tikz.sty" | "pgf.sty" | "pgfcore.sty" => Some("pgf"),
        "booktabs.sty" => Some("booktabs"),
        "xurl.sty" => Some("xurl"),
        "extarticle.cls" | "extreport.cls" | "extbook.cls" => Some("extsizes"),
        "lmodern.sty" => Some("lm"),
        "siunitx.sty" => Some("siunitx"),
        "enumitem.sty" => Some("enumitem"),
        "mathtools.sty" => Some("mathtools"),
        "biblatex.sty" => Some("biblatex"),
        "csquotes.sty" => Some("csquotes"),
        "multirow.sty" => Some("multirow"),
        "colortbl.sty" => Some("colortbl"),
        "needspace.sty" => Some("needspace"),
        "ragged2e.sty" => Some("ragged2e"),
        "tcolorbox.sty" => Some("tcolorbox"),
        "lastpage.sty" => Some("lastpage"),
        "fontspec.sty" => Some("fontspec"),
        "bookmark.sty" => Some("bookmark"),
        "subcaption.sty" => Some("caption"),
        "cleveref.sty" => Some("cleveref"),
        "beamer.cls" => Some("beamer"),
        _ => None,
    }
}

pub fn install_package(filename: &str) -> io::Result<()> {
    let package = package_for_missing_file(filename).ok_or_else(|| {
        io::Error::new(
            io::ErrorKind::InvalidInput,
            "Este paquete aún no está en el catálogo de TeXSync.",
        )
    })?;
    let destination = engine_directory()?;
    let _lock = package_lock(destination.parent().expect("engine has a parent"))?;
    let (engine, status) =
        locate("pdflatex").ok_or_else(|| io::Error::other("Instala primero un motor LaTeX."))?;
    let root = texlive_root(&engine).ok_or_else(|| {
        io::Error::other("Agrega los paquetes desde el administrador de tu instalación LaTeX.")
    })?;
    let binaries = engine.parent().expect("engine has a directory").to_owned();
    let perl = root.join("tlpkg/tlperl");
    let current_path = std::env::var_os("PATH").unwrap_or_default();
    let path = std::env::join_paths(
        [binaries, perl.join("bin")]
            .into_iter()
            .chain(std::env::split_paths(&current_path).filter(|path| path.is_absolute())),
    )
    .map_err(io::Error::other)?;
    let manager = || {
        let mut command = hidden_command(&perl.join("bin/perl.exe"));
        command
            .arg(root.join("texmf-dist/scripts/texlive/tlmgr.pl"))
            .env("PATH", &path)
            .env("PERL5LIB", perl.join("lib"))
            .current_dir(&root);
        command
    };
    let mut command = manager();
    if status == EngineStatus::Existing {
        let tree = latex_package_tree()
            .ok_or_else(|| io::Error::other("No se encontró la carpeta de paquetes de TeXSync."))?;
        let user_tree = tree.to_string_lossy().replace('\\', "/");
        let private_state = tree.join("cache");
        fs::create_dir_all(&private_state)?;
        command.env("TEXMFVAR", &private_state);
        if !tree.join("tlpkg/texlive.tlpdb").is_file() {
            run(
                manager()
                    .args(["--usermode", "--usertree"])
                    .arg(&user_tree)
                    .arg("init-usertree"),
                Duration::from_secs(40),
                "No se pudo preparar la carpeta de paquetes de TeXSync.",
            )?;
        }
        command.args(["--usermode", "--usertree"]).arg(user_tree);
    }
    command.args([
        "--repository",
        "https://tlnet.yihui.org",
        "--verify-repo=main",
        "install",
        package,
    ]);
    run(
        &mut command,
        Duration::from_secs(240),
        "No se pudo agregar el paquete. Comprueba tu conexión y que el repositorio siga disponible para esta versión de LaTeX.",
    )
}

fn package_lock(parent: &Path) -> io::Result<File> {
    fs::create_dir_all(parent)?;
    let file = OpenOptions::new()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(parent.join("install.lock"))?;
    file.try_lock()
        .map_err(|_| io::Error::other("Ya hay una instalación en curso."))?;
    Ok(file)
}

fn hidden_command(executable: &Path) -> Command {
    let mut command = Command::new(executable);
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        command.creation_flags(0x08000000);
    }
    command
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    command
}

fn run(command: &mut Command, timeout: Duration, message: &str) -> io::Result<()> {
    let started = Instant::now();
    let mut process = command.spawn().map_err(|_| io::Error::other(message))?;
    loop {
        if let Some(status) = process.try_wait()? {
            return if status.success() {
                Ok(())
            } else {
                Err(io::Error::other(message))
            };
        }
        if started.elapsed() >= timeout {
            let _ = process.kill();
            let _ = process.wait();
            return Err(io::Error::new(io::ErrorKind::TimedOut, message));
        }
        thread::sleep(Duration::from_millis(100));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn chooses_an_existing_engine_without_needing_a_managed_installation() {
        let folder = tempfile::tempdir().unwrap();
        let found = folder.path().join("pdflatex.exe");
        let requested = folder.path().join("managed.exe");
        fs::write(&found, []).unwrap();
        let (path, status) = resolve_engine(
            Some(requested),
            None,
            "pdflatex.exe",
            Some(folder.path().as_os_str()),
        )
        .unwrap();
        assert!(status == EngineStatus::Existing);
        assert_eq!(path, found);
        assert!(resolve_engine(None, None, "pdflatex.exe", None).is_none());
    }

    #[test]
    fn maps_only_exact_supported_package_files() {
        assert_eq!(package_for_missing_file("tikz.sty"), Some("pgf"));
        assert!(package_for_missing_file("other/tikz.sty").is_none());
        assert!(package_for_missing_file("tikz.sty --repository=evil").is_none());
    }
}
