// SPDX-License-Identifier: Apache-2.0
use automerge::{ROOT, ReadDoc, transaction::Transactable};
use serde::{Deserialize, Serialize};

use crate::{Document, InvalidDelta};

const PREFIX: &str = "bibliography/";
const MAX_ENTRIES: usize = 1024;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum BibliographyKind {
    Article,
    Book,
    Conference,
    Online,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub enum CitationStyle {
    #[default]
    Apa,
    Ieee,
    Bibtex,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct BibliographyEntry {
    pub key: String,
    pub kind: BibliographyKind,
    pub author: String,
    pub title: String,
    pub year: String,
    pub publication: String,
    pub doi: String,
    pub url: String,
}

impl BibliographyEntry {
    pub fn valid_key(key: &str) -> bool {
        !key.is_empty()
            && key.len() <= 128
            && key
                .chars()
                .all(|c| c.is_ascii_alphanumeric() || matches!(c, ':' | '.' | '_' | '-' | '+'))
    }

    pub fn valid(&self) -> bool {
        Self::valid_key(&self.key)
            && !self.title.trim().is_empty()
            && [
                &self.author,
                &self.title,
                &self.publication,
                &self.doi,
                &self.url,
            ]
            .into_iter()
            .all(|field| field.len() <= 8192 && !field.contains('\0'))
            && (self.year.is_empty()
                || self.year.len() == 4 && self.year.bytes().all(|c| c.is_ascii_digit()))
    }
}

impl Document {
    pub fn bibliography(&self) -> Vec<BibliographyEntry> {
        self.engine
            .keys(ROOT)
            .filter_map(|property| {
                let key = property.strip_prefix(PREFIX)?;
                self.bibliography_entry(key)
            })
            .collect()
    }

    pub fn bibliography_entry(&self, key: &str) -> Option<BibliographyEntry> {
        let value = self
            .engine
            .get(ROOT, format!("{PREFIX}{key}"))
            .ok()
            .flatten()?
            .0;
        let entry: BibliographyEntry = serde_json::from_str(value.as_str()?).ok()?;
        (entry.key == key && entry.valid()).then_some(entry)
    }

    pub fn save_bibliography_entry(
        &mut self,
        entry: BibliographyEntry,
    ) -> Result<(), InvalidDelta> {
        if !entry.valid() {
            return Err(InvalidDelta);
        }
        let current = self.bibliography();
        if current.len() >= MAX_ENTRIES && !current.iter().any(|item| item.key == entry.key)
            || !entry.doi.is_empty()
                && current
                    .iter()
                    .any(|item| item.key != entry.key && item.doi.eq_ignore_ascii_case(&entry.doi))
        {
            return Err(InvalidDelta);
        }
        if current.contains(&entry) {
            return Ok(());
        }
        self.engine
            .put(
                ROOT,
                format!("{PREFIX}{}", entry.key),
                serde_json::to_string(&entry).map_err(|_| InvalidDelta)?,
            )
            .map_err(|_| InvalidDelta)?;
        self.engine.commit();
        self.revision += 1;
        Ok(())
    }

    pub fn rename_citation_key(&mut self, old: &str, new: &str) -> Result<(), InvalidDelta> {
        self.rename_citation_entry(old, new, None)
    }

    pub fn rename_citation_entry(
        &mut self,
        old: &str,
        new: &str,
        details: Option<BibliographyEntry>,
    ) -> Result<(), InvalidDelta> {
        let previous = self.bibliography_entry(old).ok_or(InvalidDelta)?;
        if old == new {
            return details.map_or(Ok(()), |entry| self.save_bibliography_entry(entry));
        }
        let mut entry = details.unwrap_or(previous);
        entry.key = new.to_owned();
        if !entry.valid()
            || self.bibliography_entry(new).is_some()
            || !entry.doi.is_empty()
                && self
                    .bibliography()
                    .iter()
                    .any(|item| item.key != old && item.doi.eq_ignore_ascii_case(&entry.doi))
        {
            return Err(InvalidDelta);
        }
        let json = serde_json::to_string(&entry).map_err(|_| InvalidDelta)?;
        self.engine
            .put(ROOT, format!("{PREFIX}{new}"), json)
            .map_err(|_| InvalidDelta)?;
        self.delete_or_replace_citation(old, Some(new))
    }

    pub fn delete_or_replace_citation(
        &mut self,
        key: &str,
        replacement: Option<&str>,
    ) -> Result<(), InvalidDelta> {
        if self.bibliography_entry(key).is_none()
            || replacement
                .is_some_and(|other| other == key || self.bibliography_entry(other).is_none())
        {
            return Err(InvalidDelta);
        }
        for (index, item) in self.academic.iter().enumerate().rev() {
            if item.citation_key.as_deref() != Some(key) {
                continue;
            }
            if let Some(replacement) = replacement {
                self.engine
                    .put(item.object_id(), "citation_key", replacement)
                    .map_err(|_| InvalidDelta)?;
            } else {
                self.engine
                    .delete(&self.academic_list, index)
                    .map_err(|_| InvalidDelta)?;
            }
        }
        self.engine
            .delete(ROOT, format!("{PREFIX}{key}"))
            .map_err(|_| InvalidDelta)?;
        self.commit_academic();
        Ok(())
    }

    pub fn citation_style(&self) -> CitationStyle {
        self.engine
            .get(ROOT, "citation_style")
            .ok()
            .flatten()
            .and_then(|(value, _)| serde_json::from_str(value.as_str()?).ok())
            .unwrap_or_default()
    }

    pub fn set_citation_style(&mut self, style: CitationStyle) -> Result<(), InvalidDelta> {
        if style != self.citation_style() {
            self.engine
                .put(
                    ROOT,
                    "citation_style",
                    serde_json::to_string(&style).map_err(|_| InvalidDelta)?,
                )
                .map_err(|_| InvalidDelta)?;
            self.engine.commit();
            self.revision += 1;
        }
        Ok(())
    }
}
