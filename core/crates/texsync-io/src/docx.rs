use std::fs::File;
use std::io::{self, Cursor, Read, Seek, Write};
use std::path::Path;

use roxmltree::{Document as XmlDocument, Node, ParsingOptions};
use texsync_ir::Document;
use zip::write::SimpleFileOptions;
use zip::{CompressionMethod, ZipArchive, ZipWriter};

const WORD_NS: &str = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
const STRICT_WORD_NS: &str = "http://purl.oclc.org/ooxml/wordprocessingml/main";
const REL_NS: &str = "http://schemas.openxmlformats.org/package/2006/relationships";
const CONTENT_NS: &str = "http://schemas.openxmlformats.org/package/2006/content-types";
const OFFICE_DOCUMENT_REL: &str =
    "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
const STRICT_OFFICE_DOCUMENT_REL: &str =
    "http://purl.oclc.org/ooxml/officeDocument/relationships/officeDocument";
const WORD_CONTENT_TYPE: &str =
    "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
const MAX_PACKAGE_BYTES: u64 = 128 * 1024 * 1024;
const MAX_XML_BYTES: u64 = 16 * 1024 * 1024;

pub fn import_docx(path: &Path) -> io::Result<String> {
    check_path(path)?;
    let file = File::open(path)?;
    if file.metadata()?.len() > MAX_PACKAGE_BYTES {
        return Err(invalid("Word document exceeds the package limit"));
    }
    read_docx(file)
}

pub fn save_docx(document: &Document, path: &Path) -> io::Result<()> {
    check_path(path)?;
    let parent = path
        .parent()
        .ok_or_else(|| invalid("invalid destination directory"))?;
    let mut file = tempfile::NamedTempFile::new_in(parent)?;
    write_docx(document, file.as_file_mut())?;
    file.as_file().sync_all()?;
    file.persist(path).map_err(|err| err.error)?;
    Ok(())
}

pub fn export_docx(document: &Document) -> io::Result<Vec<u8>> {
    Ok(write_docx(document, Cursor::new(Vec::new()))?.into_inner())
}

fn check_path(path: &Path) -> io::Result<()> {
    if !path.is_absolute()
        || !path
            .extension()
            .and_then(|ext| ext.to_str())
            .is_some_and(|ext| ext.eq_ignore_ascii_case("docx"))
    {
        return Err(invalid("expected an absolute .docx path"));
    }
    Ok(())
}

fn read_docx(reader: impl Read + Seek) -> io::Result<String> {
    let mut archive = ZipArchive::new(reader).map_err(zip_error)?;
    let relationships = read_xml_part(&mut archive, "_rels/.rels")?;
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
    if !matches!(
        relationship.attribute("TargetMode"),
        None | Some("Internal")
    ) || targets.next().is_some()
    {
        return Err(invalid("expected exactly one internal Office document"));
    }

    let target = relationship.attribute("Target").unwrap_or_default();
    let part = target.strip_prefix('/').unwrap_or(target);
    if part.contains(['\\', ':', '?', '#'])
        || part
            .split('/')
            .any(|segment| matches!(segment, "" | "." | ".."))
    {
        return Err(invalid("invalid Office document part name"));
    }

    let types = read_xml_part(&mut archive, "[Content_Types].xml")?;
    let types = parse_xml(&types)?;
    let part_name = format!("/{part}");
    let is_word = types.root_element().children().any(|node| {
        node.has_tag_name((CONTENT_NS, "Override"))
            && node.attribute("PartName") == Some(part_name.as_str())
            && node.attribute("ContentType") == Some(WORD_CONTENT_TYPE)
    });
    if !is_word {
        return Err(invalid("expected a Word document part"));
    }

    let xml = read_xml_part(&mut archive, part)?;
    read_main_story(&xml)
}

fn read_xml_part(reader: &mut ZipArchive<impl Read + Seek>, part: &str) -> io::Result<String> {
    let entry = reader.by_name(part).map_err(zip_error)?;
    if entry.size() > MAX_XML_BYTES {
        return Err(invalid("Word XML part exceeds the size limit"));
    }
    let mut bytes = Vec::new();
    entry.take(MAX_XML_BYTES + 1).read_to_end(&mut bytes)?;
    if bytes.len() as u64 > MAX_XML_BYTES {
        return Err(invalid("Word XML part exceeds the size limit"));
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

fn parse_xml(xml: &str) -> io::Result<XmlDocument<'_>> {
    let options = ParsingOptions {
        allow_dtd: false,
        nodes_limit: 1_000_000,
        ..ParsingOptions::default()
    };
    XmlDocument::parse_with_options(xml, options).map_err(invalid)
}

fn read_main_story(xml: &str) -> io::Result<String> {
    let xml = parse_xml(xml)?;
    let root = xml.root_element();
    let namespace = root
        .tag_name()
        .namespace()
        .filter(|&ns| matches!(ns, WORD_NS | STRICT_WORD_NS))
        .ok_or_else(|| invalid("missing WordprocessingML namespace"))?;
    if !root.has_tag_name((namespace, "document")) {
        return Err(invalid("invalid WordprocessingML root"));
    }
    let body = root
        .children()
        .find(|node| node.has_tag_name((namespace, "body")))
        .ok_or_else(|| invalid("missing Word document body"))?;
    let is_paragraph = |node: &Node<'_, '_>| node.has_tag_name((namespace, "p"));
    let mut text = String::new();
    let mut first = true;

    for paragraph in body.descendants().filter(is_paragraph) {
        if paragraph.ancestors().skip(1).any(is_story_exclusion) {
            continue;
        }
        if !first {
            text.push('\n');
        }
        first = false;
        for node in paragraph.descendants().filter(|node| node.is_element()) {
            if node.tag_name().namespace() != Some(namespace)
                || node
                    .ancestors()
                    .skip(1)
                    .take_while(|ancestor| *ancestor != paragraph)
                    .any(is_story_exclusion)
            {
                continue;
            }
            match node.tag_name().name() {
                "t" => text.push_str(node.text().unwrap_or_default()),
                "tab" => text.push('\t'),
                "br" | "cr" => text.push('\n'),
                "noBreakHyphen" => text.push('\u{2011}'),
                _ => {}
            }
        }
    }
    Ok(text)
}

fn is_story_exclusion(node: Node<'_, '_>) -> bool {
    let name = node.tag_name();
    matches!(name.namespace(), Some(WORD_NS | STRICT_WORD_NS))
        && matches!(name.name(), "txbxContent" | "del" | "moveFrom")
}

fn write_docx<W: Write + Seek>(document: &Document, output: W) -> io::Result<W> {
    if document.text().len() as u64 > MAX_XML_BYTES {
        return Err(invalid("Word export exceeds the size limit"));
    }
    let mut xml = format!(
        r#"<?xml version="1.0" encoding="UTF-8"?><w:document xmlns:w="{WORD_NS}"><w:body>"#
    );
    for paragraph in document.text().split('\n') {
        xml.push_str(r#"<w:p><w:r><w:t xml:space="preserve">"#);
        for character in paragraph.chars() {
            match character {
                '&' => xml.push_str("&amp;"),
                '<' => xml.push_str("&lt;"),
                '>' => xml.push_str("&gt;"),
                '\t' => xml.push_str(r#"</w:t><w:tab/><w:t xml:space="preserve">"#),
                '\u{20}'..='\u{d7ff}' | '\u{e000}'..='\u{fffd}' | '\u{10000}'..='\u{10ffff}' => {
                    xml.push(character);
                }
                _ => {
                    return Err(invalid(
                        "document contains a character not permitted in Office XML",
                    ));
                }
            }
        }
        xml.push_str("</w:t></w:r></w:p>");
        if (xml.len() + "</w:body></w:document>".len()) as u64 > MAX_XML_BYTES {
            return Err(invalid("Word export exceeds the size limit"));
        }
    }
    xml.push_str("</w:body></w:document>");

    let types = format!(
        r#"<?xml version="1.0" encoding="UTF-8"?><Types xmlns="{CONTENT_NS}"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Override PartName="/word/document.xml" ContentType="{WORD_CONTENT_TYPE}"/></Types>"#
    );
    let relationships = format!(
        r#"<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="{REL_NS}"><Relationship Id="rId1" Type="{OFFICE_DOCUMENT_REL}" Target="word/document.xml"/></Relationships>"#
    );

    let mut archive = ZipWriter::new(output);
    let options = SimpleFileOptions::default().compression_method(CompressionMethod::Deflated);
    for (name, content) in [
        ("[Content_Types].xml", types),
        ("_rels/.rels", relationships),
        ("word/document.xml", xml),
    ] {
        archive.start_file(name, options).map_err(zip_error)?;
        archive.write_all(content.as_bytes())?;
    }
    archive.finish().map_err(zip_error)
}

fn invalid(error: impl Into<Box<dyn std::error::Error + Send + Sync>>) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, error)
}

fn zip_error(error: zip::result::ZipError) -> io::Error {
    match error {
        zip::result::ZipError::Io(error) => error,
        invalid_package => invalid(invalid_package),
    }
}

#[cfg(test)]
mod tests;
