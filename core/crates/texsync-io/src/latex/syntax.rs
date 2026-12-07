// SPDX-License-Identifier: Apache-2.0
use std::ops::Range;

pub(super) const LITERAL_ENVS: &[&str] =
    &["verbatim", "verbatim*", "lstlisting", "minted", "Verbatim"];

#[derive(Clone)]
pub(super) struct Command<'a> {
    pub name: &'a str,
    pub span: Range<usize>,
}

pub(super) fn skip_trivia(source: &str, mut at: usize) -> usize {
    loop {
        let rest = &source[at..];
        at += rest.len()
            - rest
                .trim_start_matches(|ch: char| ch.is_ascii_whitespace())
                .len();
        if source.as_bytes().get(at) != Some(&b'%') {
            return at;
        }
        at += source[at..].find('\n').unwrap_or(source.len() - at);
    }
}

pub(super) fn group(source: &str, offset: usize, open: u8, close: u8) -> Option<Range<usize>> {
    let at = skip_trivia(source, offset);
    let bytes = source.as_bytes();
    if bytes.get(at) != Some(&open) {
        return None;
    }
    let mut level = 1;
    let mut braces = 0usize;
    let mut index = at + 1;
    while let Some(&byte) = bytes.get(index) {
        match byte {
            b'\\' => index += 1,
            b'%' => index += source[index..].find('\n').unwrap_or(source.len() - index),
            b'{' if open == b'[' => braces += 1,
            b'}' if open == b'[' => braces = braces.saturating_sub(1),
            ch if braces == 0 && ch == open => level += 1,
            ch if braces == 0 && ch == close => {
                level -= 1;
                if level == 0 {
                    return Some(at + 1..index);
                }
            }
            _ => {}
        }
        index += 1;
    }
    None
}

pub(super) fn argument(source: &str, at: usize) -> Option<Range<usize>> {
    let after_options = group(source, at, b'[', b']').map_or(at, |range| range.end + 1);
    group(source, after_options, b'{', b'}')
}

pub(super) fn commands(source: &str) -> Vec<Command<'_>> {
    let mut found = Vec::new();
    let bytes = source.as_bytes();
    let mut at = 0;
    while let Some(&byte) = bytes.get(at) {
        match byte {
            b'%' => at += source[at..].find('\n').unwrap_or(source.len() - at),
            b'\\' => {
                let start = at;
                at += 1;
                while bytes.get(at).is_some_and(u8::is_ascii_alphabetic) {
                    at += 1;
                }
                if at == start + 1 {
                    at += source[at..].chars().next().map_or(0, char::len_utf8);
                    continue;
                }
                if bytes.get(at) == Some(&b'*') {
                    at += 1;
                }
                let name = &source[start + 1..at];
                found.push(Command {
                    name,
                    span: start..at,
                });
                if matches!(name, "verb" | "verb*") {
                    let line = source[at..].split('\n').next().unwrap_or_default();
                    if let Some(delimiter) = line.chars().next() {
                        let length = delimiter.len_utf8();
                        at += line[length..]
                            .find(delimiter)
                            .map_or(line.len(), |end| end + 2 * length);
                    }
                } else if name == "begin"
                    && let Some(environment) = group(source, at, b'{', b'}')
                    && LITERAL_ENVS.contains(&source[environment.clone()].trim())
                {
                    let marker = format!("\\end{{{}}}", source[environment.clone()].trim());
                    at = environment.end + 1;
                    at += source[at..].find(&marker).unwrap_or(source.len() - at);
                }
            }
            _ => at += 1,
        }
    }
    found
}

pub(super) fn environment<'a>(source: &'a str, command: &Command<'_>) -> Option<&'a str> {
    matches!(command.name, "begin" | "end")
        .then(|| group(source, command.span.end, b'{', b'}'))
        .flatten()
        .map(|span| source[span].trim())
}
