use texsync_ir::{Formula, MathAtom};

pub struct MathRun {
    pub text: String,
    pub x: f32,
    pub baseline: f32,
    pub size: f32,
}

pub struct MathDisplay {
    pub runs: Vec<MathRun>,
    pub width: f32,
    pub ascent: f32,
    pub descent: f32,
}

pub fn arrange_formula(
    formula: &Formula,
    size: f32,
    measure: &impl Fn(&str, f32) -> f32,
) -> MathDisplay {
    match formula {
        Formula::Expression(text) => text_run(text, size, measure),
        Formula::Composition(atoms) => arrange_atoms(atoms, size, measure),
        Formula::Fraction {
            numerator,
            denominator,
        } => fraction(
            text_run(numerator, size * 0.85, measure),
            text_run(denominator, size * 0.85, measure),
            size,
            measure,
        ),
        Formula::SquareRoot(text) => root(text_run(text, size, measure), size, measure),
    }
}

fn text_run(text: &str, size: f32, measure: &impl Fn(&str, f32) -> f32) -> MathDisplay {
    MathDisplay {
        runs: vec![MathRun {
            text: text.into(),
            x: 0.0,
            baseline: 0.0,
            size,
        }],
        width: measure(text, size),
        ascent: size * 0.84,
        descent: size * 0.23,
    }
}

impl MathDisplay {
    fn place(&mut self, child: Self, x: f32, y: f32) {
        self.width = self.width.max(x + child.width);
        self.ascent = self.ascent.max(child.ascent - y);
        self.descent = self.descent.max(child.descent + y);
        self.runs.extend(child.runs.into_iter().map(|mut run| {
            run.x += x;
            run.baseline += y;
            run
        }));
    }
}

fn arrange_atoms(
    atoms: &[MathAtom],
    size: f32,
    measure: &impl Fn(&str, f32) -> f32,
) -> MathDisplay {
    let mut result = MathDisplay {
        runs: Vec::new(),
        width: 0.0,
        ascent: 0.0,
        descent: 0.0,
    };
    let mut symbols = String::new();
    for atom in atoms {
        if let MathAtom::Symbol(symbol) = atom {
            if "+=−<>".contains(*symbol) {
                symbols.push(' ');
                symbols.push(*symbol);
                symbols.push(' ');
            } else {
                symbols.push(*symbol);
            }
            continue;
        }
        if !symbols.is_empty() {
            result.place(text_run(&symbols, size, measure), result.width, 0.0);
            symbols.clear();
        }
        result.place(arrange_atom(atom, size, measure), result.width, 0.0);
    }
    if !symbols.is_empty() {
        result.place(text_run(&symbols, size, measure), result.width, 0.0);
    }
    result
}

fn arrange_atom(atom: &MathAtom, size: f32, measure: &impl Fn(&str, f32) -> f32) -> MathDisplay {
    match atom {
        MathAtom::Symbol(symbol) => text_run(&symbol.to_string(), size, measure),
        MathAtom::Group(items) => arrange_atoms(items, size, measure),
        MathAtom::Fraction(top, bottom) => fraction(
            arrange_atoms(top, size * 0.85, measure),
            arrange_atoms(bottom, size * 0.85, measure),
            size,
            measure,
        ),
        MathAtom::Root(items) => root(arrange_atoms(items, size, measure), size, measure),
        MathAtom::Script { base, lower, upper } => {
            let mut base = arrange_atom(base, size, measure);
            let x = base.width + size * 0.04;
            if let Some(lower) = lower {
                base.place(arrange_atoms(lower, size * 0.7, measure), x, size * 0.27);
            }
            if let Some(upper) = upper {
                base.place(arrange_atoms(upper, size * 0.7, measure), x, -size * 0.52);
            }
            base
        }
    }
}

fn rule(width: f32, size: f32, measure: &impl Fn(&str, f32) -> f32) -> MathDisplay {
    let segment = "─";
    let segment_width = measure(segment, size).max(1.0);
    text_run(
        &segment.repeat((width / segment_width).ceil().max(1.0) as usize),
        size,
        measure,
    )
}

fn fraction(
    top: MathDisplay,
    bottom: MathDisplay,
    size: f32,
    measure: &impl Fn(&str, f32) -> f32,
) -> MathDisplay {
    let mut line = rule(top.width.max(bottom.width) + size * 0.18, size, measure);
    let baseline = -size * 0.27;
    // The horizontal glyph sits above its own baseline.
    if let Some(bar) = line.runs.first_mut() {
        bar.baseline = baseline + size * 0.31;
    }
    let top_y = baseline - size * 0.13 - top.descent;
    let bottom_y = baseline + size * 0.13 + bottom.ascent;
    let top_x = (line.width - top.width) / 2.0;
    let bottom_x = (line.width - bottom.width) / 2.0;
    line.place(top, top_x, top_y);
    line.place(bottom, bottom_x, bottom_y);
    line
}

fn root(body: MathDisplay, size: f32, measure: &impl Fn(&str, f32) -> f32) -> MathDisplay {
    let mut stem = text_run("√", size, measure);
    let x = stem.width;
    let bar_y = -body.ascent - size * 0.08 + size * 0.31;
    let bar = rule(body.width, size, measure);
    stem.place(body, x, 0.0);
    stem.place(bar, x, bar_y);
    stem
}

#[cfg(test)]
mod tests {
    use super::*;

    fn measure(text: &str, size: f32) -> f32 {
        text.chars().count() as f32 * size
    }

    #[test]
    fn fraction_places_text_on_opposite_sides_of_the_rule() {
        let display = arrange_formula(
            &Formula::Fraction {
                numerator: "12".into(),
                denominator: "3".into(),
            },
            12.0,
            &measure,
        );
        let [bar, top, bottom] = display.runs.as_slice() else {
            panic!("expected the rule, numerator and denominator");
        };
        assert!(bar.text.chars().all(|glyph| glyph == '─'));
        assert_eq!((top.text.as_str(), bottom.text.as_str()), ("12", "3"));
        assert!(top.baseline < bar.baseline && bar.baseline < bottom.baseline);
        assert!(top.x < bottom.x);
    }

    #[test]
    fn empty_composition_and_empty_fraction_operands_are_safe() {
        let empty = arrange_formula(&Formula::Composition(Vec::new()), 12.0, &measure);
        assert!(empty.runs.is_empty());
        assert_eq!(empty.width, 0.0);

        let fraction = Formula::Composition(vec![MathAtom::Fraction(Vec::new(), Vec::new())]);
        let display = arrange_formula(&fraction, 12.0, &measure);
        let [bar] = display.runs.as_slice() else {
            panic!("expected only the fraction rule");
        };
        assert_eq!(bar.text, "─");
        assert!(display.width > 0.0);
    }
}
