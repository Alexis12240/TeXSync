// SPDX-License-Identifier: Apache-2.0
use serde::{Deserialize, Serialize};

#[derive(Clone, Copy, Default, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum FigureWrap {
    Inline,
    Square,
    Tight,
    #[default]
    TopAndBottom,
    BehindText,
    InFrontOfText,
}

#[derive(Clone, Copy, Default, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum VisualGroupStyle {
    #[default]
    Subfigure,
    Minipage,
    Overlay,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct FigureCrop {
    // Insets in source pixels. The original asset stays available for reset.
    pub left: u32,
    pub top: u32,
    pub right: u32,
    pub bottom: u32,
}

#[derive(Clone, Copy, Default, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum VisualShape {
    #[default]
    None,
    Rectangle,
    Ellipse,
    Triangle,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct FigureVisual {
    pub wrap: FigureWrap,
    pub width_percent: u8,
    pub crop: Option<FigureCrop>,
    pub caption: bool,
    pub rotation: i16,
    pub x_pt: i16,
    pub y_pt: i16,
    pub group: Option<VisualGroup>,
    #[serde(default)]
    pub shape: VisualShape,
    #[serde(default)]
    pub layer: i16,
    #[serde(default)]
    pub frame: u8,
}

impl FigureVisual {
    pub fn validate(&self) -> bool {
        (5..=100).contains(&self.width_percent)
            && (-360..=360).contains(&self.rotation)
            && self.frame <= 2
            && self.crop.is_none_or(|crop| {
                [crop.left, crop.top, crop.right, crop.bottom]
                    .into_iter()
                    .all(|value| value <= 32_768)
            })
            && self
                .group
                .as_ref()
                .is_none_or(|group| !group.id.is_empty() && group.id.len() <= 128)
    }
}

impl Default for FigureVisual {
    fn default() -> Self {
        Self {
            wrap: FigureWrap::TopAndBottom,
            width_percent: 65,
            crop: None,
            caption: false,
            rotation: 0,
            x_pt: 0,
            y_pt: 0,
            group: None,
            shape: VisualShape::None,
            layer: 0,
            frame: 0,
        }
    }
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct VisualGroup {
    pub id: String,
    pub style: VisualGroupStyle,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub enum DocumentTheme {
    #[default]
    Academic,
    Ieee,
    ModernSans,
    Thesis,
    Executive,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct WordPageSettings {
    pub landscape: bool,
    pub letter: bool,
    pub margin_pt: u16,
    pub columns: u8,
    pub language: String,
    pub header: String,
    pub footer: String,
    pub watermark: String,
    pub color: String,
    pub number_pages: bool,
    pub number_lines: bool,
}

impl Default for WordPageSettings {
    fn default() -> Self {
        Self {
            landscape: false,
            letter: false,
            margin_pt: 71,
            columns: 1,
            language: String::new(),
            header: String::new(),
            footer: String::new(),
            watermark: String::new(),
            color: String::new(),
            number_pages: false,
            number_lines: false,
        }
    }
}

impl WordPageSettings {
    fn validate(&self) -> bool {
        (20..=125).contains(&self.margin_pt)
            && (1..=4).contains(&self.columns)
            && matches!(self.language.as_str(), "" | "es-MX" | "es-ES" | "en-US")
            && [self.header.as_str(), &self.footer, &self.watermark]
                .into_iter()
                .all(|text| text.len() <= 1000 && !text.chars().any(char::is_control))
            && (self.color.is_empty()
                || self.color.len() == 6 && self.color.bytes().all(|ch| ch.is_ascii_hexdigit()))
    }
}

impl crate::Document {
    pub fn word_page_settings(&self) -> WordPageSettings {
        use automerge::ReadDoc;
        self.engine
            .get(automerge::ROOT, "word_page")
            .ok()
            .flatten()
            .and_then(|(value, _)| serde_json::from_str(value.as_str()?).ok())
            .filter(WordPageSettings::validate)
            .unwrap_or_default()
    }

    pub fn set_word_page_settings(
        &mut self,
        settings: WordPageSettings,
    ) -> Result<(), crate::InvalidDelta> {
        use automerge::transaction::Transactable;
        if !settings.validate() {
            return Err(crate::InvalidDelta);
        }
        if self.word_page_settings() == settings {
            return Ok(());
        }
        self.engine
            .put(
                automerge::ROOT,
                "word_page",
                serde_json::to_string(&settings).map_err(|_| crate::InvalidDelta)?,
            )
            .map_err(|_| crate::InvalidDelta)?;
        self.engine.commit();
        self.revision += 1;
        Ok(())
    }
}
