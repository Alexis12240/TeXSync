// SPDX-License-Identifier: Apache-2.0
use std::ops::Range;

use texsync_ir::latex::{SourceEdit, apply_surgical_edits};
use texsync_ir::{BibliographyEntry, BibliographyKind, CitationStyle};

use super::advisor::{cite_argument, is_citation};
use super::syntax::commands;

pub fn parse_bibtex(source: &str) -> Result<Vec<BibliographyEntry>, &'static str> {
    if source.len() > 4 * 1024 * 1024 {
        return Err("El BibTeX supera el límite de tamaño.");
    }
    let mut text = source.trim_start_matches('\u{feff}');
    let mut entries = Vec::new();
    while let Some(at) = text.find('@') {
        if text[..at]
            .rsplit('\n')
            .next()
            .is_some_and(|line| line.contains('%'))
        {
            text = text[at..].split_once('\n').map_or("", |(_, rest)| rest);
            continue;
        }
        text = &text[at + 1..];
        let open = text
            .find(['{', '('])
            .ok_or("Falta la apertura de la entrada BibTeX.")?;
        let kind = text[..open].trim().to_ascii_lowercase();
        let close = if text.as_bytes()[open] == b'{' {
            b'}'
        } else {
            b')'
        };
        let end = delimiter_end(text, open, close).ok_or("La entrada BibTeX no está cerrada.")?;
        let body = &text[open + 1..end];
        text = &text[end + 1..];
        let kind = match kind.as_str() {
            "article" => BibliographyKind::Article,
            "book" => BibliographyKind::Book,
            "inproceedings" | "conference" => BibliographyKind::Conference,
            "online" | "misc" | "unpublished" => BibliographyKind::Online,
            "comment" | "preamble" | "string" => continue,
            _ => return Err("El tipo de fuente BibTeX no es compatible."),
        };
        let (key, mut fields) = body.split_once(',').ok_or("Falta la clave BibTeX.")?;
        let mut entry = BibliographyEntry {
            key: key.trim().into(),
            kind,
            author: String::new(),
            title: String::new(),
            year: String::new(),
            publication: String::new(),
            doi: String::new(),
            url: String::new(),
        };
        while !fields.trim_matches([',', ' ', '\r', '\t', '\n']).is_empty() {
            fields = fields.trim_start_matches([',', ' ', '\r', '\t', '\n']);
            let (field, rest) = fields
                .split_once('=')
                .ok_or("El campo BibTeX necesita un valor.")?;
            let rest = rest.trim_start();
            let (value, after) = match rest.as_bytes().first() {
                Some(b'{' | b'"') => {
                    let close = if rest.starts_with('{') { b'}' } else { b'"' };
                    let end =
                        delimiter_end(rest, 0, close).ok_or("El valor BibTeX no está cerrado.")?;
                    (&rest[1..end], &rest[end + 1..])
                }
                _ => rest.split_once(',').unwrap_or((rest, "")),
            };
            match field.trim().to_ascii_lowercase().as_str() {
                "editor" if entry.author.is_empty() => entry.author = value.trim().into(),
                "author" => entry.author = value.trim().into(),
                "title" => entry.title = value.trim().into(),
                "year" => entry.year = value.trim().into(),
                "journal" | "booktitle" | "publisher" | "organization" => {
                    entry.publication = value.trim().into()
                }
                "doi" => entry.doi = value.trim().trim_start_matches("https://doi.org/").into(),
                "url" => entry.url = value.trim().into(),
                _ => {}
            }
            fields = after;
        }
        if !entry.valid() {
            return Err("La clave, el título o el año de la entrada no son válidos.");
        }
        entries.push(entry);
        if entries.len() > 1024 {
            return Err("El BibTeX supera el máximo de 1024 entradas.");
        }
    }
    if entries.is_empty() {
        return Err("No se encontraron entradas BibTeX.");
    }
    Ok(entries)
}

pub(super) fn rewrite_bibtex(
    source: &str,
    old: &str,
    new: Option<&str>,
    rename: bool,
    details: Option<&BibliographyEntry>,
) -> Result<String, &'static str> {
    let mut cursor = 0;
    let mut edits = Vec::new();
    while let Some(offset) = source[cursor..].find('@') {
        let at = cursor + offset;
        if source[..at]
            .rsplit('\n')
            .next()
            .is_some_and(|line| line.contains('%'))
        {
            cursor = source[at..]
                .find('\n')
                .map_or(source.len(), |end| at + end + 1);
            continue;
        }
        let rest = &source[at + 1..];
        let kind_len = rest.bytes().take_while(u8::is_ascii_alphabetic).count();
        let open =
            at + 1 + kind_len + (rest[kind_len..].len() - rest[kind_len..].trim_start().len());
        let close = match source.as_bytes().get(open) {
            Some(b'{') => b'}',
            Some(b'(') => b')',
            _ => {
                cursor = at + 1;
                continue;
            }
        };
        let end = delimiter_end(source, open, close).ok_or("Entrada BibTeX sin cerrar.")?;
        cursor = end + 1;
        if ["comment", "preamble", "string"]
            .iter()
            .any(|kind| rest[..kind_len].eq_ignore_ascii_case(kind))
        {
            continue;
        }
        let Some((key, _)) = source[open + 1..end].split_once(',') else {
            continue;
        };
        if key.trim() != old {
            continue;
        }
        let start = open + 1 + key.len() - key.trim_start().len();
        if rename {
            edits.push((
                start..start + old.len(),
                new.ok_or("Falta la clave nueva.")?.to_owned(),
            ));
            if let Some(details) = details {
                let entry = &source[at..end + 1];
                let current = parse_bibtex(entry)?
                    .pop()
                    .ok_or("Falta la entrada BibTeX.")?;
                if details.kind != current.kind {
                    edits.push((
                        at + 1..at + 1 + kind_len,
                        bibtex_names(details.kind).0.to_owned(),
                    ));
                }
                edits.extend(bibtex_metadata(
                    source,
                    start + old.len(),
                    end,
                    &current,
                    details,
                )?);
            }
        } else {
            edits.push((at..end + 1, String::new()));
        }
    }
    edits.sort_by_key(|(range, _)| range.start);
    let mut result = source.to_owned();
    for (span, text) in edits.into_iter().rev() {
        result.replace_range(span, &text);
    }
    Ok(result)
}

fn bibtex_names(kind: BibliographyKind) -> (&'static str, &'static str) {
    match kind {
        BibliographyKind::Article => ("article", "journal"),
        BibliographyKind::Book => ("book", "publisher"),
        BibliographyKind::Conference => ("inproceedings", "booktitle"),
        BibliographyKind::Online => ("online", "organization"),
    }
}

fn bibtex_metadata(
    source: &str,
    from: usize,
    end: usize,
    current: &BibliographyEntry,
    updated: &BibliographyEntry,
) -> Result<Vec<(Range<usize>, String)>, &'static str> {
    let names = [
        "author",
        "title",
        "year",
        bibtex_names(updated.kind).1,
        "doi",
        "url",
    ];
    let current_values = [
        &current.author,
        &current.title,
        &current.year,
        &current.publication,
        &current.doi,
        &current.url,
    ];
    let values = [
        &updated.author,
        &updated.title,
        &updated.year,
        &updated.publication,
        &updated.doi,
        &updated.url,
    ];
    let mut edits = Vec::new();
    let mut consumed = [false; 6];
    let mut position = from;
    while position < end {
        let remaining = &source[position..end];
        let trimmed = remaining.trim_start_matches([',', ' ', '\r', '\n', '\t']);
        if trimmed.is_empty() {
            break;
        }
        let field_start = end - trimmed.len();
        let equals = field_start + trimmed.find('=').ok_or("Campo BibTeX sin valor.")?;
        let name = source[field_start..equals].trim_end();
        let value = source[equals + 1..end].trim_start();
        let start = end - value.len();
        let last = match value.as_bytes().first() {
            Some(b'{' | b'"') => {
                let close = if value.starts_with('{') { b'}' } else { b'"' };
                delimiter_end(source, start, close).ok_or("Campo BibTeX sin cerrar.")? + 1
            }
            _ => start + value.split(',').next().unwrap_or("").trim_end().len(),
        };
        if last <= position || last > end {
            return Err("Campo BibTeX no válido.");
        }
        position = last;
        let index = names
            .iter()
            .position(|known| name.eq_ignore_ascii_case(known))
            .or_else(|| {
                ["journal", "publisher", "booktitle", "organization"]
                    .iter()
                    .any(|known| name.eq_ignore_ascii_case(known))
                    .then_some(3)
            });
        if let Some(index) = index {
            if consumed[index] {
                return Err("Hay campos BibTeX duplicados.");
            }
            consumed[index] = true;
            if index == 3 && current.kind != updated.kind {
                edits.push((
                    field_start..field_start + name.len(),
                    names[index].to_owned(),
                ));
            }
            if current_values[index] != values[index] {
                edits.push((start..last, bibtex_value(values[index])?));
            }
        }
        if source[position..end].trim_start().starts_with('#') {
            return Err("La edición manual de campos BibTeX concatenados no es compatible.");
        }
    }
    let mut extra = String::new();
    let newline = if source.contains("\r\n") {
        "\r\n"
    } else {
        "\n"
    };
    for (index, value) in values.into_iter().enumerate() {
        if !consumed[index] && current_values[index] != value && !value.is_empty() {
            use std::fmt::Write;
            let _ = write!(
                extra,
                ",{newline}  {} = {}",
                names[index],
                bibtex_value(value)?
            );
        }
    }
    if !extra.is_empty() {
        let insertion = source[..end].trim_end().trim_end_matches(',').len();
        edits.push((insertion..insertion, extra));
    }
    edits.sort_by_key(|(range, _)| range.start);
    Ok(edits)
}

fn bibtex_value(value: &str) -> Result<String, &'static str> {
    let wrapped = format!("{{{value}}}");
    if delimiter_end(&wrapped, 0, b'}') == Some(wrapped.len() - 1) {
        Ok(wrapped)
    } else {
        Err("Las llaves del campo BibTeX no están equilibradas.")
    }
}

fn delimiter_end(text: &str, start: usize, close: u8) -> Option<usize> {
    let (mut braces, mut escaped, mut quoted) = (0usize, false, false);
    for (i, ch) in text.bytes().enumerate().skip(start + 1) {
        if escaped {
            escaped = false;
            continue;
        }
        match ch {
            b'\\' => escaped = true,
            b'{' => braces += 1,
            b'}' if braces > 0 => braces -= 1,
            b'"' if braces == 0 && close != b'"' => quoted = !quoted,
            value if value == close && braces == 0 && !quoted => return Some(i),
            _ => {}
        }
    }
    None
}

pub fn citation_preview(
    entry: &BibliographyEntry,
    style: CitationStyle,
    number: usize,
) -> (String, String) {
    let name = entry.author.split(" and ").next().unwrap_or("").trim();
    let surname = if name.is_empty() {
        "Anónimo"
    } else {
        name.split_once(',').map_or_else(
            || name.split_whitespace().last().unwrap_or(name),
            |(last, _)| last,
        )
    };
    let year = if entry.year.is_empty() {
        "s. f."
    } else {
        &entry.year
    };
    let publication = if entry.publication.is_empty() {
        String::new()
    } else {
        format!(" {}", entry.publication)
    };
    let identifier = if !entry.doi.is_empty() {
        format!(" https://doi.org/{}", entry.doi)
    } else if !entry.url.is_empty() {
        format!(" {}", entry.url)
    } else {
        String::new()
    };
    let author = if entry.author.is_empty() {
        "Anónimo"
    } else {
        &entry.author
    };
    match style {
        CitationStyle::Apa => (
            format!("({surname}, {year})"),
            format!(
                "{author} ({year}). {}.{publication}{identifier}",
                entry.title
            ),
        ),
        CitationStyle::Ieee => (
            format!("[{number}]"),
            format!(
                "[{number}] {author}, “{}”,{publication} {year}.{identifier}",
                entry.title
            ),
        ),
        CitationStyle::Bibtex => {
            let (kind, venue) = bibtex_names(entry.kind);
            let fields = [
                ("author", &entry.author),
                ("title", &entry.title),
                ("year", &entry.year),
                (venue, &entry.publication),
                ("doi", &entry.doi),
                ("url", &entry.url),
            ];
            let mut formatted = format!("@{kind}{{{},\n", entry.key);
            for (key, value) in fields.into_iter().filter(|(_, value)| !value.is_empty()) {
                use std::fmt::Write;
                let _ = writeln!(formatted, "  {key} = {{{value}}},");
            }
            formatted.push('}');
            (format!("\\cite{{{}}}", entry.key), formatted)
        }
    }
}

struct Citation<'a> {
    command: Range<usize>,
    keys: Vec<(&'a str, Range<usize>)>,
    commas: Vec<Range<usize>>,
}

fn citations(source: &str) -> impl Iterator<Item = Citation<'_>> {
    commands(source).into_iter().filter_map(|command| {
        if !is_citation(command.name) {
            return None;
        }
        let argument = cite_argument(source, command.span.end)?;
        let mut keys = Vec::new();
        let mut commas = Vec::new();
        let mut at = argument.start;
        while at < argument.end {
            let byte = source.as_bytes()[at];
            if byte == b'%' {
                at += source[at..argument.end]
                    .find('\n')
                    .unwrap_or(argument.end - at);
            } else if byte == b',' {
                commas.push(at..at + 1);
                at += 1;
            } else if byte.is_ascii_whitespace() {
                at += 1;
            } else {
                let start = at;
                while at < argument.end
                    && !matches!(
                        source.as_bytes()[at],
                        b',' | b'%' | b' ' | b'\n' | b'\r' | b'\t'
                    )
                {
                    at += 1;
                }
                keys.push((&source[start..at], start..at));
            }
        }
        Some(Citation {
            command: command.span.start..argument.end + 1,
            keys,
            commas,
        })
    })
}

pub fn citation_usages(source: &str, key: &str) -> Vec<Range<usize>> {
    citations(source)
        .flat_map(|citation| {
            citation
                .keys
                .into_iter()
                .filter_map(move |(name, span)| (name == key).then_some(span))
        })
        .collect()
}

pub fn rewrite_citations(source: &str, old: &str, new: Option<&str>) -> Option<String> {
    let mut edits = Vec::new();
    for citation in citations(source) {
        if !citation.keys.iter().any(|(key, _)| *key == old) {
            continue;
        }
        if new.is_none() && citation.keys.iter().all(|(key, _)| *key == old) {
            let replacement = source[citation.command.clone()]
                .split_inclusive('\n')
                .filter_map(|line| {
                    line.char_indices()
                        .find(|(i, ch)| *ch == '%' && !line[..*i].ends_with('\\'))
                        .map(|(at, _)| &line[at..])
                })
                .collect();
            edits.push(SourceEdit {
                span: citation.command,
                replacement,
            });
            continue;
        }
        let mut written = false;
        let preserve_first =
            new.is_some_and(|new| !citation.keys.iter().any(|(key, _)| *key == new));
        let mut commas = citation.commas;
        for (key, span) in citation.keys {
            if key != old {
                continue;
            }
            if preserve_first && !written {
                edits.push(SourceEdit {
                    span,
                    replacement: new.unwrap_or_default().to_owned(),
                });
                written = true;
            } else {
                if let Some(index) = commas
                    .iter()
                    .position(|comma| comma.start >= span.end)
                    .or_else(|| commas.iter().rposition(|comma| comma.end <= span.start))
                {
                    edits.push(SourceEdit {
                        span: commas.remove(index),
                        replacement: String::new(),
                    });
                }
                edits.push(SourceEdit {
                    span,
                    replacement: String::new(),
                });
            }
        }
    }
    apply_surgical_edits(source, &edits)
}

const BIBLIOGRAPHY_START: &str = "% TeXSync bibliography\n";
const BIBLIOGRAPHY_END: &str = "% End TeXSync bibliography\n";

pub fn rewrite_citation_source(
    source: &str,
    old: &str,
    new: Option<&str>,
    rename: bool,
) -> Option<String> {
    let mut updated = rewrite_citations(source, old, new)?;
    let marker = format!("% TeXSync citation {old}\n");
    if let Some(at) = updated.find(&marker) {
        let start = at + marker.len();
        let end = start + updated[start..].find('\n')? + 1;
        if rename {
            let new = new?;
            let definition = updated[start..end].replacen(
                &format!("\\bibitem{{{old}}}"),
                &format!("\\bibitem{{{new}}}"),
                1,
            );
            updated.replace_range(at..end, &format!("% TeXSync citation {new}\n{definition}"));
        } else {
            updated.replace_range(at..end, "");
        }
    }
    if let Some(start) = updated.find(BIBLIOGRAPHY_START)
        && let Some(length) = updated[start..].find(BIBLIOGRAPHY_END)
    {
        let end = start + length + BIBLIOGRAPHY_END.len();
        if !commands(&updated[start..end])
            .iter()
            .any(|command| command.name == "bibitem")
        {
            updated.replace_range(start..end, "");
        }
    }
    Some(updated)
}

pub fn insert_external_citation(source: &str, offset: usize, key: &str) -> Option<String> {
    if !BibliographyEntry::valid_key(key) {
        return None;
    }
    let tokens = commands(source);
    let body_start = tokens
        .iter()
        .find(|c| c.name == "begin" && super::syntax::environment(source, c) == Some("document"))
        .and_then(|c| super::syntax::group(source, c.span.end, b'{', b'}'))
        .map_or(0, |body| body.end + 1);
    let body_end = tokens
        .iter()
        .rfind(|c| c.name == "end" && super::syntax::environment(source, c) == Some("document"))
        .map_or(source.len(), |c| c.span.start);
    let at = if offset == u32::MAX as usize {
        body_end
    } else {
        offset
    };
    if body_start > body_end || !source.is_char_boundary(at) {
        return None;
    }
    let at = at.clamp(body_start, body_end);
    let mut updated = source.to_owned();
    updated.insert_str(at, &format!("\\cite{{{key}}}"));
    Some(updated)
}

pub fn insert_citation_reference(
    source: &str,
    offset: usize,
    entry: &BibliographyEntry,
    style: CitationStyle,
) -> Option<String> {
    use super::syntax::{environment, group};
    let tokens = commands(source);
    let body = tokens
        .iter()
        .find(|c| c.name == "begin" && environment(source, c) == Some("document"))?;
    let end = tokens
        .iter()
        .rfind(|c| c.name == "end" && environment(source, c) == Some("document"))?
        .span
        .start;
    let body_start = group(source, body.span.end, b'{', b'}')?.end + 1;
    let offset = if offset == u32::MAX as usize {
        end
    } else {
        offset
    };
    if !source.is_char_boundary(offset) {
        return None;
    }
    let at = offset.clamp(body_start, end);
    let mut updated = source.to_owned();
    if !tokens.iter().any(|c| {
        c.name == "bibitem"
            && super::syntax::argument(source, c.span.end)
                .is_some_and(|span| source[span].trim() == entry.key)
    }) {
        let position = tokens
            .iter()
            .rfind(|c| c.name == "end" && environment(source, c) == Some("thebibliography"))
            .map(|c| c.span.start);
        let (_, detail) = citation_preview(
            entry,
            if style == CitationStyle::Bibtex {
                CitationStyle::Apa
            } else {
                style
            },
            1,
        );
        let mut line = format!(
            "% TeXSync citation {}\n\\bibitem{{{}}} ",
            entry.key, entry.key
        );
        super::escape(&mut line, &detail.replace(['\n', '\r'], " "));
        line.push('\n');
        if let Some(position) = position {
            updated.insert_str(position, &line);
        } else {
            updated.insert_str(
                end,
                &format!("\n{BIBLIOGRAPHY_START}\\begin{{thebibliography}}{{99}}\n{line}\\end{{thebibliography}}\n{BIBLIOGRAPHY_END}"),
            );
        }
    }
    updated.insert_str(at, &format!("\\cite{{{}}}", entry.key));
    Some(updated)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rename_and_delete_preserve_comments_and_verbatim() {
        let source = "\\usepackage{custom}\n% \\cite{old}\n\\citep*[p. 2]{a, % note\n old,b}\n\\verb|\\cite{old}|\n\\cite{old}";
        let renamed = rewrite_citations(source, "old", Some("new")).unwrap();
        assert_eq!(citation_usages(&renamed, "new").len(), 2);
        assert!(renamed.contains("a, % note\n new,b"));
        let deleted = rewrite_citations(&renamed, "new", None).unwrap();
        assert!(deleted.contains("{a, % note\n b}"));
        assert!(deleted.ends_with('\n'));
        assert!(deleted.contains("\\verb|\\cite{old}|"));
    }

    #[test]
    fn formats_all_styles_and_round_trips_bibtex() {
        let entry = parse_bibtex("@article{diaz2026, author={Díaz, Ana}, title={Un {ejemplo}}, year=2026, journal={Revista}}").unwrap().remove(0);
        assert_eq!(
            citation_preview(&entry, CitationStyle::Apa, 2).0,
            "(Díaz, 2026)"
        );
        assert_eq!(citation_preview(&entry, CitationStyle::Ieee, 2).0, "[2]");
        let (_, formatted) = citation_preview(&entry, CitationStyle::Bibtex, 1);
        assert_eq!(parse_bibtex(&formatted).unwrap(), [entry]);
    }
}
