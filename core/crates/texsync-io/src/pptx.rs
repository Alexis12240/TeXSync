use std::collections::HashMap;
use std::io::{self, Read, Seek};
use std::ops::Range;
use std::path::Path;

use roxmltree::Node;
use texsync_ir::{AcademicBlock, FigureAlignment, PAGE_BREAK};
use zip::ZipArchive;

mod export;
pub(super) use export::write as write_pptx;

use super::office::{
    MATH_NS, OFFICE_REL_NS, OfficeContent, REL_NS, STRICT_OFFICE_REL_NS, image_parts, invalid,
    main_part, open_package, parse_xml, read_figure, read_xml_part, relationship_part,
    relationship_target, zip_error,
};

const PRESENTATION_NS: &str = "http://schemas.openxmlformats.org/presentationml/2006/main";
const STRICT_PRESENTATION_NS: &str = "http://purl.oclc.org/ooxml/presentationml/main";
const DRAWING_NS: &str = "http://schemas.openxmlformats.org/drawingml/2006/main";
const STRICT_DRAWING_NS: &str = "http://purl.oclc.org/ooxml/drawingml/main";
const SLIDE_REL: &str = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide";
const STRICT_SLIDE_REL: &str = "http://purl.oclc.org/ooxml/officeDocument/relationships/slide";
const PRESENTATION_CONTENT_TYPE: &str =
    "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml";
const MAX_SLIDES: usize = 2_048;
const MAX_SLIDE_XML_BYTES: usize = 64 * 1024 * 1024;
const SLIDE_BREAK: &str = "\n\n";

pub fn slide_ranges(text: &str) -> io::Result<Vec<Range<usize>>> {
    if text.len() > MAX_SLIDE_XML_BYTES {
        return Err(invalid("presentation exceeds the size limit"));
    }
    let mut ranges = Vec::new();
    let mut position = 0;
    loop {
        if ranges.len() == MAX_SLIDES {
            return Err(invalid("presentation exceeds the slide limit"));
        }
        let suffix = &text[position..];
        let next = suffix
            .find(SLIDE_BREAK)
            .map(|start| (start, SLIDE_BREAK.len()));
        let page = suffix
            .find(PAGE_BREAK)
            .map(|start| (start, PAGE_BREAK.len_utf8()));
        let Some((start, width)) = [next, page]
            .into_iter()
            .flatten()
            .min_by_key(|(start, _)| *start)
        else {
            ranges.push(position..text.len());
            break;
        };
        let end = position + start;
        ranges.push(position..end);
        position = end + width;
    }
    Ok(ranges)
}

pub fn is_slide_text(text: &str, followed_by_slide: bool) -> bool {
    !text.contains(PAGE_BREAK)
        && !text.contains(SLIDE_BREAK)
        && !(followed_by_slide && text.ends_with('\n'))
}

pub(super) fn import_pptx(path: &Path) -> io::Result<OfficeContent> {
    read_pptx(open_package(path)?)
}

fn read_pptx(reader: impl Read + Seek) -> io::Result<OfficeContent> {
    let mut archive = ZipArchive::new(reader).map_err(zip_error)?;
    let part = main_part(&mut archive, PRESENTATION_CONTENT_TYPE)?;
    let presentation = read_xml_part(&mut archive, &part)?;
    let presentation = parse_xml(&presentation)?;
    let root = presentation.root_element();
    let namespace = presentation_namespace(root, "presentation")?;
    let slide_width = root
        .children()
        .find(|node| node.has_tag_name((namespace, "sldSz")))
        .and_then(|node| node.attribute("cx"))
        .and_then(|width| width.parse::<u32>().ok())
        .filter(|width| *width > 0);
    let relationship_namespace = if namespace == STRICT_PRESENTATION_NS {
        STRICT_OFFICE_REL_NS
    } else {
        OFFICE_REL_NS
    };
    let Some(slides) = root
        .children()
        .find(|node| node.has_tag_name((namespace, "sldIdLst")))
    else {
        return Ok(OfficeContent::default());
    };
    let slide_ids = slides
        .children()
        .filter(|node| node.has_tag_name((namespace, "sldId")));

    let relationships = read_xml_part(&mut archive, &relationship_part(&part))?;
    let relationships = parse_xml(&relationships)?;
    let mut targets = HashMap::new();
    for relationship in relationships.root_element().children().filter(|node| {
        node.has_tag_name((REL_NS, "Relationship"))
            && matches!(node.attribute("Type"), Some(SLIDE_REL | STRICT_SLIDE_REL))
    }) {
        let id = relationship
            .attribute("Id")
            .ok_or_else(|| invalid("slide relationship has no ID"))?;
        if targets
            .insert(id, relationship_target(&part, relationship)?)
            .is_some()
        {
            return Err(invalid("duplicate slide relationship ID"));
        }
    }

    let mut source_size = 0;
    let mut content = OfficeContent::default();
    for (index, slide_id) in slide_ids.enumerate() {
        if index >= MAX_SLIDES {
            return Err(invalid("PowerPoint presentation exceeds the slide limit"));
        }
        let part = slide_id
            .attribute((relationship_namespace, "id"))
            .and_then(|id| targets.get(id))
            .ok_or_else(|| invalid("slide ID has no internal relationship"))?;

        let slide = read_xml_part(&mut archive, part)?;
        source_size += slide.len();
        if source_size > MAX_SLIDE_XML_BYTES {
            return Err(invalid("PowerPoint slides exceed the XML size limit"));
        }
        if index != 0 {
            content.text.push_str(SLIDE_BREAK);
        }
        let images = image_parts(&mut archive, part)?;
        append_slide_content(&slide, slide_width, &mut content, |node, caption| {
            read_figure(&mut archive, &images, node, caption)
        })?;
    }
    Ok(content)
}

fn presentation_namespace(node: Node<'_, '_>, element: &str) -> io::Result<&'static str> {
    let name = node.tag_name();
    match (name.name() == element, name.namespace()) {
        (true, Some(PRESENTATION_NS)) => Ok(PRESENTATION_NS),
        (true, Some(STRICT_PRESENTATION_NS)) => Ok(STRICT_PRESENTATION_NS),
        _ => Err(invalid("unexpected PresentationML root")),
    }
}

fn append_slide_content(
    xml: &str,
    slide_width: Option<u32>,
    content: &mut OfficeContent,
    mut figure: impl FnMut(Node<'_, '_>, &str) -> io::Result<Option<AcademicBlock>>,
) -> io::Result<()> {
    let slide = parse_xml(xml)?;
    let root = slide.root_element();
    let namespace = presentation_namespace(root, "sld")?;
    let drawing_namespace = if namespace == STRICT_PRESENTATION_NS {
        STRICT_DRAWING_NS
    } else {
        DRAWING_NS
    };
    let shape_tree = root
        .children()
        .find(|node| node.has_tag_name((namespace, "cSld")))
        .and_then(|common| {
            common
                .children()
                .find(|node| node.has_tag_name((namespace, "spTree")))
        })
        .ok_or_else(|| invalid("missing shape tree in PowerPoint slide"))?;

    let mut first = true;
    for item in shape_tree.descendants().filter(|node| {
        node.has_tag_name((drawing_namespace, "p"))
            || node.has_tag_name((namespace, "pic"))
            || node.has_tag_name((drawing_namespace, "tbl"))
    }) {
        if item
            .ancestors()
            .skip(1)
            .any(|node| node.has_tag_name((drawing_namespace, "tbl")))
        {
            continue;
        }
        if item.has_tag_name((drawing_namespace, "tbl")) {
            let rows = item
                .children()
                .filter(|row| row.has_tag_name((drawing_namespace, "tr")))
                .map(|row| {
                    row.children()
                        .filter(|cell| cell.has_tag_name((drawing_namespace, "tc")))
                        .map(|cell| {
                            cell.descendants()
                                .filter(|node| node.has_tag_name((drawing_namespace, "t")))
                                .filter_map(|node| node.text())
                                .collect::<Vec<_>>()
                                .join("")
                        })
                        .collect::<Vec<_>>()
                })
                .collect::<Vec<_>>();
            content.push_table(rows)?;
            continue;
        }
        if item.has_tag_name((namespace, "pic")) {
            let caption = item
                .descendants()
                .find(|node| node.has_tag_name((namespace, "cNvPr")))
                .and_then(|node| node.attribute("descr").or_else(|| node.attribute("name")))
                .unwrap_or("");
            for image in item
                .descendants()
                .filter(|node| node.has_tag_name((drawing_namespace, "blip")))
            {
                if let Some(mut block) = figure(image, caption)? {
                    if let AcademicBlock::Figure { alignment, .. } = &mut block
                        && item.parent() == Some(shape_tree)
                        && let Some(width) = slide_width
                        && let Some(center) = picture_center(item, namespace, drawing_namespace)
                    {
                        *alignment = if center <= f64::from(width) * 0.40 {
                            FigureAlignment::Left
                        } else if center >= f64::from(width) * 0.60 {
                            FigureAlignment::Right
                        } else {
                            FigureAlignment::Center
                        };
                    }
                    content.push(block)?;
                }
            }
            continue;
        }
        if !first {
            content.text.push('\n');
        }
        first = false;
        for node in item.descendants() {
            if node.has_tag_name((drawing_namespace, "t")) {
                content.text.push_str(node.text().unwrap_or_default());
            } else if node.has_tag_name((drawing_namespace, "br")) {
                content.text.push('\n');
            } else if node.has_tag_name((MATH_NS, "oMath")) {
                content.push_equation(node)?;
            }
        }
    }
    Ok(())
}

fn picture_center(item: Node<'_, '_>, namespace: &str, drawing: &str) -> Option<f64> {
    let properties = item
        .children()
        .find(|node| node.has_tag_name((namespace, "spPr")))?;
    let transform = properties
        .children()
        .find(|node| node.has_tag_name((drawing, "xfrm")))?;
    let x: i32 = transform
        .children()
        .find(|node| node.has_tag_name((drawing, "off")))?
        .attribute("x")?
        .parse()
        .ok()?;
    let width: u32 = transform
        .children()
        .find(|node| node.has_tag_name((drawing, "ext")))?
        .attribute("cx")?
        .parse()
        .ok()?;
    Some(f64::from(x) + f64::from(width) / 2.0)
}

#[cfg(test)]
mod tests;
