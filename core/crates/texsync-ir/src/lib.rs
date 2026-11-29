//! Semantic document state owned by the core.

use std::borrow::Cow;
use std::ops::Range;

#[derive(Default)]
pub struct Document {
    text: String,
    revision: u64,
}

impl Document {
    pub fn set_text(&mut self, text: &str) -> u64 {
        let text = normalize(text);
        if self.text != text {
            self.text = text.into_owned();
            self.revision += 1;
        }
        self.revision
    }

    pub fn replace_text(&mut self, range: Range<usize>, text: &str) -> Option<u64> {
        let current = self.text.get(range.clone())?;
        let text = normalize(text);
        if current != text {
            self.text.replace_range(range, &text);
            self.revision += 1;
        }
        Some(self.revision)
    }

    pub fn text(&self) -> &str {
        &self.text
    }

    pub fn revision(&self) -> u64 {
        self.revision
    }
}

fn normalize(text: &str) -> Cow<'_, str> {
    if text.contains('\r') {
        Cow::Owned(text.replace("\r\n", "\n").replace('\r', "\n"))
    } else {
        Cow::Borrowed(text)
    }
}

#[cfg(test)]
mod tests {
    use super::Document;

    #[test]
    fn unchanged_text_retains_its_revision() {
        let mut document = Document::default();
        assert_eq!(document.set_text("TeXSync"), 1);
        assert_eq!(document.set_text("TeXSync"), 1);
        assert_eq!(document.set_text(""), 2);
    }

    #[test]
    fn windows_line_endings_share_the_same_document_revision() {
        let mut document = Document::default();
        assert_eq!(document.set_text("uno\r\ndos\rtres"), 1);
        assert_eq!(document.text(), "uno\ndos\ntres");
        assert_eq!(document.set_text("uno\ndos\ntres"), 1);
    }
}
