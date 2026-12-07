// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! CRDT persistence, snapshot replication, and causal head tracking for `texsync-sync`.
//!
//! Designed to complement (without duplicating) `texsync-ir/src/automerge_bridge.rs`:
//! - `texsync-ir::automerge_bridge` handles inline formatting marks, cursor anchors,
//!   and IR manifest reconciliation.
//! - `texsync-sync::automerge_store` handles document persistence (`save`/`load`),
//!   concurrent replica `merge`, and deterministic `heads` tracking via:
//!   - [`CrdtDocumentStore`] trait
//!   - [`InMemoryCrdtStore`] pure-`std` causal LWW-DAG store (default offline build)
//!   - [`AutomergeCrdtStore`] (`#[cfg(feature = "automerge-crdt")]`) backed by real
//!     `automerge::AutoCommit`

use std::collections::{BTreeMap, BTreeSet};
use std::fmt;

/// Magic header for [`InMemoryCrdtStore`] binary snapshots.
const SNAPSHOT_MAGIC: &[u8; 8] = b"TXCRDT01";

/// Deterministic hexadecimal identifier of a CRDT causal head (change hash).
#[derive(Debug, Clone, PartialEq, Eq, PartialOrd, Ord, Hash)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct CrdtHead(pub String);

impl CrdtHead {
    /// Creates a new [`CrdtHead`] from a hex string.
    #[must_use]
    pub fn new(hash: impl Into<String>) -> Self {
        Self(hash.into())
    }

    /// Returns the underlying hex string slice.
    #[must_use]
    pub fn as_str(&self) -> &str {
        &self.0
    }
}

impl fmt::Display for CrdtHead {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.0)
    }
}

/// Serialized CRDT document snapshot paired with its causal frontier (`heads`).
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct CrdtSnapshot {
    /// Logical document identifier.
    pub doc_id: String,
    /// Sorted, deduplicated causal frontier heads at the time of snapshot.
    pub heads: Vec<CrdtHead>,
    /// Opaque binary payload suitable for [`CrdtDocumentStore::load`] or [`CrdtDocumentStore::merge`].
    pub payload: Vec<u8>,
}

/// Errors produced by [`CrdtDocumentStore`] operations.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CrdtStoreError {
    /// Document identifier does not exist in the store.
    DocumentNotFound(String),
    /// Binary snapshot payload is truncated, malformed, or has an invalid header.
    CorruptSnapshot(String),
    /// Operation arguments (e.g. empty document ID, actor ID, or key) are invalid.
    InvalidOperation(String),
    /// Underlying CRDT backend reported an error.
    BackendError(String),
}

impl fmt::Display for CrdtStoreError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::DocumentNotFound(id) => write!(f, "CRDT document not found: {id}"),
            Self::CorruptSnapshot(msg) => write!(f, "corrupt CRDT snapshot: {msg}"),
            Self::InvalidOperation(msg) => write!(f, "invalid CRDT operation: {msg}"),
            Self::BackendError(msg) => write!(f, "CRDT backend error: {msg}"),
        }
    }
}

impl std::error::Error for CrdtStoreError {}

/// Persistence and replication contract for CRDT-backed TeXSync documents.
///
/// Methods take `&mut self` where needed so `automerge::AutoCommit` (`save`, `merge`,
/// `get_heads`) integrates directly without interior-mutability overhead.
pub trait CrdtDocumentStore {
    /// Serializes the full CRDT document history into a [`CrdtSnapshot`].
    ///
    /// # Errors
    ///
    /// Returns [`CrdtStoreError::DocumentNotFound`] if `doc_id` is absent.
    fn save(&mut self, doc_id: &str) -> Result<CrdtSnapshot, CrdtStoreError>;

    /// Loads (or replaces) `doc_id` from a serialized binary snapshot and returns its `heads`.
    ///
    /// # Errors
    ///
    /// Returns [`CrdtStoreError::CorruptSnapshot`] or [`CrdtStoreError::BackendError`]
    /// if `bytes` cannot be decoded.
    fn load(&mut self, doc_id: &str, bytes: &[u8]) -> Result<Vec<CrdtHead>, CrdtStoreError>;

    /// Merges a remote binary snapshot into `doc_id` (creating it if absent) and
    /// returns the post-merge causal frontier `heads`.
    ///
    /// # Errors
    ///
    /// Returns [`CrdtStoreError::CorruptSnapshot`] or [`CrdtStoreError::BackendError`]
    /// if `remote_bytes` cannot be decoded or merged.
    fn merge(&mut self, doc_id: &str, remote_bytes: &[u8])
        -> Result<Vec<CrdtHead>, CrdtStoreError>;

    /// Returns the current sorted causal frontier `heads` for `doc_id`.
    ///
    /// # Errors
    ///
    /// Returns [`CrdtStoreError::DocumentNotFound`] if `doc_id` is absent.
    fn get_heads(&mut self, doc_id: &str) -> Result<Vec<CrdtHead>, CrdtStoreError>;

    /// Commits a key-value update on `doc_id` authored by `actor_id` (creating the
    /// document if it does not yet exist) and returns the updated `heads`.
    ///
    /// # Errors
    ///
    /// Returns [`CrdtStoreError::InvalidOperation`] or [`CrdtStoreError::BackendError`].
    fn apply_put(
        &mut self,
        doc_id: &str,
        actor_id: &str,
        key: &str,
        value: &str,
    ) -> Result<Vec<CrdtHead>, CrdtStoreError>;

    /// Reads the current converged value for `key` in `doc_id`.
    ///
    /// # Errors
    ///
    /// Returns [`CrdtStoreError::DocumentNotFound`] if `doc_id` is absent.
    fn get_value(&self, doc_id: &str, key: &str) -> Result<Option<String>, CrdtStoreError>;

    /// Lists all document IDs currently stored, in sorted order.
    fn list_documents(&self) -> Vec<String>;
}

/// Internal causal operation record for [`InMemoryCrdtStore`].
#[derive(Debug, Clone, PartialEq, Eq)]
struct CrdtOp {
    head: CrdtHead,
    actor_id: String,
    lamport_ts: u64,
    key: String,
    value: String,
    parents: Vec<CrdtHead>,
}

/// Internal per-document DAG state for [`InMemoryCrdtStore`].
#[derive(Debug, Clone, Default, PartialEq, Eq)]
struct InMemoryDoc {
    ops: BTreeMap<CrdtHead, CrdtOp>,
}

impl InMemoryDoc {
    fn max_lamport(&self) -> u64 {
        self.ops
            .values()
            .map(|op| op.lamport_ts)
            .max()
            .unwrap_or(0)
    }

    fn compute_heads(&self) -> Vec<CrdtHead> {
        let mut referenced_as_parent: BTreeSet<&CrdtHead> = BTreeSet::new();
        for op in self.ops.values() {
            for parent in &op.parents {
                referenced_as_parent.insert(parent);
            }
        }
        self.ops
            .keys()
            .filter(|head| !referenced_as_parent.contains(head))
            .cloned()
            .collect()
    }

    fn apply_put(&mut self, actor_id: &str, key: &str, value: &str) -> Vec<CrdtHead> {
        let parents = self.compute_heads();
        let lamport_ts = self.max_lamport().saturating_add(1);
        let head = compute_op_head(actor_id, lamport_ts, key, value, &parents);
        let op = CrdtOp {
            head: head.clone(),
            actor_id: actor_id.to_string(),
            lamport_ts,
            key: key.to_string(),
            value: value.to_string(),
            parents,
        };
        self.ops.insert(head, op);
        self.compute_heads()
    }

    fn get_value(&self, key: &str) -> Option<String> {
        // Deterministic LWW resolution: highest (lamport_ts, actor_id, head).
        self.ops
            .values()
            .filter(|op| op.key == key)
            .max_by(|a, b| {
                a.lamport_ts
                    .cmp(&b.lamport_ts)
                    .then_with(|| a.actor_id.cmp(&b.actor_id))
                    .then_with(|| a.head.cmp(&b.head))
            })
            .map(|op| op.value.clone())
    }

    fn merge_from(&mut self, other: Self) {
        for (head, op) in other.ops {
            self.ops.entry(head).or_insert(op);
        }
    }

    fn encode(&self) -> Vec<u8> {
        let mut buf = Vec::new();
        buf.extend_from_slice(SNAPSHOT_MAGIC);
        let count = self.ops.len() as u32;
        buf.extend_from_slice(&count.to_be_bytes());
        for op in self.ops.values() {
            write_str(&mut buf, op.head.as_str());
            write_str(&mut buf, &op.actor_id);
            buf.extend_from_slice(&op.lamport_ts.to_be_bytes());
            write_str(&mut buf, &op.key);
            write_str(&mut buf, &op.value);
            let p_count = op.parents.len() as u32;
            buf.extend_from_slice(&p_count.to_be_bytes());
            for parent in &op.parents {
                write_str(&mut buf, parent.as_str());
            }
        }
        buf
    }

    fn decode(bytes: &[u8]) -> Result<Self, CrdtStoreError> {
        if bytes.len() < SNAPSHOT_MAGIC.len() + 4 {
            return Err(CrdtStoreError::CorruptSnapshot(
                "snapshot shorter than header".to_string(),
            ));
        }
        if &bytes[..SNAPSHOT_MAGIC.len()] != SNAPSHOT_MAGIC {
            return Err(CrdtStoreError::CorruptSnapshot(
                "invalid snapshot magic bytes".to_string(),
            ));
        }
        let mut cursor = SNAPSHOT_MAGIC.len();
        let count = read_u32(bytes, &mut cursor)? as usize;

        let mut ops = BTreeMap::new();
        for _ in 0..count {
            let head = CrdtHead(read_str(bytes, &mut cursor)?);
            let actor_id = read_str(bytes, &mut cursor)?;
            let lamport_ts = read_u64(bytes, &mut cursor)?;
            let key = read_str(bytes, &mut cursor)?;
            let value = read_str(bytes, &mut cursor)?;
            let p_count = read_u32(bytes, &mut cursor)? as usize;
            let mut parents = Vec::with_capacity(p_count.min(64));
            for _ in 0..p_count {
                parents.push(CrdtHead(read_str(bytes, &mut cursor)?));
            }
            let expected_head = compute_op_head(&actor_id, lamport_ts, &key, &value, &parents);
            if expected_head != head {
                return Err(CrdtStoreError::CorruptSnapshot(format!(
                    "operation head integrity mismatch for `{}`",
                    head.as_str()
                )));
            }
            ops.insert(
                head.clone(),
                CrdtOp {
                    head,
                    actor_id,
                    lamport_ts,
                    key,
                    value,
                    parents,
                },
            );
        }

        if cursor != bytes.len() {
            return Err(CrdtStoreError::CorruptSnapshot(
                "unexpected trailing bytes in snapshot".to_string(),
            ));
        }

        Ok(Self { ops })
    }
}

/// Pure-`std` in-memory CRDT document store with causal DAG heads and LWW convergence.
///
/// Serves as the offline/zero-dependency reference implementation of [`CrdtDocumentStore`].
#[derive(Debug, Clone, Default)]
pub struct InMemoryCrdtStore {
    docs: BTreeMap<String, InMemoryDoc>,
}

impl InMemoryCrdtStore {
    /// Creates an empty [`InMemoryCrdtStore`].
    #[must_use]
    pub fn new() -> Self {
        Self::default()
    }
}

impl CrdtDocumentStore for InMemoryCrdtStore {
    fn save(&mut self, doc_id: &str) -> Result<CrdtSnapshot, CrdtStoreError> {
        let doc = self
            .docs
            .get(doc_id)
            .ok_or_else(|| CrdtStoreError::DocumentNotFound(doc_id.to_string()))?;
        Ok(CrdtSnapshot {
            doc_id: doc_id.to_string(),
            heads: doc.compute_heads(),
            payload: doc.encode(),
        })
    }

    fn load(&mut self, doc_id: &str, bytes: &[u8]) -> Result<Vec<CrdtHead>, CrdtStoreError> {
        validate_non_empty(doc_id, "doc_id")?;
        let doc = InMemoryDoc::decode(bytes)?;
        let heads = doc.compute_heads();
        self.docs.insert(doc_id.to_string(), doc);
        Ok(heads)
    }

    fn merge(
        &mut self,
        doc_id: &str,
        remote_bytes: &[u8],
    ) -> Result<Vec<CrdtHead>, CrdtStoreError> {
        validate_non_empty(doc_id, "doc_id")?;
        let remote = InMemoryDoc::decode(remote_bytes)?;
        let entry = self.docs.entry(doc_id.to_string()).or_default();
        entry.merge_from(remote);
        Ok(entry.compute_heads())
    }

    fn get_heads(&mut self, doc_id: &str) -> Result<Vec<CrdtHead>, CrdtStoreError> {
        let doc = self
            .docs
            .get(doc_id)
            .ok_or_else(|| CrdtStoreError::DocumentNotFound(doc_id.to_string()))?;
        Ok(doc.compute_heads())
    }

    fn apply_put(
        &mut self,
        doc_id: &str,
        actor_id: &str,
        key: &str,
        value: &str,
    ) -> Result<Vec<CrdtHead>, CrdtStoreError> {
        validate_non_empty(doc_id, "doc_id")?;
        validate_non_empty(actor_id, "actor_id")?;
        validate_non_empty(key, "key")?;
        let doc = self.docs.entry(doc_id.to_string()).or_default();
        Ok(doc.apply_put(actor_id, key, value))
    }

    fn get_value(&self, doc_id: &str, key: &str) -> Result<Option<String>, CrdtStoreError> {
        let doc = self
            .docs
            .get(doc_id)
            .ok_or_else(|| CrdtStoreError::DocumentNotFound(doc_id.to_string()))?;
        Ok(doc.get_value(key))
    }

    fn list_documents(&self) -> Vec<String> {
        self.docs.keys().cloned().collect()
    }
}

/// Real `automerge::AutoCommit` persistence and replication adapter.
///
/// Enabled via the `automerge-crdt` Cargo feature.
#[cfg(feature = "automerge-crdt")]
#[derive(Default)]
pub struct AutomergeCrdtStore {
    docs: BTreeMap<String, automerge::AutoCommit>,
}

#[cfg(feature = "automerge-crdt")]
impl fmt::Debug for AutomergeCrdtStore {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("AutomergeCrdtStore")
            .field("doc_count", &self.docs.len())
            .finish()
    }
}

#[cfg(feature = "automerge-crdt")]
impl AutomergeCrdtStore {
    /// Creates an empty [`AutomergeCrdtStore`].
    #[must_use]
    pub fn new() -> Self {
        Self::default()
    }

    fn format_heads(doc: &mut automerge::AutoCommit) -> Vec<CrdtHead> {
        let mut heads: Vec<CrdtHead> = doc
            .get_heads()
            .into_iter()
            .map(|h| CrdtHead(encode_hex_lower(&h.0)))
            .collect();
        heads.sort();
        heads.dedup();
        heads
    }
}

#[cfg(feature = "automerge-crdt")]
impl CrdtDocumentStore for AutomergeCrdtStore {
    fn save(&mut self, doc_id: &str) -> Result<CrdtSnapshot, CrdtStoreError> {
        let doc = self
            .docs
            .get_mut(doc_id)
            .ok_or_else(|| CrdtStoreError::DocumentNotFound(doc_id.to_string()))?;
        let heads = Self::format_heads(doc);
        let payload = doc.save();
        Ok(CrdtSnapshot {
            doc_id: doc_id.to_string(),
            heads,
            payload,
        })
    }

    fn load(&mut self, doc_id: &str, bytes: &[u8]) -> Result<Vec<CrdtHead>, CrdtStoreError> {
        validate_non_empty(doc_id, "doc_id")?;
        let mut doc = automerge::AutoCommit::load(bytes)
            .map_err(|err| CrdtStoreError::CorruptSnapshot(err.to_string()))?;
        let heads = Self::format_heads(&mut doc);
        self.docs.insert(doc_id.to_string(), doc);
        Ok(heads)
    }

    fn merge(
        &mut self,
        doc_id: &str,
        remote_bytes: &[u8],
    ) -> Result<Vec<CrdtHead>, CrdtStoreError> {
        validate_non_empty(doc_id, "doc_id")?;
        let mut remote = automerge::AutoCommit::load(remote_bytes)
            .map_err(|err| CrdtStoreError::CorruptSnapshot(err.to_string()))?;
        let doc = self
            .docs
            .entry(doc_id.to_string())
            .or_insert_with(automerge::AutoCommit::new);
        doc.merge(&mut remote)
            .map_err(|err| CrdtStoreError::BackendError(err.to_string()))?;
        Ok(Self::format_heads(doc))
    }

    fn get_heads(&mut self, doc_id: &str) -> Result<Vec<CrdtHead>, CrdtStoreError> {
        let doc = self
            .docs
            .get_mut(doc_id)
            .ok_or_else(|| CrdtStoreError::DocumentNotFound(doc_id.to_string()))?;
        Ok(Self::format_heads(doc))
    }

    fn apply_put(
        &mut self,
        doc_id: &str,
        actor_id: &str,
        key: &str,
        value: &str,
    ) -> Result<Vec<CrdtHead>, CrdtStoreError> {
        use automerge::transaction::Transactable;

        validate_non_empty(doc_id, "doc_id")?;
        validate_non_empty(actor_id, "actor_id")?;
        validate_non_empty(key, "key")?;

        let doc = self
            .docs
            .entry(doc_id.to_string())
            .or_insert_with(automerge::AutoCommit::new);
        doc.set_actor(automerge::ActorId::from(actor_id.as_bytes()));
        doc.put(automerge::ROOT, key, value)
            .map_err(|err| CrdtStoreError::BackendError(err.to_string()))?;
        doc.commit();
        Ok(Self::format_heads(doc))
    }

    fn get_value(&self, doc_id: &str, key: &str) -> Result<Option<String>, CrdtStoreError> {
        use automerge::ReadDoc;

        let doc = self
            .docs
            .get(doc_id)
            .ok_or_else(|| CrdtStoreError::DocumentNotFound(doc_id.to_string()))?;
        match doc.get(automerge::ROOT, key) {
            Ok(Some((automerge::Value::Scalar(scalar), _))) => match scalar.as_ref() {
                automerge::ScalarValue::Str(s) => Ok(Some(s.to_string())),
                other => Ok(Some(other.to_string())),
            },
            Ok(_) => Ok(None),
            Err(err) => Err(CrdtStoreError::BackendError(err.to_string())),
        }
    }

    fn list_documents(&self) -> Vec<String> {
        self.docs.keys().cloned().collect()
    }
}

fn validate_non_empty(value: &str, field: &str) -> Result<(), CrdtStoreError> {
    if value.trim().is_empty() {
        return Err(CrdtStoreError::InvalidOperation(format!(
            "`{field}` must not be empty"
        )));
    }
    Ok(())
}

/// Deterministic 128-bit FNV-1a operation digest (32 lowercase hex chars) for
/// `InMemoryCrdtStore` causal DAG heads.
fn compute_op_head(
    actor_id: &str,
    lamport_ts: u64,
    key: &str,
    value: &str,
    parents: &[CrdtHead],
) -> CrdtHead {
    const OFFSET_BASIS: u128 = 0x6c62_272e_07bb_0142_62b8_2175_6295_c58d;
    const PRIME: u128 = 0x0000_0000_0100_0000_0000_0000_0000_013b;

    let mut hash = OFFSET_BASIS;
    let mut feed = |bytes: &[u8]| {
        for &b in bytes {
            hash ^= u128::from(b);
            hash = hash.wrapping_mul(PRIME);
        }
        hash ^= 0xff;
        hash = hash.wrapping_mul(PRIME);
    };

    feed(actor_id.as_bytes());
    feed(&lamport_ts.to_be_bytes());
    feed(key.as_bytes());
    feed(value.as_bytes());
    for parent in parents {
        feed(parent.as_str().as_bytes());
    }

    CrdtHead(encode_hex_lower(&hash.to_be_bytes()))
}

fn encode_hex_lower(bytes: &[u8]) -> String {
    const HEX: &[u8; 16] = b"0123456789abcdef";
    let mut out = String::with_capacity(bytes.len() * 2);
    for &b in bytes {
        out.push(char::from(HEX[(b >> 4) as usize]));
        out.push(char::from(HEX[(b & 0x0f) as usize]));
    }
    out
}

fn write_str(buf: &mut Vec<u8>, s: &str) {
    let len = s.len() as u32;
    buf.extend_from_slice(&len.to_be_bytes());
    buf.extend_from_slice(s.as_bytes());
}

fn read_u32(bytes: &[u8], cursor: &mut usize) -> Result<u32, CrdtStoreError> {
    let end = cursor
        .checked_add(4)
        .filter(|&e| e <= bytes.len())
        .ok_or_else(|| CrdtStoreError::CorruptSnapshot("unexpected EOF reading u32".to_string()))?;
    let val = u32::from_be_bytes([
        bytes[*cursor],
        bytes[*cursor + 1],
        bytes[*cursor + 2],
        bytes[*cursor + 3],
    ]);
    *cursor = end;
    Ok(val)
}

fn read_u64(bytes: &[u8], cursor: &mut usize) -> Result<u64, CrdtStoreError> {
    let end = cursor
        .checked_add(8)
        .filter(|&e| e <= bytes.len())
        .ok_or_else(|| CrdtStoreError::CorruptSnapshot("unexpected EOF reading u64".to_string()))?;
    let val = u64::from_be_bytes([
        bytes[*cursor],
        bytes[*cursor + 1],
        bytes[*cursor + 2],
        bytes[*cursor + 3],
        bytes[*cursor + 4],
        bytes[*cursor + 5],
        bytes[*cursor + 6],
        bytes[*cursor + 7],
    ]);
    *cursor = end;
    Ok(val)
}

fn read_str(bytes: &[u8], cursor: &mut usize) -> Result<String, CrdtStoreError> {
    let len = read_u32(bytes, cursor)? as usize;
    let end = cursor
        .checked_add(len)
        .filter(|&e| e <= bytes.len())
        .ok_or_else(|| {
            CrdtStoreError::CorruptSnapshot("unexpected EOF reading string".to_string())
        })?;
    let s = std::str::from_utf8(&bytes[*cursor..end])
        .map_err(|err| CrdtStoreError::CorruptSnapshot(err.to_string()))?
        .to_string();
    *cursor = end;
    Ok(s)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn concurrent_merge_of_two_replicas_converges_state_and_heads() {
        let mut replica_a = InMemoryCrdtStore::new();
        let mut replica_b = InMemoryCrdtStore::new();

        // Shared base revision.
        let base_heads = replica_a
            .apply_put("doc-paper", "actor-a", "title", "TeXSync v4")
            .expect("base put must succeed");
        assert_eq!(base_heads.len(), 1);

        let base_snap = replica_a.save("doc-paper").expect("save base");
        let loaded_heads = replica_b
            .load("doc-paper", &base_snap.payload)
            .expect("load base into replica B");
        assert_eq!(loaded_heads, base_heads);

        // Concurrent edits on both replicas (distinct keys + conflicting key).
        let heads_a_before = replica_a
            .apply_put("doc-paper", "actor-a", "abstract", "Draft from A")
            .expect("A abstract");
        let _ = replica_a
            .apply_put("doc-paper", "actor-a", "status", "review-a")
            .expect("A status");

        let heads_b_before = replica_b
            .apply_put("doc-paper", "actor-b", "conclusion", "Draft from B")
            .expect("B conclusion");
        let _ = replica_b
            .apply_put("doc-paper", "actor-b", "status", "review-b")
            .expect("B status");

        assert_ne!(heads_a_before, heads_b_before);

        // Exchange snapshots and merge in both directions.
        let snap_a = replica_a.save("doc-paper").expect("save A");
        let snap_b = replica_b.save("doc-paper").expect("save B");

        let merged_heads_a = replica_a
            .merge("doc-paper", &snap_b.payload)
            .expect("merge B into A");
        let merged_heads_b = replica_b
            .merge("doc-paper", &snap_a.payload)
            .expect("merge A into B");

        // Causal frontier must contain both concurrent branch tips and match identically.
        assert_eq!(merged_heads_a.len(), 2);
        assert_eq!(merged_heads_a, merged_heads_b);
        assert_eq!(
            replica_a.get_heads("doc-paper").expect("heads A"),
            replica_b.get_heads("doc-paper").expect("heads B")
        );

        // Non-conflicting keys preserved on both replicas.
        assert_eq!(
            replica_a.get_value("doc-paper", "abstract").expect("A abs"),
            Some("Draft from A".to_string())
        );
        assert_eq!(
            replica_a
                .get_value("doc-paper", "conclusion")
                .expect("A conc"),
            Some("Draft from B".to_string())
        );
        assert_eq!(
            replica_b.get_value("doc-paper", "abstract").expect("B abs"),
            Some("Draft from A".to_string())
        );

        // Conflicting key converges identically on both replicas (actor-b > actor-a tie-break).
        assert_eq!(
            replica_a.get_value("doc-paper", "status").expect("A st"),
            replica_b.get_value("doc-paper", "status").expect("B st")
        );

        // Subsequent commit on A collapses the 2 concurrent heads into 1 unified head.
        let unified_a = replica_a
            .apply_put("doc-paper", "actor-a", "status", "final")
            .expect("unified commit");
        assert_eq!(unified_a.len(), 1);

        let snap_a_final = replica_a.save("doc-paper").expect("save final A");
        let unified_b = replica_b
            .merge("doc-paper", &snap_a_final.payload)
            .expect("merge final into B");
        assert_eq!(unified_b, unified_a);
        assert_eq!(
            replica_b.get_value("doc-paper", "status").expect("B final"),
            Some("final".to_string())
        );
    }

    #[test]
    fn load_rejects_corrupt_or_truncated_snapshots() {
        let mut store = InMemoryCrdtStore::new();
        let bad_magic = store
            .load("doc-1", b"NOT_CRDT_DATA_1234")
            .expect_err("invalid magic must fail");
        assert!(matches!(bad_magic, CrdtStoreError::CorruptSnapshot(_)));

        let mut valid_store = InMemoryCrdtStore::new();
        let _ = valid_store
            .apply_put("doc-1", "actor-1", "k", "v")
            .expect("put");
        let snap = valid_store.save("doc-1").expect("save");

        let truncated = store
            .load("doc-1", &snap.payload[..snap.payload.len() - 3])
            .expect_err("truncated payload must fail");
        assert!(matches!(truncated, CrdtStoreError::CorruptSnapshot(_)));
    }

    #[cfg(feature = "automerge-crdt")]
    #[test]
    fn automerge_store_concurrent_merge_converges_heads() {
        let mut replica_a = AutomergeCrdtStore::new();
        let mut replica_b = AutomergeCrdtStore::new();

        let _ = replica_a
            .apply_put("doc-am", "actor-a", "title", "Base")
            .expect("base put");
        let base_snap = replica_a.save("doc-am").expect("save base");
        let _ = replica_b
            .load("doc-am", &base_snap.payload)
            .expect("load base");

        let _ = replica_a
            .apply_put("doc-am", "actor-a", "sec1", "From A")
            .expect("A edit");
        let _ = replica_b
            .apply_put("doc-am", "actor-b", "sec2", "From B")
            .expect("B edit");

        let snap_a = replica_a.save("doc-am").expect("save A");
        let snap_b = replica_b.save("doc-am").expect("save B");

        let heads_a = replica_a
            .merge("doc-am", &snap_b.payload)
            .expect("merge B into A");
        let heads_b = replica_b
            .merge("doc-am", &snap_a.payload)
            .expect("merge A into B");

        assert_eq!(heads_a.len(), 2);
        assert_eq!(heads_a, heads_b);
        assert_eq!(
            replica_a.get_value("doc-am", "sec2").expect("A sec2"),
            Some("From B".to_string())
        );
        assert_eq!(
            replica_b.get_value("doc-am", "sec1").expect("B sec1"),
            Some("From A".to_string())
        );
    }
}
