use std::fmt::Write as _;
use std::io::{self, Seek, Write};

use texsync_ir::{AcademicBlock, AcademicItem, Document, FigureAlignment, ImageFormat};
use zip::{ZipWriter, write::SimpleFileOptions};

use super::{
    DRAWING_NS, MAX_SLIDE_XML_BYTES, PRESENTATION_CONTENT_TYPE, PRESENTATION_NS, slide_ranges,
};
use crate::office::{
    CONTENT_NS, MAX_XML_BYTES, OFFICE_REL_NS, REL_NS, invalid, push_xml_char, write_part, zip_error,
};

const GROUP_PROPERTIES: &str =
    r#"<p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>"#;
const MASTER_MAP: &str = r#"<p:clrMap bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/>"#;
const MASTER_MAPPING: &str = "<p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr>";

pub(crate) fn write<W: Write + Seek>(document: &Document, output: W) -> io::Result<W> {
    let slides = slide_ranges(document.text())?;
    let slide_count = slides.len();

    let mut archive = ZipWriter::new(output);
    write_part(
        &mut archive,
        "[Content_Types].xml",
        &content_types(slide_count),
    )?;
    write_part(
        &mut archive,
        "_rels/.rels",
        &relationships(&[("rId1", "officeDocument", "ppt/presentation.xml")]),
    )?;

    let mut presentation = start_element("presentation", "");
    presentation.push_str(r#"<p:sldMasterIdLst><p:sldMasterId id="2147483648" r:id="master"/></p:sldMasterIdLst><p:sldIdLst>"#);
    let mut presentation_rels = relationships_start();
    append_relationship(
        &mut presentation_rels,
        "master",
        "slideMaster",
        "slideMasters/slideMaster1.xml",
    );
    append_relationship(
        &mut presentation_rels,
        "properties",
        "presProps",
        "presProps.xml",
    );
    let mut slide_xml_bytes = 0;
    let mut ordered_assets = document.academic().iter().enumerate().collect::<Vec<_>>();
    ordered_assets.sort_by_key(|(_, item)| item.position);
    let mut assets = ordered_assets.into_iter().peekable();
    for (index, range) in slides.iter().enumerate() {
        let number = index + 1;
        let next_start = slides.get(index + 1).map_or(usize::MAX, |next| next.start);
        let mut media = Vec::new();
        while assets
            .peek()
            .is_some_and(|(_, item)| item.position < next_start)
        {
            media.push(assets.next().unwrap());
        }
        let mut slide_rels = relationships_start();
        append_relationship(
            &mut slide_rels,
            "rId1",
            "slideLayout",
            "../slideLayouts/slideLayout1.xml",
        );
        let slide_xml = make_slide(
            &document.text()[range.clone()],
            &media,
            &mut archive,
            &mut slide_rels,
        )?;
        slide_rels.push_str("</Relationships>");
        slide_xml_bytes += slide_xml.len();
        if slide_xml_bytes > MAX_SLIDE_XML_BYTES {
            return Err(invalid(
                "PowerPoint export exceeds the cumulative slide limit",
            ));
        }
        write_part(
            &mut archive,
            &format!("ppt/slides/slide{number}.xml"),
            &slide_xml,
        )?;
        write_part(
            &mut archive,
            &format!("ppt/slides/_rels/slide{number}.xml.rels"),
            &slide_rels,
        )?;

        let id = format!("slide{number}");
        write!(
            presentation,
            r#"<p:sldId id="{}" r:id="{id}"/>"#,
            256 + index
        )
        .unwrap();
        append_relationship(
            &mut presentation_rels,
            &id,
            "slide",
            &format!("slides/slide{number}.xml"),
        );
    }
    presentation.push_str(r#"</p:sldIdLst><p:sldSz cx="12192000" cy="6858000" type="screen16x9"/><p:notesSz cx="6858000" cy="9144000"/><p:defaultTextStyle/></p:presentation>"#);
    presentation_rels.push_str("</Relationships>");
    write_part(&mut archive, "ppt/presentation.xml", &presentation)?;
    write_part(
        &mut archive,
        "ppt/_rels/presentation.xml.rels",
        &presentation_rels,
    )?;
    write_part(
        &mut archive,
        "ppt/presProps.xml",
        &format!(r#"<p:presentationPr xmlns:p="{PRESENTATION_NS}"/>"#),
    )?;

    let blank_tree = format!("<p:cSld><p:spTree>{GROUP_PROPERTIES}</p:spTree></p:cSld>");
    let master = format!(
        r#"{}{blank_tree}{MASTER_MAP}<p:sldLayoutIdLst><p:sldLayoutId id="2147483649" r:id="rId1"/></p:sldLayoutIdLst><p:txStyles><p:titleStyle/><p:bodyStyle/><p:otherStyle/></p:txStyles></p:sldMaster>"#,
        start_element("sldMaster", ""),
    );
    let layout = format!(
        "{}{blank_tree}{MASTER_MAPPING}</p:sldLayout>",
        start_element("sldLayout", r#" type="blank" preserve="1""#)
    );
    write_part(&mut archive, "ppt/slideMasters/slideMaster1.xml", &master)?;
    write_part(
        &mut archive,
        "ppt/slideMasters/_rels/slideMaster1.xml.rels",
        &relationships(&[
            ("rId1", "slideLayout", "../slideLayouts/slideLayout1.xml"),
            ("rId2", "theme", "../theme/theme1.xml"),
        ]),
    )?;
    write_part(&mut archive, "ppt/slideLayouts/slideLayout1.xml", &layout)?;
    write_part(
        &mut archive,
        "ppt/slideLayouts/_rels/slideLayout1.xml.rels",
        &relationships(&[("rId1", "slideMaster", "../slideMasters/slideMaster1.xml")]),
    )?;
    write_part(&mut archive, "ppt/theme/theme1.xml", &theme())?;

    archive.finish().map_err(zip_error)
}

fn make_slide<W: Write + Seek>(
    text: &str,
    assets: &[(usize, &AcademicItem)],
    archive: &mut ZipWriter<W>,
    relationships: &mut String,
) -> io::Result<String> {
    let mut xml = start_element("sld", "");
    write!(xml, "<p:cSld><p:spTree>{GROUP_PROPERTIES}").unwrap();
    let text_height = if assets.is_empty() {
        5_943_600
    } else {
        2_150_000
    };
    write!(xml, r#"<p:sp>
      <p:nvSpPr><p:cNvPr id="2" name="Texto"/><p:cNvSpPr txBox="1"/><p:nvPr/></p:nvSpPr>
      <p:spPr><a:xfrm><a:off x="609600" y="457200"/><a:ext cx="10972800" cy="{text_height}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:noFill/><a:ln><a:noFill/></a:ln></p:spPr>
      <p:txBody><a:bodyPr wrap="square" anchor="t"><a:normAutofit/></a:bodyPr><a:lstStyle/>"#).unwrap();
    for paragraph in text.split('\n') {
        xml.push_str(r#"<a:p><a:r><a:rPr sz="2400"/><a:t xml:space="preserve">"#);
        for character in paragraph.chars() {
            push_xml_char(&mut xml, character)?;
        }
        xml.push_str("</a:t></a:r></a:p>");
        if xml.len() as u64 > MAX_XML_BYTES {
            return Err(invalid("PowerPoint slide exceeds the XML size limit"));
        }
    }
    xml.push_str("</p:txBody></p:sp>");
    let available = 3_900_000;
    for (order, (asset, item)) in assets.iter().enumerate() {
        let row_height = available / assets.len() as u32;
        let y = 2_720_000 + order as u32 * row_height;
        let height = row_height.saturating_sub(70_000).max(1);
        let id = order + 3;
        match &item.block {
            AcademicBlock::Figure {
                caption,
                bytes,
                alignment,
                ..
            } => {
                let extension = match AcademicBlock::image_format(bytes) {
                    Some(ImageFormat::Png) => "png",
                    Some(ImageFormat::Jpeg) => "jpg",
                    None => return Err(invalid("Imagen de PowerPoint no compatible.")),
                };
                let file = format!("figura-{asset}.{extension}");
                archive
                    .start_file(format!("ppt/media/{file}"), SimpleFileOptions::default())
                    .map_err(zip_error)?;
                archive.write_all(bytes)?;
                let relationship = format!("image{id}");
                append_relationship(
                    relationships,
                    &relationship,
                    "image",
                    &format!("../media/{file}"),
                );
                let reader =
                    image::ImageReader::new(std::io::Cursor::new(bytes)).with_guessed_format()?;
                let (original_width, original_height) =
                    reader.into_dimensions().map_err(invalid)?;
                if original_width == 0 || original_height == 0 {
                    return Err(invalid("Dimensiones de imagen inválidas."));
                }
                let scale = (8_800_000.0 / f64::from(original_width))
                    .min(f64::from(height) / f64::from(original_height));
                let width = (f64::from(original_width) * scale).round().max(1.0) as u32;
                let height = (f64::from(original_height) * scale).round().max(1.0) as u32;
                let x = match alignment {
                    FigureAlignment::Left => 609_600,
                    FigureAlignment::Center => (12_192_000 - width) / 2,
                    FigureAlignment::Right => 11_582_400 - width,
                };
                write!(
                    xml,
                    r#"<p:pic><p:nvPicPr><p:cNvPr id="{id}" name="Figura {id}" descr=""#
                )
                .unwrap();
                for character in caption.chars() {
                    if character == '"' {
                        xml.push_str("&quot;");
                    } else {
                        push_xml_char(&mut xml, character)?;
                    }
                }
                write!(xml, r#""/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed="{relationship}"/><a:stretch><a:fillRect/></a:stretch></p:blipFill><p:spPr><a:xfrm><a:off x="{x}" y="{y}"/><a:ext cx="{width}" cy="{height}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr></p:pic>"#).unwrap();
            }
            AcademicBlock::Table(rows) => make_table(&mut xml, rows, id, y, height)?,
            AcademicBlock::Equation(_) | AcademicBlock::Citation { .. } => {
                return Err(invalid(
                    "Esta presentación incluye ecuaciones o citas ajenas a la exportación editable de PowerPoint.",
                ));
            }
        }
    }
    write!(xml, "</p:spTree></p:cSld>{MASTER_MAPPING}</p:sld>").unwrap();
    if xml.len() as u64 > MAX_XML_BYTES {
        return Err(invalid("PowerPoint slide exceeds the XML size limit"));
    }
    Ok(xml)
}

fn make_table(
    xml: &mut String,
    rows: &[Vec<String>],
    id: usize,
    y: u32,
    height: u32,
) -> io::Result<()> {
    let columns = rows
        .first()
        .ok_or_else(|| invalid("La tabla está vacía."))?
        .len();
    let column_width = 10_972_800 / columns as u32;
    let row_height = (height / rows.len() as u32).max(1);
    write!(xml, r#"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id="{id}" name="Tabla {id}"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x="609600" y="{y}"/><a:ext cx="10972800" cy="{height}"/></p:xfrm><a:graphic><a:graphicData uri="{DRAWING_NS}/table"><a:tbl><a:tblPr/><a:tblGrid>"#).unwrap();
    for _ in 0..columns {
        write!(xml, r#"<a:gridCol w="{column_width}"/>"#).unwrap();
    }
    xml.push_str("</a:tblGrid>");
    for row in rows {
        write!(xml, r#"<a:tr h="{row_height}">"#).unwrap();
        for cell in row {
            xml.push_str(r#"<a:tc><a:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr sz="1400"/><a:t xml:space="preserve">"#);
            for character in cell.chars() {
                push_xml_char(xml, character)?;
            }
            xml.push_str("</a:t></a:r></a:p></a:txBody><a:tcPr/></a:tc>");
        }
        xml.push_str("</a:tr>");
    }
    xml.push_str("</a:tbl></a:graphicData></a:graphic></p:graphicFrame>");
    Ok(())
}

fn start_element(name: &str, options: &str) -> String {
    format!(
        r#"<p:{name} xmlns:p="{PRESENTATION_NS}" xmlns:a="{DRAWING_NS}" xmlns:r="{OFFICE_REL_NS}"{options}>"#
    )
}

fn relationships_start() -> String {
    format!(r#"<Relationships xmlns="{REL_NS}">"#)
}

fn relationships(values: &[(&str, &str, &str)]) -> String {
    let mut xml = relationships_start();
    for &(id, kind, target) in values {
        append_relationship(&mut xml, id, kind, target);
    }
    xml.push_str("</Relationships>");
    xml
}

fn append_relationship(xml: &mut String, id: &str, kind: &str, target: &str) {
    write!(
        xml,
        r#"<Relationship Id="{id}" Type="{OFFICE_REL_NS}/{kind}" Target="{target}"/>"#
    )
    .unwrap();
}

fn content_types(slide_count: usize) -> String {
    let mut xml = format!(
        r#"<Types xmlns="{CONTENT_NS}">
        <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
        <Default Extension="png" ContentType="image/png"/>
        <Default Extension="jpg" ContentType="image/jpeg"/>
        <Override PartName="/ppt/presentation.xml" ContentType="{PRESENTATION_CONTENT_TYPE}"/>
        <Override PartName="/ppt/presProps.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presProps+xml"/>
        <Override PartName="/ppt/slideMasters/slideMaster1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml"/>
        <Override PartName="/ppt/slideLayouts/slideLayout1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml"/>
        <Override PartName="/ppt/theme/theme1.xml" ContentType="application/vnd.openxmlformats-officedocument.theme+xml"/>"#
    );
    for number in 1..=slide_count {
        write!(xml, r#"<Override PartName="/ppt/slides/slide{number}.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/>"#).unwrap();
    }
    xml.push_str("</Types>");
    xml
}

fn theme() -> String {
    let mut xml = format!(
        r#"<a:theme xmlns:a="{DRAWING_NS}" name="TeXSync"><a:themeElements><a:clrScheme name="TeXSync">"#
    );
    for (name, color) in [
        ("dk1", "18181B"),
        ("lt1", "FFFFFF"),
        ("dk2", "52525B"),
        ("lt2", "F6F7F9"),
        ("accent1", "1E40AF"),
        ("accent2", "0F766E"),
        ("accent3", "B45309"),
        ("accent4", "4338CA"),
        ("accent5", "9D174D"),
        ("accent6", "4D7C0F"),
        ("hlink", "1D4ED8"),
        ("folHlink", "7C3AED"),
    ] {
        write!(xml, r#"<a:{name}><a:srgbClr val="{color}"/></a:{name}>"#).unwrap();
    }
    xml.push_str(r#"</a:clrScheme><a:fontScheme name="TeXSync">"#);
    for (name, face) in [("majorFont", "Georgia"), ("minorFont", "Aptos")] {
        write!(xml, r#"<a:{name}><a:latin typeface="{face}"/><a:ea typeface=""/><a:cs typeface=""/></a:{name}>"#).unwrap();
    }
    let fill = r#"<a:solidFill><a:schemeClr val="phClr"/></a:solidFill>"#;
    let fills = fill.repeat(3);
    let lines = format!(r#"<a:ln w="12700">{fill}</a:ln>"#).repeat(3);
    let effects = "<a:effectStyle><a:effectLst/></a:effectStyle>".repeat(3);
    write!(xml, r#"</a:fontScheme><a:fmtScheme name="TeXSync"><a:fillStyleLst>{fills}</a:fillStyleLst><a:lnStyleLst>{lines}</a:lnStyleLst><a:effectStyleLst>{effects}</a:effectStyleLst><a:bgFillStyleLst>{fills}</a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>"#).unwrap();
    xml
}
