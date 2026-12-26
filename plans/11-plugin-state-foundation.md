# Step 11 — Plugin-state foundation: envelopes, VST3 preset container, text codecs, merge hook

**Depends on:** [08](08-patchers-and-self-check.md) · **Unlocks:** 12, 15 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Interpret plugin-state blobs only through documented structures: decode text encodings, unwrap documented compression, parse the publicly specified VST3 `.vstpreset` container, understand self-describing JSON/XML payloads, diff all of these into parameter/chunk deltas, and merge them behind `IPluginStateMergeHook` — producing explicit opaque/residual conflicts wherever interpretation stops.

## Deliverables

- [ ] `EnvelopeSniffer` (+ `StateEnvelope`, `BlobTextDecoder`)
- [ ] `Vst3PresetContainer`, `Vst3PresetParser`, `Vst3ChunkIds`, `Vst3PresetIntrospector`, `Vst3ChunkUnionMerger`
- [ ] `IParameterMapCodec`, `ParameterSnapshot`, `JsonStateCodec`, `XmlStateCodec`, `TextCodecIntrospector`
- [ ] `PluginStateDiffer`, `PluginStateMerger`, `PluginChunkUnion`, `PluginCodecEditMerger`
- [ ] `Engine/PluginStateMergeService : IPluginStateMergeHook` + conflict evidence wiring

## Files

```text
src/ConflictResolutionEngine.PluginState/Envelope/EnvelopeSniffer.cs StateEnvelope.cs BlobTextDecoder.cs
   Vst3/Vst3PresetContainer.cs Vst3PresetParser.cs Vst3ChunkIds.cs Vst3PresetIntrospector.cs Vst3ChunkUnionMerger.cs
   Text/IParameterMapCodec.cs ParameterSnapshot.cs JsonStateCodec.cs XmlStateCodec.cs TextCodecIntrospector.cs
   Diff/ParameterDelta.cs StateDiff.cs PluginStateDiffer.cs
   Merge/PluginStateMerger.cs PluginChunkUnion.cs PluginCodecEditMerger.cs ParameterMergeResult.cs
src/ConflictResolutionEngine.Engine/PluginStateMergeService.cs
tests/ConflictResolutionEngine.Tests/PluginState/EnvelopeSnifferTests.cs Vst3PresetContainerTests.cs
   PluginStateDifferTests.cs JsonStateCodecTests.cs XmlStateCodecTests.cs PluginStateMergerTests.cs
tests/ConflictResolutionEngine.Tests/Fixtures/PluginStateFixtureBuilder.cs
```

## Design

### Envelope sniffer (`EnvelopeSniffer.Sniff(byte[] blob, string nativeEncoding)`)

1. If `nativeEncoding` is `hex` or `base64`, decode via `BlobTextDecoder` (invalid text → keep raw bytes + note).
2. Loop (max depth 8): zlib header + `ZlibCodec.TryDecompress` → layer `zlib`; gzip → `GzipCodec.Decompress` → layer `gzip`; zip (single entry, or entry ending `.vstpreset`) → layer `zip`; else stop.
3. Sniff payload: `Vst3PresetContainer.TryParse` → `Vst3Preset`; valid UTF-8 trimmed starting `{`/`[` with `JsonDocument.Parse` success → `Json`; starts `<` with `LosslessXmlParser.Parse` success → `Xml`; else `Unknown`.
4. Result `StateEnvelope(Payload, EncodingChain, Layers, Kind)`. Nothing is executed; unknown payloads continue as opaque bytes.

### VST3 preset container (`Vst3PresetContainer`)

- Layout (documented in the SDK header `vstpresetfile.h`): `0..3` `VST3`; `4..7` int32 version (accept 1); `8..39` 32-byte ASCII class id; `40..47` int64 chunk-list offset; data area from 48; at offset: `List` (4), int32 count (0..128), entries `(id[4], int64 offset, int64 size)`; ids `Comp`, `Cont`, `Prog`, `Info`.
- `TryParse` validates: exact header/list ids, version == 1, class id ASCII, offsets/sizes inside `[48, chunkListOffset)`, no overlap, count ≤ 128, total size cap. Malformed input returns `false` with a message, never throws.
- `ToBytes()` canonical layout: header, chunks back-to-back from offset 48 in original order, chunk list at end. Canonical inputs round-trip byte-identically (tested); non-canonical inputs are re-laid-out canonically and the result re-parses to the same chunks.
- `Vst3ChunkUnionMerger.TryMerge(base, ours, theirs)`: per chunk id present in any side — ours==base → theirs; theirs==base → ours; ours==theirs → ours; else conflict. Chunk order: base order, then new chunks (ours first, then theirs, ordered by id). Correct because chunks are independent documented sections; contents are **not** interpreted.
- `Vst3PresetIntrospector` → `Method = "vst3.chunks"`, chunk ids/sizes/hashes only; never claims parameter knowledge.

### Parameter snapshots and text codecs

- `ParameterSnapshot(string Method, IReadOnlyList<PluginParameterValue> Parameters, bool IsComplete, ContentHash BlobHash)`; `PluginParameterValue(Id, Module, Name, Normalized, Plain, Display, Flags)`.
- `IParameterMapCodec`: `Method`; `TryDecode(byte[] payload, out ParameterSnapshot snapshot, out string? reason)`; `TryApply(byte[] payload, IReadOnlyList<ParameterEdit> edits, out byte[] result, out string? reason)`.
- `JsonStateCodec` (`json.leaves`): flatten `JsonDocument` leaves — object path `a.b.c`; arrays `a[0]` unless elements are objects with a unique string `id` or `name` → `a[id=xyz]`; numbers/bools/strings/null; `Plain/Normalized` = number or 0/1; `Display` = invariant text. `TryApply`: clone the tree, apply edits, re-serialise (indented, UTF-8 no BOM), then **re-decode and require equality with the original snapshot except the edited parameters**; otherwise fail with `codec.roundtrip-unsafe`.
- `XmlStateCodec` (`xml.elements`): flatten element text/attributes via `LosslessXmlDocument` (id = element index path + attribute name or `#text`); `TryApply` edits spans, leaving all other bytes exact.
- `TextCodecIntrospector`: tries JSON then XML on `StateEnvelope.Payload` for `SniffedKind` `Json`/`Xml`; returns snapshot + method or null.

### Differ (`PluginStateDiffer`)

- `DiffSnapshots(base, other)`: join by parameter id; changed when numeric difference > `max(1e-9, 1e-7*max(|a|,|b|))` or display text differs → `ParameterDelta(Id, Module, Name, Kind, Base, Other, BaseDisplay, OtherDisplay)`.
- `Diff(baseBlob, otherBlob, pipeline) → StateDiff(BlobChanged, Parameters, Chunks, NonParameterChanged, Method, IsFullyExplained)`:
  - equal hashes → unchanged;
  - both sides VST3 containers → `ChunkDelta`s, `IsFullyExplained = false` (chunk contents are opaque);
  - both sides same codec → parameter deltas, `IsFullyExplained = snapshot.IsComplete`;
  - `NonParameterChanged` = blob hashes differ while parameter snapshots are equal (residual state).

### Merger (`PluginStateMerger.Merge`) — first success wins

1. Byte equality / one side unchanged → `UnchangedOurs` / `UnchangedTheirs` / `IdenticalChange`.
2. VST3 container on all three sides → `PluginChunkUnion.TryMerge` → `MergedByChunks`. Same-chunk both-changed → continue; if nothing later succeeds add issue `opaque.both-changed-same-chunk`.
3. Same text codec on all three (complete snapshots) → three-way merge leaves with numeric tolerance; leaf conflicts → return `ParameterMergeResult.Conflicts` (parameter ids). Otherwise apply merged edits to the **base** payload with `TryApply`, re-decode to verify the merged snapshot → `MergedByCodec`; failure → issue `codec.roundtrip-unsafe`.
4. Probe (step 12): `ProbeAllowed` and a CLAP identity/binding exists → `PluginProbeResynthesizer` → `MergedByProbe` with residual rules:
   - one side changed non-parameter state only → that side is the residue donor;
   - merged parameters equal a side's parameters → use that side's blob directly;
   - both sides changed residual differently and merged parameters differ from both → `residual.would-be-lost` (`PluginResidualState`, options `ours`, `theirs`, `ours-params+theirs-residual`/mirror when resynthesis is allowed);
   - residual from the non-donor side is dropped → `residual.discarded` issue on the evidence.
5. Parameters readable on both sides and equal, but blob bytes differ → `nonparametric.change` (`PluginNonParametric`, options `ours`, `theirs`).
6. Payload unknown on both sides → `opaque.uninspectable` (`PluginOpaqueState`).

Returns `PluginStateMergeResult` with `Evidence(Method, BaseToOurs, BaseToTheirs, ReloadVerified, ResidualChanged, NonParameterDonor, MergedHash, Notes)` and per-parameter `Decisions`.

### `PluginStateMergeService` (Engine)

- Implements `IPluginStateMergeHook`; holds the pipeline (`EnvelopeSniffer` → VST3 chunks / text codecs / CLAP probe when allowed) and maps issue codes to `ConflictKind` + resolution options (`opaque.*` → `ours`, `theirs`; `residual.*` → `ours`, `theirs`, plus `merged-blob` when a resynthesised blob exists; `nonparametric.change` → `ours`, `theirs`).
- Builds `PluginStateConflictEvidence` and fills `PluginStateChange` for `SemanticDiffer` (`--params` shows parameter deltas).

## Tests (`tests/ConflictResolutionEngine.Tests/PluginState/`)

- `EnvelopeSnifferTests` — hex→bytes; hex→zlib→payload; base64→gzip; single-entry zip; JSON/XML/VST3 sniffing; depth cap; invalid encodings keep raw bytes; deterministic `EncodingChain`.
- `Vst3PresetContainerTests` — canonical round-trip; truncated/overlapping/oversized/count>128/non-`VST3` inputs rejected without throwing; union merge vs same-chunk conflict; new-chunk ordering; chunk hashes.
- `JsonStateCodecTests` / `XmlStateCodecTests` — flatten ids; edit touches only the target leaf; JSON re-serialise verification rejects non-round-trippable input; XML splices leave other bytes unchanged.
- `PluginStateDifferTests` — tolerance; display-only change; `NonParameterChanged` when params equal; `IsFullyExplained` per method.
- `PluginStateMergerTests` — table-driven: unchanged, identical, chunk union, same-chunk → codec, codec three-way, leaf conflict, roundtrip-unsafe, non-parametric, unknown payload; evidence filled; probe absent.
- ALS `ProcessorState` fixture: hex→zlib→unknown payload → `opaque.uninspectable` conflict.

## Gate / Done when

- [ ] Two-sided plugin changes without any interpretable structure are an explicit `PluginOpaqueState` conflict; VST3-container or JSON/XML payloads auto-merge or produce parameter-level evidence
- [ ] `PluginState` never interprets `Comp`/`Cont` contents or undocumented structures
- [ ] `FieldMergerTests` plugin-hook tests now use the real `PluginStateMergeService` and pass

