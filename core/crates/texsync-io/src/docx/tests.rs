use super::*;
use crate::OfficeFormat;
use std::io::Cursor;

#[test]
fn round_trip_keeps_paragraphs_empty_lines_unicode_spaces_and_tabs() {
    let mut document = Document::default();
    let text = "  Ingeniería & <datos> 🐢\tmedición  \n\nÚltimo párrafo\n";
    document.set_text(text);
    let bytes = OfficeFormat::Word.export(&document).unwrap();
    assert_eq!(
        read_docx(Cursor::new(bytes), WORD_CONTENT_TYPE)
            .unwrap()
            .text,
        text
    );
}

#[test]
fn reads_word_namespaces_and_decodes_nested_runs() {
    let xml = format!(
        r#"
        <i:document xmlns:i="{STRICT_WORD_NS}" xmlns:other="urn:other">
            <i:body><i:p><i:r><i:t>Paciente &amp; técnico</i:t><i:tab/></i:r>
            <i:hyperlink><i:r><i:t>Vínculo</i:t><i:br/></i:r></i:hyperlink>
            <i:r><other:t>Excluir</other:t><i:t>Texto</i:t></i:r>
            <i:del><i:r><i:t>Eliminado</i:t></i:r></i:del>
            <i:r><i:drawing><i:txbxContent><i:p><i:r><i:t>Cuadro</i:t></i:r></i:p></i:txbxContent></i:drawing></i:r>
            </i:p><i:tbl><i:tr><i:tc><i:p><i:r><i:t>Celda</i:t></i:r></i:p></i:tc></i:tr></i:tbl></i:body>
        </i:document>
    "#
    );
    assert_eq!(
        read_main_story(&xml, |_, _| Ok(None)).unwrap().text,
        "Paciente & técnico\tVínculo\nTexto"
    );
}

#[test]
fn preserves_explicit_paragraph_breaks_without_duplicating_existing_breaks() {
    let source = format!(
        r#"<w:document xmlns:w="{WORD_NS}"><w:body>
        <w:p><w:pPr><w:pageBreakBefore/></w:pPr><w:r><w:t>Inicio</w:t></w:r></w:p>
        <w:p><w:pPr><w:pageBreakBefore w:val="true"/></w:pPr><w:r><w:t>Segundo</w:t><w:br w:type="page"/></w:r></w:p>
        <w:p><w:pPr><w:pageBreakBefore/></w:pPr><w:r><w:t>Tercero</w:t></w:r></w:p>
        <w:p><w:pPr><w:pageBreakBefore w:val="0"/></w:pPr><w:r><w:t>Continuación</w:t></w:r></w:p>
        </w:body></w:document>"#
    );
    let imported = read_main_story(&source, |_, _| Ok(None)).unwrap();
    assert_eq!(
        imported.text,
        format!("Inicio\n{PAGE_BREAK}Segundo{PAGE_BREAK}\nTercero\nContinuación")
    );
}

#[test]
fn rejects_invalid_package_and_doctype() {
    let error = read_docx(Cursor::new(b"not a zip"), WORD_CONTENT_TYPE).unwrap_err();
    assert_eq!(error.kind(), io::ErrorKind::InvalidData);
    let xml = format!(
        r#"<!DOCTYPE w:document SYSTEM "unused.dtd"><w:document xmlns:w="{WORD_NS}"><w:body/></w:document>"#
    );
    assert_eq!(
        read_main_story(&xml, |_, _| Ok(None)).unwrap_err().kind(),
        io::ErrorKind::InvalidData
    );
}

#[test]
fn failed_export_preserves_the_destination() {
    let directory = tempfile::tempdir().unwrap();
    let path = directory.path().join("texto.docx");
    let mut document = Document::default();
    document.set_text("primera versión");
    OfficeFormat::Word.save(&document, &path).unwrap();

    document.set_text("invalid \0");
    assert!(OfficeFormat::Word.save(&document, &path).is_err());
    assert_eq!(import_docx(&path).unwrap().text, "primera versión");

    document.set_text("segunda versión");
    OfficeFormat::Word.save(&document, &path).unwrap();
    assert_eq!(import_docx(&path).unwrap().text, "segunda versión");
}
