//! Semantic document state owned by the core.

#[derive(Default)]
pub struct Document {
    text: String,
    revision: u64,
}

impl Document {
    pub fn set_text(&mut self, text: &str) -> u64 {
        if self.text != text {
            self.text.clear();
            self.text.push_str(text);
            self.revision += 1;
        }
        self.revision
    }

    pub fn text(&self) -> &str {
        &self.text
    }

    pub fn revision(&self) -> u64 {
        self.revision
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
}
