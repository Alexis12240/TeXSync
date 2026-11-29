use std::fs;
use std::io;
use std::path::Path;
use std::process::{Command, Stdio};

use sha2::{Digest, Sha256};

const BASE: &str =
    "https://raw.githubusercontent.com/google/fonts/5026800714d07231937d92eb4cceabf06e05d74e/ofl";
const LICENSE_DIGEST: &str = "7e6b2818edbd8f6a01ae80641cc8f16a51080d08fb4e532be3a0b6f74adb07da";

pub fn download_font(family: &str, cache: &Path) -> io::Result<()> {
    let (directory, file, digest) = match family {
        "IBM Plex Mono" => (
            "ibmplexmono",
            "IBMPlexMono-Regular.ttf",
            "6a3412f058c7d8dfd9170c41e85ade48e5156ecb89356110ca57a0a27734af46",
        ),
        "IBM Plex Serif" => (
            "ibmplexserif",
            "IBMPlexSerif-Regular.ttf",
            "e882efa9c41949a528ac2369079ec5ef050c1c996bbd0bacce3c3326d44cf80d",
        ),
        _ => {
            return Err(io::Error::new(
                io::ErrorKind::InvalidInput,
                "font is outside the catalog",
            ));
        }
    };
    if !cache.is_absolute() {
        return Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "expected an absolute font cache path",
        ));
    }
    fs::create_dir_all(cache)?;
    cache_file(
        &format!("{BASE}/{directory}/OFL.txt"),
        &cache.join("IBM-Plex-OFL.txt"),
        LICENSE_DIGEST,
    )?;
    cache_file(
        &format!("{BASE}/{directory}/{file}"),
        &cache.join(file),
        digest,
    )
}

fn cache_file(url: &str, path: &Path, digest: &str) -> io::Result<()> {
    let matches = |candidate: &Path| -> bool {
        fs::metadata(candidate)
            .is_ok_and(|metadata| metadata.is_file() && metadata.len() < 2 * 1024 * 1024)
            && fs::read(candidate).is_ok_and(|bytes| hex::encode(Sha256::digest(&bytes)) == digest)
    };
    if matches(path) {
        return Ok(());
    }

    let pending = tempfile::NamedTempFile::new_in(path.parent().expect("cache file has a parent"))?;
    let mut curl = system_curl()?;
    let status = curl
        .args([
            "--disable",
            "--proto",
            "=https",
            "--fail",
            "--silent",
            "--connect-timeout",
            "8",
            "--max-time",
            "25",
            "--max-filesize",
            "2097152",
            "--output",
        ])
        .arg(pending.path())
        .arg(url)
        .stdin(Stdio::null())
        .stderr(Stdio::null())
        .status()?;
    if !status.success() || !matches(pending.path()) {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "the font download did not match its catalog signature",
        ));
    }
    pending.as_file().sync_all()?;
    pending.persist(path).map_err(|error| error.error)?;
    Ok(())
}

#[cfg(windows)]
fn system_curl() -> io::Result<Command> {
    use std::os::windows::process::CommandExt;
    let root = std::env::var_os("SystemRoot")
        .ok_or_else(|| io::Error::other("SystemRoot is unavailable"))?;
    let mut command = Command::new(Path::new(&root).join("System32").join("curl.exe"));
    command.creation_flags(0x08000000);
    Ok(command)
}

#[cfg(not(windows))]
fn system_curl() -> io::Result<Command> {
    Ok(Command::new("curl"))
}
