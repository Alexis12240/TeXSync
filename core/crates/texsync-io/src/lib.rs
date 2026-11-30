//! Converts document formats at the boundary of the semantic model.

use std::io::{self, Cursor, Seek, Write};
use std::path::Path;

use texsync_ir::Document;

mod docx;
mod figure;
pub use figure::{crop_figure, render_word_shape, valid_trim};
mod latex;
pub use latex::{
    CitationProject, apply_theme_to_source, citation_preview, citation_usages,
    insert_citation_reference, insert_external_citation, latex_node_ranges, parse_bibtex,
    rewrite_citation_source, synctex,
};
mod office;
mod pdf;
mod pptx;
mod project;
mod recent;
pub use recent::{RecentProject, recent_projects, remember_project};
mod storage;

pub use latex::{
    CompileOptions, Completion, CompletionKind, LatexAdvice, LatexFix, LatexSeverity, SourceTarget,
    analyze_latex, apply_latex, compile_latex, complete_latex, export_latex, figure_name,
    format_latex_span, insert_source_block, latex_source, replace_source_line, save_latex,
    source_range,
};
pub use pdf::{PdfGlyph, PdfLine, PdfPicture, PdfRaster, export_pdf, save_pdf};
pub use pptx::{is_slide_text, slide_ranges};
pub use project::{create_workspace, open_project, project_source, read_source, save_project};
pub use texsync_pkg::{
    EngineStatus, can_install_latex_packages, download_font, engine_status, install_engine,
    install_package, package_for_missing_file,
};
mod review;
pub use review::{LatexReviewer, review_latex};

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum OfficeFormat {
    Word,
    PowerPoint,
}

impl OfficeFormat {
    fn from_path(path: &Path) -> io::Result<Self> {
        if !path.is_absolute() {
            return Err(office::invalid("expected an absolute Office file path"));
        }
        match path.extension().and_then(|ext| ext.to_str()) {
            Some(ext) if ext.eq_ignore_ascii_case("docx") => Ok(Self::Word),
            Some(ext) if ext.eq_ignore_ascii_case("pptx") => Ok(Self::PowerPoint),
            _ => Err(office::invalid("expected a .docx or .pptx file")),
        }
    }

    pub fn export(self, document: &Document) -> io::Result<Vec<u8>> {
        Ok(self.write(document, Cursor::new(Vec::new()))?.into_inner())
    }

    pub fn save(self, document: &Document, path: &Path) -> io::Result<()> {
        if Self::from_path(path)? != self {
            return Err(office::invalid(
                "file extension does not match export format",
            ));
        }
        storage::save_atomic(path, |file| self.write(document, file).map(|_| ()))
    }

    fn write<W: Write + Seek>(self, document: &Document, output: W) -> io::Result<W> {
        match self {
            Self::Word => docx::write_docx(document, output),
            Self::PowerPoint => pptx::write_pptx(document, output),
        }
    }
}

pub fn import_office(path: &Path) -> io::Result<Document> {
    if path.is_absolute()
        && path
            .extension()
            .and_then(|ext| ext.to_str())
            .is_some_and(|ext| ext.eq_ignore_ascii_case("dotx"))
    {
        return office_document(docx::import_template(path)?);
    }
    office_document(match OfficeFormat::from_path(path)? {
        OfficeFormat::Word => docx::import_docx(path)?,
        OfficeFormat::PowerPoint => pptx::import_pptx(path)?,
    })
}

fn office_document(content: office::OfficeContent) -> io::Result<Document> {
    let mut document = Document::default();
    document.set_text(&content.text);
    for (position, block) in content.blocks {
        document
            .insert_academic(position, block)
            .map_err(|_| office::invalid("Office content exceeds the editable document limits"))?;
    }
    Ok(document)
}
