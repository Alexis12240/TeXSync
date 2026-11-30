//! Bounded exchange of causal deltas for replicas of a TeXSync document.

use texsync_ir::{Document, Frontier};

const MAX_DELTA_BYTES: usize = 16 * 1024 * 1024;
const MAX_DELTA_RECORDS: usize = 4_096;

#[derive(Debug, PartialEq, Eq)]
pub enum SyncError {
    DeltaTooLarge,
    InvalidDocumentDelta,
}

pub fn missing_delta(document: &mut Document, peer: &Frontier) -> Result<Vec<Vec<u8>>, SyncError> {
    let records = document
        .delta_since(peer)
        .map_err(|_| SyncError::InvalidDocumentDelta)?;
    check_size(&records)?;
    Ok(records)
}

pub fn integrate_delta(document: &mut Document, records: &[Vec<u8>]) -> Result<(), SyncError> {
    check_size(records)?;
    document
        .apply_delta(records)
        .map_err(|_| SyncError::InvalidDocumentDelta)
}

fn check_size(records: &[Vec<u8>]) -> Result<(), SyncError> {
    if records.len() > MAX_DELTA_RECORDS {
        return Err(SyncError::DeltaTooLarge);
    }
    let mut remaining = MAX_DELTA_BYTES;
    for record in records {
        remaining = remaining
            .checked_sub(record.len())
            .ok_or(SyncError::DeltaTooLarge)?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn disconnected_edits_converge_and_duplicate_delivery_is_idempotent() {
        let mut a = Document::default();
        a.set_text("Inicio\nFinal");
        let mut b = a.fork();

        a.set_text("Inicio de Ana\nFinal");
        b.set_text("Inicio\nFinal de Beto");
        let from_a = missing_delta(&mut a, &b.frontier()).unwrap();
        let from_b = missing_delta(&mut b, &a.frontier()).unwrap();
        assert!(!from_a.is_empty());
        assert!(!from_b.is_empty());

        integrate_delta(&mut a, &from_b).unwrap();
        integrate_delta(&mut b, &from_a).unwrap();
        assert_eq!(a.text(), "Inicio de Ana\nFinal de Beto");
        assert_eq!(a.text(), b.text());
        assert_eq!(a.frontier(), b.frontier());
        let merged_revision = a.revision();
        integrate_delta(&mut a, &from_b).unwrap();
        assert_eq!(a.revision(), merged_revision);
        assert!(missing_delta(&mut a, &b.frontier()).unwrap().is_empty());
    }

    #[test]
    fn out_of_order_changes_converge_after_missing_predecessors_arrive() {
        let mut a = Document::default();
        a.set_text("base");
        let mut b = a.fork();
        let base = b.frontier();
        a.set_text("base α");
        let first = missing_delta(&mut a, &base).unwrap();
        let intermediate = a.frontier();
        a.set_text("base α β");
        let second = missing_delta(&mut a, &intermediate).unwrap();

        integrate_delta(&mut b, &second).unwrap();
        integrate_delta(&mut b, &first).unwrap();
        assert_eq!(a.text(), b.text());
        assert_eq!(a.frontier(), b.frontier());
    }

    #[test]
    fn academic_anchor_stays_at_the_gap_after_its_character_is_deleted() {
        use texsync_ir::{AcademicBlock, Formula};

        for (text, deletion, remaining, position) in [
            ("ABC", 0..1, "BC", 0),
            ("áBC", 0.."á".len(), "BC", 0),
            ("áBC", "á".len().."áB".len(), "áC", "á".len()),
            ("áBC", 0.."áB".len(), "C", 0),
            ("ABá", 2.."ABá".len(), "AB", 2),
            ("á", 0.."á".len(), "", 0),
        ] {
            let mut author = Document::default();
            author.set_text(text);
            let mut editor = author.fork();
            let formula = AcademicBlock::Equation(Formula::Expression("x".into()));
            author
                .insert_academic(deletion.end, formula.clone())
                .unwrap();
            let mut local = author.fork();
            local.replace_text(deletion.clone(), "").unwrap();
            editor.replace_text(deletion, "").unwrap();
            let from_author = missing_delta(&mut author, &editor.frontier()).unwrap();
            let from_editor = missing_delta(&mut editor, &author.frontier()).unwrap();
            integrate_delta(&mut author, &from_editor).unwrap();
            integrate_delta(&mut editor, &from_author).unwrap();

            for replica in [&author, &editor, &local] {
                assert_eq!(replica.text(), remaining);
                let entry = &replica.academic()[0];
                assert_eq!(entry.block, formula);
                assert_eq!(entry.position, position, "after editing {text:?}");
            }
            assert_eq!(author.frontier(), editor.frontier());
        }
    }

    #[test]
    fn corrupt_or_foreign_changes_leave_the_replica_unchanged() {
        let mut a = Document::default();
        a.set_text("propio");
        let before = a.frontier();
        let mut b = a.fork();
        b.set_text("dato válido");
        let mut corrupted = missing_delta(&mut b, &before).unwrap();
        corrupted.push(b"invalid".to_vec());
        assert_eq!(
            integrate_delta(&mut a, &corrupted),
            Err(SyncError::InvalidDocumentDelta)
        );
        let mut foreign = Document::default();
        foreign.set_text("externo");
        assert_eq!(
            missing_delta(&mut foreign, &before),
            Err(SyncError::InvalidDocumentDelta)
        );
        assert_eq!(a.text(), "propio");
        assert_eq!(a.frontier(), before);
    }

    #[test]
    fn academic_content_keeps_its_position_across_replica_text_edits() {
        use texsync_ir::{AcademicBlock, Formula};

        let mut a = Document::default();
        a.set_text("Este texto");
        let mut b = a.fork();
        let formula = AcademicBlock::Equation(Formula::Expression("E = mc²".into()));
        a.insert_academic("Este ".len(), formula.clone()).unwrap();
        b.replace_text(0..0, "Aquí: ").unwrap();
        let from_a = missing_delta(&mut a, &b.frontier()).unwrap();
        let from_b = missing_delta(&mut b, &a.frontier()).unwrap();
        integrate_delta(&mut a, &from_b).unwrap();
        integrate_delta(&mut b, &from_a).unwrap();

        for replica in [&a, &b] {
            let entry = &replica.academic()[0];
            assert_eq!(entry.block, formula);
            assert_eq!(entry.position, "Aquí: Este ".len());
        }
        assert_eq!(a.frontier(), b.frontier());
    }
}
