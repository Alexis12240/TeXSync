use std::io::{Cursor, Write};

use zip::ZipWriter;
use zip::write::SimpleFileOptions;

use super::*;
use crate::office::{CONTENT_NS, OFFICE_DOCUMENT_REL};

fn package(slide_target: &str, mode: &str) -> Vec<u8> {
    let main_part = format!(
        r#"<p:presentation xmlns:p="{PRESENTATION_NS}" xmlns:r="{OFFICE_REL_NS}">
        <p:sldIdLst><p:sldId id="256" r:id="second"/><p:sldId id="257" r:id="first"/></p:sldIdLst>
        </p:presentation>"#
    );
    let slides = format!(
        r#"<Relationships xmlns="{REL_NS}">
        <Relationship Id="first" Type="{SLIDE_REL}" Target="../slides/b.xml"/>
        <Relationship Id="second" Type="{SLIDE_REL}" Target="{slide_target}" {mode}/>
        </Relationships>"#
    );
    let types = format!(
        r#"<Types xmlns="{CONTENT_NS}">
        <Override PartName="/custom/presentation.xml" ContentType="{PRESENTATION_CONTENT_TYPE}"/>
        </Types>"#
    );
    let package_rels = format!(
        r#"<Relationships xmlns="{REL_NS}">
        <Relationship Id="p" Type="{OFFICE_DOCUMENT_REL}" Target="custom/presentation.xml"/>
        </Relationships>"#
    );
    let second = format!(
        r#"<p:sld xmlns:p="{PRESENTATION_NS}" xmlns:a="{DRAWING_NS}">
        <p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>Última 🐢</a:t></a:r>
        <a:br/><a:r><a:t>A &amp; B</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld>
        </p:sld>"#
    );
    let first = second
        .replace("Última 🐢", "Primera")
        .replace("<a:br/><a:r><a:t>A &amp; B</a:t></a:r>", "");

    let mut zip = ZipWriter::new(Cursor::new(Vec::new()));
    for (name, contents) in [
        ("[Content_Types].xml", types),
        ("_rels/.rels", package_rels),
        ("custom/presentation.xml", main_part),
        ("custom/_rels/presentation.xml.rels", slides),
        ("slides/b.xml", second),
        ("custom/slides/a.xml", first),
    ] {
        zip.start_file(name, SimpleFileOptions::default()).unwrap();
        zip.write_all(contents.as_bytes()).unwrap();
    }
    zip.finish().unwrap().into_inner()
}

#[test]
fn uses_presentation_order_and_resolves_package_relative_paths() {
    let reader = Cursor::new(package("slides/a.xml", ""));
    assert_eq!(
        read_pptx(reader).unwrap().text,
        "Primera\n\nÚltima 🐢\nA & B"
    );
}

#[test]
fn preserves_the_horizontal_region_of_a_slide_picture() {
    let slide = format!(
        r#"<p:sld xmlns:p="{PRESENTATION_NS}" xmlns:a="{DRAWING_NS}">
        <p:cSld><p:spTree><p:pic><p:spPr><a:xfrm><a:off x="800" y="10"/>
        <a:ext cx="100" cy="100"/></a:xfrm></p:spPr><a:blip/>
        </p:pic></p:spTree></p:cSld></p:sld>"#
    );
    let mut content = OfficeContent::default();
    append_slide_content(&slide, Some(1000), &mut content, |_, _| {
        Ok(Some(AcademicBlock::Figure {
            caption: "Figura".into(),
            bytes: vec![],
            format: None,
            alignment: FigureAlignment::Center,
        }))
    })
    .unwrap();
    assert!(matches!(
        content.blocks[0].1,
        AcademicBlock::Figure {
            alignment: FigureAlignment::Right,
            ..
        }
    ));
}

#[test]
fn round_trips_figures_and_native_tables_on_their_own_slides() {
    let mut document = texsync_ir::Document::default();
    document.set_text("Portada\n\nDatos");
    let mut png = Cursor::new(Vec::new());
    image::DynamicImage::new_rgb8(40, 30)
        .write_to(&mut png, image::ImageFormat::Png)
        .unwrap();
    document
        .insert_academic(
            0,
            AcademicBlock::Figure {
                caption: "Esquema".into(),
                bytes: png.into_inner(),
                format: None,
                alignment: FigureAlignment::Right,
            },
        )
        .unwrap();
    document
        .insert_academic(
            9,
            AcademicBlock::Table(vec![vec!["Clave".into(), "Valor".into()]]),
        )
        .unwrap();
    let exported = crate::OfficeFormat::PowerPoint.export(&document).unwrap();
    let decoded = read_pptx(Cursor::new(exported)).unwrap();
    assert_eq!(decoded.text, "Portada\n\nDatos");
    assert!(
        matches!(&decoded.blocks[0], (7, AcademicBlock::Figure { caption, alignment: FigureAlignment::Right, .. }) if caption == "Esquema")
    );
    assert!(
        matches!(&decoded.blocks[1], (14, AcademicBlock::Table(rows)) if rows[0] == ["Clave", "Valor"])
    );
}

#[test]
fn rejects_external_or_out_of_package_slides() {
    let external = package("file:///C:/err.xml", r#"TargetMode="External""#);
    let outside = package("../../not-a-part.xml", "");
    for bytes in [external, outside] {
        assert_eq!(
            read_pptx(Cursor::new(bytes)).unwrap_err().kind(),
            io::ErrorKind::InvalidData
        );
    }
}

#[test]
fn exports_text_round_trip_and_creates_one_slide_for_empty_input() {
    let mut document = texsync_ir::Document::default();
    let format = crate::OfficeFormat::PowerPoint;
    let empty = format.export(&document).unwrap();
    let mut entries = ZipArchive::new(Cursor::new(&empty)).unwrap();
    assert!(entries.by_name("ppt/slides/slide1.xml").is_ok());
    assert!(entries.by_name("ppt/slides/slide2.xml").is_err());
    assert_eq!(read_pptx(Cursor::new(empty)).unwrap().text, "");

    let text = "Ensayo & medición 🐢\n  Datos\tT1\n\n<Conclusiones>\n";
    document.set_text(text);
    let bytes = format.export(&document).unwrap();
    assert_eq!(read_pptx(Cursor::new(bytes)).unwrap().text, text);
}
