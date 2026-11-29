use std::fs;
use std::io;
use std::path::Path;
use std::process::{Command, Stdio};

use sha2::{Digest, Sha256};

const BASE: &str =
    "https://raw.githubusercontent.com/google/fonts/5026800714d07231937d92eb4cceabf06e05d74e/ofl";
const LICENSE_DIGEST: &str = "7e6b2818edbd8f6a01ae80641cc8f16a51080d08fb4e532be3a0b6f74adb07da";

pub fn download_font(family: &str, cache: &Path) -> io::Result<()> {
    let (directory, asset, file, digest, license, license_digest) = match family {
        "IBM Plex Mono" => (
            "ibmplexmono",
            "IBMPlexMono-Regular.ttf",
            "IBMPlexMono-Regular.ttf",
            "6a3412f058c7d8dfd9170c41e85ade48e5156ecb89356110ca57a0a27734af46",
            "IBM-Plex-OFL.txt",
            LICENSE_DIGEST,
        ),
        "IBM Plex Serif" => (
            "ibmplexserif",
            "IBMPlexSerif-Regular.ttf",
            "IBMPlexSerif-Regular.ttf",
            "e882efa9c41949a528ac2369079ec5ef050c1c996bbd0bacce3c3326d44cf80d",
            "IBM-Plex-OFL.txt",
            LICENSE_DIGEST,
        ),
        "Fira Code" => (
            "firacode",
            "FiraCode%5Bwght%5D.ttf",
            "FiraCode.ttf",
            "9335b082b3c7850d98a64b584f3417f65355f3471278bb5eeb8c6c0e8657aeeb",
            "Fira-Code-OFL.txt",
            "926041dac670e6922505e35ac1661a4e8d20f1ffeabbbcb5edb5544370702369",
        ),
        "Inconsolata" => (
            "inconsolata",
            "Inconsolata%5Bwdth,wght%5D.ttf",
            "Inconsolata.ttf",
            "23ded25b447074d00659392bf9b1123d89df55cb07b0ad9bfef3366d199b5fcb",
            "Inconsolata-OFL.txt",
            "29bd0cfd0fb2a45f9b057c834a057724bae1f63b525a8ac83d3e7525706d9f80",
        ),
        "Libre Baskerville" => (
            "librebaskerville",
            "LibreBaskerville%5Bwght%5D.ttf",
            "LibreBaskerville.ttf",
            "05a95421961341c5b2556285e8415df9db27dab4f4abe22b446b3c6a8b916c5d",
            "Libre-Baskerville-OFL.txt",
            "3624eddd4c8f8a908130a417ae7cd089c9da69899c4e0ca1a5217d0a6fae16fd",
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
        &cache.join(license),
        license_digest,
    )?;
    cache_file(
        &format!("{BASE}/{directory}/{asset}"),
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
pub(super) fn system_curl() -> io::Result<Command> {
    use std::os::windows::process::CommandExt;
    let root = std::env::var_os("SystemRoot")
        .ok_or_else(|| io::Error::other("SystemRoot is unavailable"))?;
    let mut command = Command::new(Path::new(&root).join("System32").join("curl.exe"));
    command.creation_flags(0x08000000);
    Ok(command)
}

#[cfg(not(windows))]
pub(super) fn system_curl() -> io::Result<Command> {
    Ok(Command::new("curl"))
}
