# ADR 0003 — Coverage invariant enforced by a noise-stripped per-entity native digest

- Status: Accepted
- Date: 2026-12-26
- Related: [implementation_plan.md](../../implementation_plan.md), [plans/07-three-way-merge-engine.md](../../plans/07-three-way-merge-engine.md)

## Context

Lifting a native project into an entity graph is necessarily partial: adapters project the fields
the merge engine understands (names, volumes, plugin identity, state blobs, clip windows, MIDI
events, …) and deliberately ignore format noise (timestamps, editor zoom state, cache counters).
If a side changed something native that was **not** lifted, a field-level merge would copy that
side's outdated native bytes and silently discard the change. Invariant 1 forbids silent loss.

Computing a digest over the whole entity is also not enough: two sides that differ only in noise
would look changed and turn every noisy save into a conflict.

## Decision

Every adapter computes a **noise-stripped `NativeDigest`** for each entity:

- each adapter owns an explicit noise list (`AlsNoiseFields`, `RppNoiseFields`,
  `DawProjectNoiseFields`) that names the volatile paths excluded from the digest;
- the digest is computed over the remaining native structure of the entity, including bytes the
  adapter did not lift;
- when a side's digest differs from base and the lifted fields do not explain the difference,
  the entity has an *un-explained native change*. The three-way merge never splices individual
  fields of such an entity; it resolves the entity only by wholesale side choice (`ours`/`theirs`)
  or reports a conflict (`OpaqueChange`);
- opaque blobs (plugin state) are hashed but never interpreted by the adapters; they participate
  through `IPluginStateMergeHook` evidence or become explicit `PluginOpaqueState` conflicts.

The shared conformance suite checks all three adapters: no-op merges return the untouched bytes
verbatim, repeated merges are byte-identical, and every lifted field round-trips through the
patcher.

## Consequences

- A new field added to an adapter must also be added to the lift/schema or remain covered by the
  digest; coverage tests fail when the lift leaves unexplained changes.
- Noise lists are part of the adapter contract and are documented in `docs/FORMATS.md`.
- Merges are conservative by construction: an entity whose native content changed in a way the
  engine cannot explain becomes a decidable conflict rather than a silent overwrite.
- `dawmerge diff` and textconv show the lifted fields; `NativeDigest` differences are surfaced on
  conflicts with hashes, sizes and (when available) audio evidence.
