use std::io::{self, Read, Seek, Write};
use std::path::Path;

use roxmltree::Node;
use texsync_ir::{AcademicBlock, Document, Formula, MathAtom, PAGE_BREAK};
use zip::{ZipArchive, ZipWriter};

use super::office::{
    CONTENT_NS, MAX_XML_BYTES, OFFICE_DOCUMENT_REL, REL_NS, invalid, main_part, open_package,
    parse_xml, push_xml_char, read_xml_part, write_part, zip_error,
};

const MATH_NS: &str = "http://schemas.openxmlformats.org/officeDocument/2006/math";
const WORD_NS: &str = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
const STRICT_WORD_NS: &str = "http://purl.oclc.org/ooxml/wordprocessingml/main";
const WORD_CONTENT_TYPE: &str =
    "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
const WORD_TEMPLATE_CONTENT_TYPE: &str =
    "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml";

pub(super) fn import_docx(path: &Path) -> io::Result<String> {
    read_docx(open_package(path)?, WORD_CONTENT_TYPE)
}

pub(super) fn import_template(path: &Path) -> io::Result<String> {
    read_docx(open_package(path)?, WORD_TEMPLATE_CONTENT_TYPE)
}

fn read_docx(reader: impl Read + Seek, content_type: &str) -> io::Result<String> {
    let mut archive = ZipArchive::new(reader).map_err(zip_error)?;
    let part = main_part(&mut archive, content_type)?;
    let xml = read_xml_part(&mut archive, &part)?;
    read_main_story(&xml)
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
                "br" if node.attribute((namespace, "type")) == Some("page") => {
                    text.push(PAGE_BREAK)
                }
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

pub(super) fn write_docx<W: Write + Seek>(document: &Document, output: W) -> io::Result<W> {
    if document.text().len() as u64 > MAX_XML_BYTES {
        return Err(invalid("Word export exceeds the size limit"));
    }
    let mut xml = format!(
        r#"<?xml version="1.0" encoding="UTF-8"?><w:document xmlns:w="{WORD_NS}" xmlns:m="{MATH_NS}"><w:body><w:p>"#
    );
    let mut equations = document.academic().iter().collect::<Vec<_>>();
    equations.sort_by_key(|item| item.position);
    let mut offset = 0;
    for item in equations {
        let AcademicBlock::Equation(formula) = &item.block else {
            return Err(invalid("Word export does not support this academic block"));
        };
        write_prose(&mut xml, &document.text()[offset..item.position])?;
        write_formula(&mut xml, formula)?;
        offset = item.position;
    }
    write_prose(&mut xml, &document.text()[offset..])?;
    xml.push_str("</w:p></w:body></w:document>");
    if xml.len() as u64 > MAX_XML_BYTES {
        return Err(invalid("Word export exceeds the size limit"));
    }

    let types = format!(
        r#"<?xml version="1.0" encoding="UTF-8"?><Types xmlns="{CONTENT_NS}"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Override PartName="/word/document.xml" ContentType="{WORD_CONTENT_TYPE}"/></Types>"#
    );
    let relationships = format!(
        r#"<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="{REL_NS}"><Relationship Id="rId1" Type="{OFFICE_DOCUMENT_REL}" Target="word/document.xml"/></Relationships>"#
    );

    let mut archive = ZipWriter::new(output);
    for (name, content) in [
        ("[Content_Types].xml", types),
        ("_rels/.rels", relationships),
        ("word/document.xml", xml),
    ] {
        write_part(&mut archive, name, &content)?;
    }
    archive.finish().map_err(zip_error)
}

fn write_prose(xml: &mut String, text: &str) -> io::Result<()> {
    for (index, paragraph) in text.split('\n').enumerate() {
        if index > 0 {
            xml.push_str("</w:p><w:p>");
        }
        xml.push_str(r#"<w:r><w:t xml:space="preserve">"#);
        for character in paragraph.chars() {
            if character == '\t' {
                xml.push_str(r#"</w:t><w:tab/><w:t xml:space="preserve">"#);
            } else if character == PAGE_BREAK {
                xml.push_str(r#"</w:t><w:br w:type="page"/><w:t xml:space="preserve">"#);
            } else {
                push_xml_char(xml, character)?;
            }
        }
        xml.push_str("</w:t></w:r>");
        if xml.len() as u64 > MAX_XML_BYTES {
            return Err(invalid("Word export exceeds the size limit"));
        }
    }
    Ok(())
}

fn write_formula(xml: &mut String, formula: &Formula) -> io::Result<()> {
    xml.push_str("<m:oMath>");
    match formula {
        Formula::Expression(expression) => write_math_run(xml, expression)?,
        Formula::Composition(atoms) => write_math_atoms(xml, atoms)?,
        Formula::Fraction {
            numerator,
            denominator,
        } => {
            xml.push_str("<m:f><m:num>");
            write_math_run(xml, numerator)?;
            xml.push_str("</m:num><m:den>");
            write_math_run(xml, denominator)?;
            xml.push_str("</m:den></m:f>");
        }
        Formula::SquareRoot(radicand) => {
            xml.push_str(r#"<m:rad><m:radPr><m:degHide m:val="1"/></m:radPr><m:deg/><m:e>"#);
            write_math_run(xml, radicand)?;
            xml.push_str("</m:e></m:rad>");
        }
    }
    xml.push_str("</m:oMath>");
    Ok(())
}

fn write_math_atoms(xml: &mut String, atoms: &[MathAtom]) -> io::Result<()> {
    for atom in atoms {
        match atom {
            MathAtom::Symbol(symbol) => write_math_run(xml, &symbol.to_string())?,
            MathAtom::Group(items) => write_math_atoms(xml, items)?,
            MathAtom::Fraction(top, bottom) => {
                xml.push_str("<m:f><m:num>");
                write_math_atoms(xml, top)?;
                xml.push_str("</m:num><m:den>");
                write_math_atoms(xml, bottom)?;
                xml.push_str("</m:den></m:f>");
            }
            MathAtom::Root(items) => {
                xml.push_str(r#"<m:rad><m:radPr><m:degHide m:val="1"/></m:radPr><m:deg/><m:e>"#);
                write_math_atoms(xml, items)?;
                xml.push_str("</m:e></m:rad>");
            }
            MathAtom::Script { base, lower, upper } => {
                let (open, close) = match (lower.is_some(), upper.is_some()) {
                    (true, true) => ("<m:sSubSup>", "</m:sSubSup>"),
                    (true, false) => ("<m:sSub>", "</m:sSub>"),
                    (false, true) => ("<m:sSup>", "</m:sSup>"),
                    (false, false) => return Err(invalid("invalid math script")),
                };
                xml.push_str(open);
                xml.push_str("<m:e>");
                write_math_atoms(xml, std::slice::from_ref(base.as_ref()))?;
                xml.push_str("</m:e>");
                if let Some(items) = lower {
                    xml.push_str("<m:sub>");
                    write_math_atoms(xml, items)?;
                    xml.push_str("</m:sub>");
                }
                if let Some(items) = upper {
                    xml.push_str("<m:sup>");
                    write_math_atoms(xml, items)?;
                    xml.push_str("</m:sup>");
                }
                xml.push_str(close);
            }
        }
    }
    Ok(())
}

fn write_math_run(xml: &mut String, text: &str) -> io::Result<()> {
    xml.push_str(r#"<m:r><m:t xml:space="preserve">"#);
    for character in text.chars() {
        push_xml_char(xml, character)?;
    }
    xml.push_str("</m:t></m:r>");
    Ok(())
}

#[cfg(test)]
mod tests;
