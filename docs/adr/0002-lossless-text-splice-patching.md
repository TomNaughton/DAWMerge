# ADR 0002 — Lossless native text with span splices instead of DOM re-serialisation

- Status: Accepted
- Date: 2026-12-26
- Related: [implementation_plan.md](../../implementation_plan.md), [plans/00-bootstrap.md](../../plans/00-bootstrap.md)

## Context

DAW project formats are written by applications that care about exact text layout:

- Ableton `.als` is gzip-compressed XML with hundreds of thousands of lines, byte-level formatting churn, and opaque hex plugin blobs.
- REAPER `.rpp` is a plain-text chunk format (`<TOKEN params … >` … `>`), tolerant of unknown tokens, with base64 plugin chunks.
- DAWproject is a ZIP with XML whose entities are `referenceable` and often carry plugin state as separate files.

Parsing these formats into a DOM and re-serialising produces noisy diffs, reorders attributes, normalises whitespace/quoting, drops unknown elements, and risks projects that a DAW refuses to open. It also violates the project's invariants: **No silent loss**, **Deterministic + atomic**, and the rule that no-op merges return the untouched side verbatim (no re-encode churn).

## Decision

The `Native` layer models every textual format as a lossless document that preserves the original text and exact byte spans of every element. Merge semantics are layered on top:

- `Core` defines the entity graph, lifted fields, per-entity noise-stripped `NativeDigest`, and opaque blobs.
- Format adapters *lift* values out of spans but never re-serialise the document.
- Patchers apply non-overlapping span splices to the original text; untouched regions are copied verbatim.
- Entities with un-lifted native changes (digest mismatch) merge only by wholesale side choice; opaque plugin chunks are never decoded or re-encoded without documented evidence.
- Gzip/zip containers are decoded and re-encoded deterministically (fixed header fields, fixed ordering), and every write goes through `AtomicFile` (temp file + flush + rename).
- The shared conformance suite asserts no-op byte identity, determinism across repeated merges, and round-trip stability for all three adapters.

## Consequences

- Adapters must maintain accurate spans (start/end offsets) and detect overlapping splices; splice conflicts are reported instead of silently dropping edits.
- Plugin blobs pass through byte-identically when untouched, satisfying the "No guessing inside opaque bytes" invariant.
- Binary-only formats not covered in v1 (`.ptx`, `.cpr`, `.logicx`, `.song`, `.flp`, `.aup3`) use the conflict-only opaque path: one-sided changes auto-resolve by taking that side verbatim; two-sided changes become an explicit conflict.
- Slightly more adapter code than DOM round-tripping, paid back by safe diffs, stable output, and DAW compatibility.
