use std::fmt::Write as _;
use std::io::{self, Read, Seek, Write};
use std::path::Path;

use roxmltree::Node;
use texsync_ir::{
    AcademicBlock, Document, FigureAlignment, Formula, ImageFormat, MathAtom, PAGE_BREAK,
};
use zip::{ZipArchive, ZipWriter, write::SimpleFileOptions};

use super::office::{
    CONTENT_NS, MATH_NS, MAX_XML_BYTES, OFFICE_DOCUMENT_REL, OfficeContent, REL_NS, image_parts,
    invalid, main_part, open_package, parse_xml, push_xml_char, read_figure, read_xml_part,
    write_part, zip_error,
};

const WORD_NS: &str = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
const STRICT_WORD_NS: &str = "http://purl.oclc.org/ooxml/wordprocessingml/main";
const WORD_CONTENT_TYPE: &str =
    "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
const WORD_TEMPLATE_CONTENT_TYPE: &str =
    "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml";

pub(super) fn import_docx(path: &Path) -> io::Result<OfficeContent> {
    read_docx(open_package(path)?, WORD_CONTENT_TYPE)
}

pub(super) fn import_template(path: &Path) -> io::Result<OfficeContent> {
    read_docx(open_package(path)?, WORD_TEMPLATE_CONTENT_TYPE)
}

fn read_docx(reader: impl Read + Seek, content_type: &str) -> io::Result<OfficeContent> {
    let mut archive = ZipArchive::new(reader).map_err(zip_error)?;
    let part = main_part(&mut archive, content_type)?;
    let xml = read_xml_part(&mut archive, &part)?;
    let images = image_parts(&mut archive, &part)?;
    read_main_story(&xml, |drawing, caption| {
        read_figure(&mut archive, &images, drawing, caption)
    })
}

fn read_main_story(
    xml: &str,
    mut figure: impl FnMut(Node<'_, '_>, &str) -> io::Result<Option<AcademicBlock>>,
) -> io::Result<OfficeContent> {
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
    let mut content = OfficeContent::default();
    let mut first = true;

    for paragraph in body
        .descendants()
        .filter(|node| node.has_tag_name((namespace, "p")) || node.has_tag_name((namespace, "tbl")))
    {
        if paragraph
            .ancestors()
            .skip(1)
            .any(|node| is_story_exclusion(node) || node.has_tag_name((namespace, "tbl")))
        {
            continue;
        }
        if paragraph.has_tag_name((namespace, "tbl")) {
            let rows = paragraph
                .children()
                .filter(|row| row.has_tag_name((namespace, "tr")))
                .map(|row| {
                    row.children()
                        .filter(|cell| cell.has_tag_name((namespace, "tc")))
                        .map(|cell| {
                            cell.descendants()
                                .filter(|node| node.has_tag_name((namespace, "t")))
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
        if !first {
            content.text.push('\n');
        }
        first = false;
        let properties = paragraph
            .children()
            .find(|node| node.has_tag_name((namespace, "pPr")));
        if properties
            .and_then(|properties| {
                properties
                    .children()
                    .find(|node| node.has_tag_name((namespace, "pageBreakBefore")))
            })
            .is_some_and(|flag| {
                !matches!(
                    flag.attribute((namespace, "val")),
                    Some("0" | "false" | "off")
                )
            })
            && !content.text.trim().is_empty()
            && !content.text.trim_end_matches('\n').ends_with(PAGE_BREAK)
        {
            content.text.push(PAGE_BREAK);
        }
        for node in paragraph.descendants().filter(|node| node.is_element()) {
            if node
                .ancestors()
                .skip(1)
                .take_while(|ancestor| *ancestor != paragraph)
                .any(is_story_exclusion)
            {
                continue;
            }
            if node.has_tag_name((MATH_NS, "oMath")) {
                content.push_equation(node)?;
            }
            if node.tag_name().namespace() != Some(namespace) {
                continue;
            }
            match node.tag_name().name() {
                "t" => content.text.push_str(node.text().unwrap_or_default()),
                "tab" => content.text.push('\t'),
                "br" if node.attribute((namespace, "type")) == Some("page") => {
                    content.text.push(PAGE_BREAK)
                }
                "br" | "cr" => content.text.push('\n'),
                "noBreakHyphen" => content.text.push('\u{2011}'),
                "drawing" => {
                    let caption = node
                        .descendants()
                        .find(|item| item.has_tag_name("docPr"))
                        .and_then(|item| item.attribute("descr").or_else(|| item.attribute("name")))
                        .unwrap_or("");
                    for image in node.descendants().filter(|item| item.has_tag_name("blip")) {
                        if let Some(mut block) = figure(image, caption)? {
                            if let AcademicBlock::Figure { alignment, .. } = &mut block {
                                let floating = node
                                    .descendants()
                                    .find(|node| node.has_tag_name("positionH"))
                                    .filter(|position| {
                                        matches!(
                                            position.attribute("relativeFrom"),
                                            Some("page" | "margin" | "column")
                                        )
                                    })
                                    .and_then(|position| {
                                        position
                                            .children()
                                            .find(|child| child.has_tag_name("align"))
                                    })
                                    .and_then(|align| align.text());
                                let justification = properties
                                    .and_then(|properties| {
                                        properties
                                            .children()
                                            .find(|node| node.has_tag_name((namespace, "jc")))
                                    })
                                    .and_then(|property| property.attribute((namespace, "val")));
                                *alignment = match floating.or(justification) {
                                    Some("left" | "start") => FigureAlignment::Left,
                                    Some("right" | "end") => FigureAlignment::Right,
                                    _ => FigureAlignment::Center,
                                };
                            }
                            content.push(block)?;
                        }
                    }
                }
                _ => {}
            }
        }
    }
    Ok(content)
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
    const WP_NS: &str = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    const A_NS: &str = "http://schemas.openxmlformats.org/drawingml/2006/main";
    const PIC_NS: &str = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    let relations = super::office::OFFICE_REL_NS;
    let mut xml = format!(
        r#"<?xml version="1.0" encoding="UTF-8"?><w:document xmlns:w="{WORD_NS}" xmlns:m="{MATH_NS}" xmlns:wp="{WP_NS}" xmlns:a="{A_NS}" xmlns:pic="{PIC_NS}" xmlns:r="{relations}"><w:body><w:p>"#
    );
    let mut assets = Vec::new();
    let mut image_rels = format!(r#"<Relationships xmlns="{REL_NS}">"#);
    let mut blocks = document.academic().iter().enumerate().collect::<Vec<_>>();
    blocks.sort_by_key(|(_, item)| item.position);
    let mut offset = 0;
    let mut references = Vec::new();
    let page = document.word_page_settings();
    let page_width = match (page.landscape, page.letter) {
        (false, false) => 595.28,
        (false, true) => 612.0,
        (true, false) => 841.89,
        (true, true) => 792.0,
    };
    let text_width = page_width - 2.0 * f64::from(page.margin_pt);
    for (index, item) in blocks {
        write_prose(&mut xml, &document.text()[offset..item.position])?;
        match &item.block {
            AcademicBlock::Equation(formula) => write_formula(&mut xml, formula)?,
            AcademicBlock::Table(rows) => write_table(
                &mut xml,
                rows,
                document.word_table_format(index),
                &document.word_cell_spans(index),
            )?,
            AcademicBlock::Figure {
                caption,
                bytes,
                alignment,
                format,
            } => {
                let id = assets.len() + 1;
                let extension = match AcademicBlock::image_format(bytes) {
                    Some(ImageFormat::Png) => "png",
                    Some(ImageFormat::Jpeg) => "jpg",
                    None => return Err(invalid("invalid picture type")),
                };
                let name = format!("media/figure-{id}.{extension}");
                write!(
                    image_rels,
                    r#"<Relationship Id="picture{id}" Type="{relations}/image" Target="{name}"/>"#
                )
                .unwrap();
                if *alignment != FigureAlignment::Center {
                    let direction = if *alignment == FigureAlignment::Left {
                        "left"
                    } else {
                        "right"
                    };
                    write!(
                        xml,
                        r#"</w:p><w:p><w:pPr><w:jc w:val="{direction}"/></w:pPr>"#
                    )
                    .unwrap();
                }
                let visual = item.visual.as_ref();
                let percentage = visual
                    .map(|value| value.width_percent)
                    .or_else(|| format.as_ref().map(|value| value.width_percent));
                write_picture(
                    &mut xml,
                    id,
                    caption,
                    bytes,
                    percentage.map(|p| text_width * f64::from(p) * 127.0),
                    visual,
                )?;
                if *alignment != FigureAlignment::Center {
                    xml.push_str("</w:p><w:p>");
                }
                assets.push((name, bytes));
            }
            AcademicBlock::Citation { .. } => {
                write_prose(&mut xml, &format!(" [{}]", index + 1))?;
                if let Some(reference) = item.block.citation_reference() {
                    references.push(format!("[{}] {reference}", index + 1));
                }
            }
        }
        offset = item.position;
    }
    write_prose(&mut xml, &document.text()[offset..])?;
    if !references.is_empty() {
        write_prose(&mut xml, "\n\nReferencias")?;
        for reference in references {
            write_prose(&mut xml, &format!("\n{reference}"))?;
        }
    }
    xml.push_str("</w:p>");
    let bands = [
        ("header", "hdr", page.header.as_str(), false),
        ("footer", "ftr", page.footer.as_str(), page.number_pages),
    ];
    let mut band_parts = Vec::new();
    let mut band_types = String::new();
    if page != texsync_ir::WordPageSettings::default() {
        xml.push_str("<w:sectPr>");
        for (kind, tag, text, number) in bands {
            if text.is_empty() && !number {
                continue;
            }
            write!(
                xml,
                r#"<w:{kind}Reference w:type="default" r:id="{kind}1"/>"#
            )
            .unwrap();
            write!(
                image_rels,
                r#"<Relationship Id="{kind}1" Type="{relations}/{kind}" Target="{kind}1.xml"/>"#
            )
            .unwrap();
            write!(band_types, r#"<Override PartName="/word/{kind}1.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.{kind}+xml"/>"#).unwrap();
            let mut part = format!(
                r#"<?xml version="1.0" encoding="UTF-8"?><w:{tag} xmlns:w="{WORD_NS}"><w:p>"#
            );
            write_prose(&mut part, text)?;
            if number {
                part.push_str(r#"<w:fldSimple w:instr=" PAGE "/>"#);
            }
            write!(part, "</w:p></w:{tag}>").unwrap();
            band_parts.push((format!("word/{kind}1.xml"), part));
        }
        let (mut width, mut height) = if page.letter {
            (12_240, 15_840)
        } else {
            (11_906, 16_838)
        };
        let landscape = if page.landscape {
            std::mem::swap(&mut width, &mut height);
            r#" w:orient="landscape""#
        } else {
            ""
        };
        let margins = u32::from(page.margin_pt) * 20;
        write!(xml, r#"<w:pgSz w:w="{width}" w:h="{height}"{landscape}/><w:pgMar w:top="{margins}" w:right="{margins}" w:bottom="{margins}" w:left="{margins}" w:header="360" w:footer="360" w:gutter="0"/><w:cols w:num="{}"/>"#, page.columns).unwrap();
        xml.push_str("</w:sectPr>");
    }
    xml.push_str("</w:body></w:document>");
    if xml.len() as u64 > MAX_XML_BYTES {
        return Err(invalid("Word export exceeds the size limit"));
    }

    let types = format!(
        r#"<?xml version="1.0" encoding="UTF-8"?><Types xmlns="{CONTENT_NS}"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="png" ContentType="image/png"/><Default Extension="jpg" ContentType="image/jpeg"/><Override PartName="/word/document.xml" ContentType="{WORD_CONTENT_TYPE}"/>{band_types}</Types>"#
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
    if !assets.is_empty() || !band_parts.is_empty() {
        image_rels.push_str("</Relationships>");
        write_part(&mut archive, "word/_rels/document.xml.rels", &image_rels)?;
        for (name, part) in band_parts {
            write_part(&mut archive, &name, &part)?;
        }
        for (name, bytes) in assets {
            archive
                .start_file(format!("word/{name}"), SimpleFileOptions::default())
                .map_err(zip_error)?;
            archive.write_all(bytes)?;
        }
    }
    archive.finish().map_err(zip_error)
}

fn write_table(
    xml: &mut String,
    rows: &[Vec<String>],
    format: Option<texsync_ir::TableFormat>,
    spans: &[texsync_ir::CellSpan],
) -> io::Result<()> {
    let format = format.unwrap_or(texsync_ir::TableFormat {
        width_percent: 100,
        style: 0,
    });
    let style = if format.style == 3 { "nil" } else { "single" };
    write!(
        xml,
        r#"</w:p><w:tbl><w:tblPr><w:tblW w:w="{}" w:type="pct"/><w:tblBorders>"#,
        u16::from(format.width_percent) * 50
    )
    .unwrap();
    for edge in ["top", "left", "bottom", "right", "insideH", "insideV"] {
        write!(xml, r#"<w:{edge} w:val="{style}"/>"#).unwrap();
    }
    xml.push_str("</w:tblBorders></w:tblPr><w:tblGrid>");
    let width = (9000 * usize::from(format.width_percent) / 100) / rows[0].len();
    for _ in &rows[0] {
        write!(xml, r#"<w:gridCol w:w="{width}"/>"#).unwrap();
    }
    xml.push_str("</w:tblGrid>");
    for (row_index, row) in rows.iter().enumerate() {
        xml.push_str("<w:tr>");
        let header = format.style == 1 && row_index == 0;
        if header {
            xml.push_str("<w:trPr><w:tblHeader/></w:trPr>");
        }
        let shaded = header || format.style == 2 && row_index % 2 == 1;
        let mut column = 0;
        while column < row.len() {
            let count = spans
                .iter()
                .find(|span| span.row == row_index && span.column == column)
                .map_or(1, |span| span.columns);
            xml.push_str("<w:tc>");
            if shaded || count > 1 {
                xml.push_str("<w:tcPr>");
                if count > 1 {
                    write!(xml, r#"<w:gridSpan w:val="{count}"/>"#).unwrap();
                }
                if shaded {
                    xml.push_str(r#"<w:shd w:val="clear" w:fill="E2EBF7"/>"#);
                }
                xml.push_str("</w:tcPr>");
            }
            xml.push_str("<w:p>");
            write_prose(
                xml,
                &row[column..column + count]
                    .iter()
                    .filter(|text| !text.is_empty())
                    .map(String::as_str)
                    .collect::<Vec<_>>()
                    .join(" "),
            )?;
            xml.push_str("</w:p></w:tc>");
            column += count;
        }
        xml.push_str("</w:tr>");
    }
    xml.push_str("</w:tbl><w:p>");
    Ok(())
}

fn write_picture(
    xml: &mut String,
    id: usize,
    caption: &str,
    bytes: &[u8],
    width_emu: Option<f64>,
    visual: Option<&texsync_ir::FigureVisual>,
) -> io::Result<()> {
    let cursor = std::io::Cursor::new(bytes);
    let reader = image::ImageReader::new(cursor).with_guessed_format()?;
    let (width, height) = reader.into_dimensions().map_err(invalid)?;
    let crop = visual.and_then(|value| value.crop);
    let (mut view_width, mut view_height) = (width, height);
    let mut source = String::new();
    if let Some(crop) = crop {
        view_width = width.saturating_sub(crop.left).saturating_sub(crop.right);
        view_height = height.saturating_sub(crop.top).saturating_sub(crop.bottom);
        if view_width == 0 || view_height == 0 {
            return Err(invalid("invalid picture crop"));
        }
        let percentage = |value, dimension| u64::from(value) * 100_000 / u64::from(dimension);
        write!(
            source,
            r#"<a:srcRect l="{}" t="{}" r="{}" b="{}"/>"#,
            percentage(crop.left, width),
            percentage(crop.top, height),
            percentage(crop.right, width),
            percentage(crop.bottom, height)
        )
        .unwrap();
    }
    let scale = (width_emu.unwrap_or(5_400_000.) / f64::from(view_width))
        .min(6_500_000. / f64::from(view_height));
    let cx = (f64::from(view_width) * scale) as u64;
    let cy = (f64::from(view_height) * scale) as u64;
    let rotation = i32::from(visual.map_or(0, |value| value.rotation)).rem_euclid(360) * 60_000;
    let border = match visual.map_or(0, |value| value.frame) {
        1 => r#"<a:ln w="19050"><a:solidFill><a:srgbClr val="223652"/></a:solidFill></a:ln>"#,
        2 => {
            r#"<a:ln w="38100" cmpd="dbl"><a:solidFill><a:srgbClr val="223652"/></a:solidFill></a:ln>"#
        }
        _ => "",
    };
    write!(xml, r#"<w:r><w:drawing><wp:inline><wp:extent cx="{cx}" cy="{cy}"/><wp:docPr id="{id}" name="Figura {id}" descr=""#).unwrap();
    for c in caption.chars() {
        match c {
            '"' => xml.push_str("&quot;"),
            _ => push_xml_char(xml, c)?,
        }
    }
    write!(xml, r#""/><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture"><pic:pic><pic:nvPicPr><pic:cNvPr id="{id}" name="Figura {id}"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed="picture{id}"/>{source}<a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm rot="{rotation}"><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom>{border}</pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>"#).unwrap();
    Ok(())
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
