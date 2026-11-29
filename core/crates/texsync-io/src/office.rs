use std::fs::File;
use std::io::{self, Read, Seek, Write};
use std::path::Path;

use roxmltree::{Document, Node, ParsingOptions};
use zip::write::SimpleFileOptions;
use zip::{CompressionMethod, ZipArchive, ZipWriter};

pub(super) const REL_NS: &str = "http://schemas.openxmlformats.org/package/2006/relationships";
pub(super) const CONTENT_NS: &str = "http://schemas.openxmlformats.org/package/2006/content-types";
pub(super) const OFFICE_REL_NS: &str =
    "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
pub(super) const STRICT_OFFICE_REL_NS: &str =
    "http://purl.oclc.org/ooxml/officeDocument/relationships";
pub(super) const OFFICE_DOCUMENT_REL: &str =
    "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
const STRICT_OFFICE_DOCUMENT_REL: &str =
    "http://purl.oclc.org/ooxml/officeDocument/relationships/officeDocument";
const MAX_PACKAGE_BYTES: u64 = 128 * 1024 * 1024;
pub(super) const MAX_XML_BYTES: u64 = 16 * 1024 * 1024;

pub(super) fn save_package(
    path: &Path,
    write: impl FnOnce(&mut File) -> io::Result<()>,
) -> io::Result<()> {
    let parent = path
        .parent()
        .ok_or_else(|| invalid("invalid destination directory"))?;
    let mut file = tempfile::NamedTempFile::new_in(parent)?;
    write(file.as_file_mut())?;
    file.as_file().sync_all()?;
    file.persist(path).map_err(|err| err.error)?;
    Ok(())
}

pub(super) fn write_part(
    archive: &mut ZipWriter<impl Write + Seek>,
    name: &str,
    content: &str,
) -> io::Result<()> {
    let options = SimpleFileOptions::default().compression_method(CompressionMethod::Deflated);
    archive.start_file(name, options).map_err(zip_error)?;
    archive.write_all(content.as_bytes())
}

pub(super) fn push_xml_char(output: &mut String, character: char) -> io::Result<()> {
    match character {
        '&' => output.push_str("&amp;"),
        '<' => output.push_str("&lt;"),
        '>' => output.push_str("&gt;"),
        '\t' => output.push_str("&#9;"),
        '\u{20}'..='\u{d7ff}' | '\u{e000}'..='\u{fffd}' | '\u{10000}'..='\u{10ffff}' => {
            output.push(character);
        }
        _ => {
            return Err(invalid(
                "document contains a character not permitted in Office XML",
            ));
        }
    }
    Ok(())
}

pub(super) fn open_package(path: &Path) -> io::Result<File> {
    let file = File::open(path)?;
    if file.metadata()?.len() > MAX_PACKAGE_BYTES {
        return Err(invalid("Office file exceeds the package limit"));
    }
    Ok(file)
}

pub(super) fn main_part(
    archive: &mut ZipArchive<impl Read + Seek>,
    content_type: &str,
) -> io::Result<String> {
    let relationships = read_xml_part(archive, "_rels/.rels")?;
    let relationships = parse_xml(&relationships)?;
    let mut targets = relationships.root_element().children().filter(|node| {
        node.has_tag_name((REL_NS, "Relationship"))
            && matches!(
                node.attribute("Type"),
                Some(OFFICE_DOCUMENT_REL | STRICT_OFFICE_DOCUMENT_REL)
            )
    });
    let relationship = targets
        .next()
        .ok_or_else(|| invalid("missing Office document relationship"))?;
    if targets.next().is_some() {
        return Err(invalid("expected exactly one Office document relationship"));
    }
    let part = relationship_target("", relationship)?;

    let types = read_xml_part(archive, "[Content_Types].xml")?;
    let types = parse_xml(&types)?;
    let part_name = format!("/{part}");
    let matches_content = types.root_element().children().any(|node| {
        node.has_tag_name((CONTENT_NS, "Override"))
            && node.attribute("PartName") == Some(part_name.as_str())
            && node.attribute("ContentType") == Some(content_type)
    });
    if !matches_content {
        return Err(invalid(
            "Office document part has an unexpected content type",
        ));
    }
    Ok(part)
}

pub(super) fn relationship_target(owner: &str, relationship: Node<'_, '_>) -> io::Result<String> {
    if !matches!(
        relationship.attribute("TargetMode"),
        None | Some("Internal")
    ) {
        return Err(invalid("external Office part is unsupported"));
    }
    let target = relationship.attribute("Target").unwrap_or_default();
    if target.contains(['\\', ':', '?', '#']) {
        return Err(invalid("invalid Office part name"));
    }
    let (mut parts, target) = if let Some(absolute) = target.strip_prefix('/') {
        (Vec::new(), absolute)
    } else {
        let parent = owner.rsplit_once('/').map_or("", |(parent, _)| parent);
        (
            parent
                .split('/')
                .filter(|part| !part.is_empty())
                .collect::<Vec<_>>(),
            target,
        )
    };

    for part in target.split('/') {
        match part {
            "" | "." => return Err(invalid("invalid Office part segment")),
            ".." => {
                parts
                    .pop()
                    .ok_or_else(|| invalid("Office part points outside the package"))?;
            }
            part => parts.push(part),
        }
    }
    if parts.is_empty() {
        return Err(invalid("empty Office part name"));
    }
    Ok(parts.join("/"))
}

pub(super) fn read_xml_part(
    archive: &mut ZipArchive<impl Read + Seek>,
    part: &str,
) -> io::Result<String> {
    let entry = archive.by_name(part).map_err(zip_error)?;
    if entry.size() > MAX_XML_BYTES {
        return Err(invalid("Office XML part exceeds the size limit"));
    }
    let mut bytes = Vec::new();
    entry.take(MAX_XML_BYTES + 1).read_to_end(&mut bytes)?;
    if bytes.len() as u64 > MAX_XML_BYTES {
        return Err(invalid("Office XML part exceeds the size limit"));
    }
    match bytes.as_slice() {
        [0xff, 0xfe, content @ ..] => decode_utf16(content, u16::from_le_bytes),
        [0xfe, 0xff, content @ ..] => decode_utf16(content, u16::from_be_bytes),
        _ => String::from_utf8(bytes).map_err(invalid),
    }
}

fn decode_utf16(bytes: &[u8], decode: fn([u8; 2]) -> u16) -> io::Result<String> {
    let (pairs, remainder) = bytes.as_chunks::<2>();
    if !remainder.is_empty() {
        return Err(invalid("incomplete UTF-16 code unit"));
    }
    char::decode_utf16(pairs.iter().copied().map(decode))
        .collect::<Result<String, _>>()
        .map_err(invalid)
}

pub(super) fn parse_xml(xml: &str) -> io::Result<Document<'_>> {
    let options = ParsingOptions {
        allow_dtd: false,
        nodes_limit: 1_000_000,
        ..ParsingOptions::default()
    };
    Document::parse_with_options(xml, options).map_err(invalid)
}

pub(super) fn invalid(error: impl Into<Box<dyn std::error::Error + Send + Sync>>) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, error)
}

pub(super) fn zip_error(error: zip::result::ZipError) -> io::Error {
    match error {
        zip::result::ZipError::Io(error) => error,
        invalid_package => invalid(invalid_package),
    }
}
