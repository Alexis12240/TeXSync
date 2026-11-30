use std::fs::File;
use std::io::{self, Read, Seek, Write};
use std::path::Path;

use roxmltree::{Document, Node, ParsingOptions};
use texsync_ir::{AcademicBlock, Formula, MAX_ITEMS, MAX_MEDIA_BYTES, MathAtom};
use zip::write::SimpleFileOptions;
use zip::{CompressionMethod, ZipArchive, ZipWriter};

pub(super) const MATH_NS: &str = "http://schemas.openxmlformats.org/officeDocument/2006/math";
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

pub(super) use crate::storage::invalid;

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

#[derive(Debug, Default)]
pub(super) struct OfficeContent {
    pub text: String,
    pub blocks: Vec<(usize, AcademicBlock)>,
    media_bytes: usize,
}

impl OfficeContent {
    pub(super) fn push(&mut self, block: AcademicBlock) -> io::Result<()> {
        if self.blocks.len() >= MAX_ITEMS {
            return Err(invalid("Office file exceeds the editable block count"));
        }
        if let AcademicBlock::Figure { bytes, .. } = &block {
            self.media_bytes += bytes.len();
            if self.media_bytes > MAX_MEDIA_BYTES {
                return Err(invalid("Office media exceeds the editable project size"));
            }
        }
        self.blocks.push((self.text.len(), block));
        Ok(())
    }

    pub(super) fn push_equation(&mut self, node: Node<'_, '_>) -> io::Result<()> {
        if let Some(formula) = Formula::from_atoms(math_atoms(node, 0)) {
            self.push(AcademicBlock::Equation(formula))?;
        } else {
            for token in node
                .descendants()
                .filter(|item| item.has_tag_name((MATH_NS, "t")))
            {
                self.text.push_str(token.text().unwrap_or_default());
            }
        }
        Ok(())
    }

    pub(super) fn push_table(&mut self, rows: Vec<Vec<String>>) -> io::Result<()> {
        if rows.iter().all(Vec::is_empty) {
            return Ok(());
        }
        let block = AcademicBlock::imported_table(rows)
            .ok_or_else(|| invalid("Office table exceeds the editable table limits"))?;
        self.push(block)
    }
}

pub(super) fn relationship_part(part: &str) -> String {
    match part.rsplit_once('/') {
        Some((directory, name)) => format!("{directory}/_rels/{name}.rels"),
        None => format!("_rels/{part}.rels"),
    }
}

pub(super) fn image_parts(
    archive: &mut ZipArchive<impl Read + Seek>,
    part: &str,
) -> io::Result<std::collections::HashMap<String, String>> {
    let name = relationship_part(part);
    if archive.index_for_name(&name).is_none() {
        return Ok(Default::default());
    }
    let xml = read_xml_part(archive, &name)?;
    let xml = parse_xml(&xml)?;
    let mut images = std::collections::HashMap::new();
    for node in xml
        .root_element()
        .children()
        .filter(|node| node.has_tag_name((REL_NS, "Relationship")))
    {
        if !matches!(
            node.attribute("Type"),
            Some(
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"
                    | "http://purl.oclc.org/ooxml/officeDocument/relationships/image"
            )
        ) || node.attribute("TargetMode") == Some("External")
        {
            continue;
        }
        if let Some(id) = node.attribute("Id") {
            images.insert(id.to_owned(), relationship_target(part, node)?);
        }
    }
    Ok(images)
}

pub(super) fn read_figure(
    archive: &mut ZipArchive<impl Read + Seek>,
    parts: &std::collections::HashMap<String, String>,
    node: Node<'_, '_>,
    caption: &str,
) -> io::Result<Option<texsync_ir::AcademicBlock>> {
    use texsync_ir::MAX_IMAGE_BYTES;
    let Some(part) = node
        .attribute((OFFICE_REL_NS, "embed"))
        .or_else(|| node.attribute((STRICT_OFFICE_REL_NS, "embed")))
        .and_then(|id| parts.get(id))
    else {
        return Ok(None);
    };
    let entry = archive.by_name(part).map_err(zip_error)?;
    if entry.size() > MAX_IMAGE_BYTES as u64 {
        return Err(invalid("Office image exceeds the size limit"));
    }
    let mut bytes = Vec::new();
    entry
        .take((MAX_IMAGE_BYTES + 1) as u64)
        .read_to_end(&mut bytes)?;
    if bytes.len() > MAX_IMAGE_BYTES || AcademicBlock::image_format(&bytes).is_none() {
        return Ok(None);
    }
    let caption = caption
        .chars()
        .filter(|character| !character.is_control())
        .take(240)
        .collect::<String>();
    let caption = if caption.trim().is_empty() {
        "Imagen importada".into()
    } else {
        caption
    };
    Ok(Some(AcademicBlock::Figure {
        caption,
        bytes,
        alignment: Default::default(),
        format: None,
    }))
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

fn math_atoms(node: Node<'_, '_>, depth: usize) -> Vec<MathAtom> {
    if depth > 24 {
        return Vec::new();
    }
    let mut atoms = Vec::new();
    for child in node
        .children()
        .filter(|child| child.tag_name().namespace() == Some(MATH_NS))
    {
        let inside = |name| {
            child
                .children()
                .find(|part| part.has_tag_name((MATH_NS, name)))
                .map(|node| math_atoms(node, depth + 1))
                .filter(|items| !items.is_empty())
        };
        match child.tag_name().name() {
            "t" => atoms.extend(
                child
                    .text()
                    .unwrap_or_default()
                    .chars()
                    .map(MathAtom::Symbol),
            ),
            "f" => {
                if let (Some(top), Some(bottom)) = (inside("num"), inside("den")) {
                    atoms.push(MathAtom::Fraction(top, bottom));
                }
            }
            "rad" => {
                if let Some(items) = inside("e") {
                    atoms.push(MathAtom::Root(items));
                }
            }
            "sSub" | "sSup" | "sSubSup" => {
                let lower = inside("sub");
                let upper = inside("sup");
                if let Some(base) = inside("e") {
                    if lower.is_some() || upper.is_some() {
                        atoms.push(MathAtom::Script {
                            base: Box::new(MathAtom::Group(base)),
                            lower,
                            upper,
                        });
                    } else {
                        atoms.extend(base);
                    }
                }
            }
            _ => atoms.extend(math_atoms(child, depth + 1)),
        }
    }
    atoms
}

pub(super) fn parse_xml(xml: &str) -> io::Result<Document<'_>> {
    let options = ParsingOptions {
        allow_dtd: false,
        nodes_limit: 1_000_000,
        ..ParsingOptions::default()
    };
    Document::parse_with_options(xml, options).map_err(invalid)
}

pub(super) fn zip_error(error: zip::result::ZipError) -> io::Error {
    match error {
        zip::result::ZipError::Io(error) => error,
        invalid_package => invalid(invalid_package),
    }
}
