use serde::{Deserialize, Serialize};

use crate::academic::is_math_symbol;

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum MathAtom {
    Symbol(char),
    Group(Vec<Self>),
    Fraction(Vec<Self>, Vec<Self>),
    Root(Vec<Self>),
    Script {
        base: Box<Self>,
        lower: Option<Vec<Self>>,
        upper: Option<Vec<Self>>,
    },
}

pub(crate) fn valid_math_tree(atoms: &[MathAtom]) -> bool {
    fn sequence(atoms: &[MathAtom], depth: usize, budget: &mut usize) -> bool {
        if depth > 24 || atoms.is_empty() || atoms.len() > *budget {
            return false;
        }
        *budget -= atoms.len();
        atoms.iter().all(|atom| match atom {
            MathAtom::Symbol(c) => is_math_symbol(*c),
            MathAtom::Group(items) | MathAtom::Root(items) => sequence(items, depth + 1, budget),
            MathAtom::Fraction(top, bottom) => {
                sequence(top, depth + 1, budget) && sequence(bottom, depth + 1, budget)
            }
            MathAtom::Script { base, lower, upper } => {
                (lower.is_some() || upper.is_some())
                    && sequence(std::slice::from_ref(base.as_ref()), depth + 1, budget)
                    && lower
                        .as_ref()
                        .is_none_or(|items| sequence(items, depth + 1, budget))
                    && upper
                        .as_ref()
                        .is_none_or(|items| sequence(items, depth + 1, budget))
            }
        })
    }
    sequence(atoms, 0, &mut 176)
}

/// Describes a formula on surfaces that only receive a linear text label.
pub fn math_label(atoms: &[MathAtom]) -> String {
    fn append(text: &mut String, atoms: &[MathAtom]) {
        for atom in atoms {
            match atom {
                MathAtom::Symbol(c) => text.push(*c),
                MathAtom::Group(items) => append(text, items),
                MathAtom::Fraction(top, bottom) => {
                    text.push('(');
                    append(text, top);
                    text.push_str(")/(");
                    append(text, bottom);
                    text.push(')');
                }
                MathAtom::Root(items) => {
                    text.push_str("√(");
                    append(text, items);
                    text.push(')');
                }
                MathAtom::Script { base, lower, upper } => {
                    append(text, std::slice::from_ref(base.as_ref()));
                    for (items, digits) in
                        [(lower, crate::SUBSCRIPTS), (upper, crate::SUPERSCRIPTS)]
                    {
                        if let Some(items) = items {
                            if let [MathAtom::Symbol(c)] = items.as_slice() {
                                let script = c
                                    .to_digit(10)
                                    .and_then(|n| digits.chars().nth(n as usize))
                                    .or_else(|| match (digits == crate::SUBSCRIPTS, c) {
                                        (true, 'p') => Some('ₚ'),
                                        (true, 'i') => Some('ᵢ'),
                                        _ => None,
                                    });
                                if let Some(script) = script {
                                    text.push(script);
                                    continue;
                                }
                            }
                            text.push('[');
                            append(text, items);
                            text.push(']');
                        }
                    }
                }
            }
        }
    }
    let mut text = String::new();
    append(&mut text, atoms);
    text
}
