# Step 8 — Patchers for all three adapters, self-check, orchestrator, `merge` verb

**Depends on:** [05+06](05-06-dawproject-adapter-and-conformance.md), [07](07-three-way-merge-engine.md) · **Unlocks:** 9, 10, 11 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Turn `MergeOperation`s into byte-level edits on *ours* for each adapter, verify the patched output re-lifts to exactly the merged graph, and expose the first end-to-end merge path (`MergeOrchestrator` + `dawmerge merge`).

## Deliverables

- [ ] `AlsPatcher` (+ `AlsIdAllocator`, `AlsReferenceRemapper`, `AlsMidiNoteRelocator`), `RppPatcher`, `DawProjectPatcher` (+ `DawProjectIdAllocator`, `DawProjectReferenceRemapper`)
- [ ] `MergeSelfCheck`, `FastPathDecider`, `MergeOrchestrator`, `MergeRunRequest`/`MergeRunResult`
- [ ] `dawmerge merge` verb
- [ ] Cross-adapter merge scenario tests, determinism tests, perf test

## Files

```text
src/ConflictResolutionEngine.Formats/Ableton/AbletonAlsAdapter.cs (Apply, CreateIdAllocator)
   AlsPatcher.cs AlsIdAllocator.cs AlsReferenceRemapper.cs AlsMidiNoteRelocator.cs
src/ConflictResolutionEngine.Formats/Reaper/ReaperRppAdapter.cs (Apply, CreateIdAllocator)
   RppPatcher.cs RppGuid.cs (Derive)
src/ConflictResolutionEngine.Formats/DawProject/DawProjectAdapter.cs (Apply, CreateIdAllocator)
   DawProjectPatcher.cs DawProjectIdAllocator.cs DawProjectReferenceRemapper.cs
src/ConflictResolutionEngine.Core/Abstractions/NativeInsertionPoint.cs
src/ConflictResolutionEngine.Engine/MergeOrchestrator.cs MergeRunRequest.cs MergeRunResult.cs
   MergeSelfCheck.cs FastPathDecider.cs
src/ConflictResolutionEngine.Cli/Commands/MergeCommand.cs (minimal; full CLI wiring in step 9)
tests/ConflictResolutionEngine.Tests/Merge/AllAdaptersMergeTests.cs PatcherDonorImportTests.cs IdRemapTests.cs
   MergeDeterminismTests.cs MergePropertyTests.cs MergeSelfCheckTests.cs
tests/ConflictResolutionEngine.Tests/Perf/LargeAlsPipelineTests.cs LargeRppPipelineTests.cs
```

## Design

### Patching contract (`IProjectAdapter.Apply`)

- Pure function: input = ours `NativeDocument`, `NativePatchContext(OursGraph, MergedGraph, Operations, DonorOurs, DonorTheirs, PatchOptions)`; output = `NativePatchResult(Patched, Splices, Issues)`. Patchers never touch the filesystem and never re-serialise untouched regions: every change is a `TextSplice` on an existing stream (XML text, RPP text, `zip:project.xml`), except DAWproject state-file bytes handled through `ZipProjectDocument.ReplaceEntryBytes/AddEntry`.
- `Issues` (`PatchIssue(Code, Entity, Message)`) for operations that cannot be applied (missing locator, unsupported relocation). Any issue turns the merge into a conflict in the orchestrator; never silently dropped.

### Operation → splice rules

| Operation | ALS | RPP | DAWproject |
|---|---|---|---|
| `SetField` | schema locator → attribute value or text span; numbers written using `NumberFieldValue.Raw` from the winning side, invariant `"R"` for merged synthetic values | `RppStructNode.ParamSpans[i]` replaced; strings quoted only when needed | attribute/text span from field locator |
| `AddEntity` | donor node text → `AlsReferenceRemapper` with allocated ids → reindent → insert at computed position | donor chunk text → `RppGuid.Derive` for colliding GUIDs → reindent → insert | donor element → `DawProjectReferenceRemapper` → insert |
| `RemoveEntity` | delete node plus its indentation line | delete chunk lines | delete element plus indentation |
| `MoveEntity` / `Reorder` | cut node text, insert before target sibling | same on chunk spans | same on element spans |
| `SetPluginState` | `ProcessorState` text replaced via `HexLinesCodec.Encode(bytes, wrap, indent)` (wrap/indent measured on ours) | payload lines replaced via `RppPluginChunkCodec.RewriteBlob` | `State@path` entry replaced (`ReplaceEntryBytes`) or new entry added (`AddEntry`) + `path` attr patched |
| `ReplaceNativeSubtree` | donor element text for the same entity spliced over ours element (ids unchanged) | donor chunk text | donor element text |

### Insertion points

`NativeInsertionPoint.Resolve(parentNode, childIndex, siblingLocators, streamText)` returns the character offset before the target sibling's indentation (or before the parent's closing tag when appending) plus the whitespace string to emit so the inserted node matches sibling indentation. ALS/RPP/DAWproject each pass their locator-to-node resolver; the insertion helper itself is shared.

### ID remapping

- Merge engine allocates ids for every imported addition before finalising `Merged` (via `IEntityIdAllocator` created from the **target/ours** graph, seeded with all ours ids plus already allocated ids). Result: `AddEntityOperation` already carries the final `EntityId`.
- Remappers rewrite within the imported subtree only: every `Id="…"` attribute (ALS/DAWproject) or `{GUID}` header/FXID (RPP), and every reference value that points at an id inside the imported subtree (`Pointee`, `PointeeId`, `EnvelopeTarget`, DAWproject attributes equal to an old id). References from ours can never point at newly imported ids.
- ALS hygiene: after importing notes, ensure `NoteIdGenerator/NextId` exceeds the max `NoteId` (splice the `Value` attribute when needed).
- `AlsMidiNoteRelocator`: a pitch change removes the `MidiNoteEvent` from its `KeyTrack` and inserts it under the `KeyTrack` whose `MidiKey` equals the new pitch (creating a new `KeyTrack` with an allocated `Id` when absent).

### Self-check (`MergeSelfCheck`)

`Verify(ProjectGraph expectedMerged, byte[] patchedBytes, IProjectAdapter adapter, CancellationToken ct) → SelfCheckReport(IsOk, DecodeFailed, Mismatches)`:

1. Re-decode and re-lift the patched bytes.
2. Compare every entity: existence, kind, parent, children order, fields (tolerant via descriptors).
3. Compare entity sets: no missing, no extra (adapters must produce exactly the merged graph).
4. Mismatch text: `entityPath#field: expected X, got Y`.

Self-check failures are not conflicts: `MergeOrchestrator` returns `ErrorCode = "self-check-failed"`; drivers keep *ours* and exit 1.

### Fast paths (`FastPathDecider`)

`Decide(baseBytes, oursBytes, theirsBytes) → Identical | TakeOurs | TakeTheirs | None`:

- `ours == theirs` → `Identical` → return ours untouched, exit 0.
- `theirs == base` → `TakeOurs` → return ours untouched, exit 0.
- `ours == base` → `TakeTheirs` → return theirs untouched, exit 0.

No parsing, no state, no re-encode. For opaque formats this is the whole merge capability.

### Orchestrator (`MergeOrchestrator.Run`)

`MergeRunRequest(ProjectPath, BaseBytes, OursBytes, TheirsBytes, Config, Decisions?, Mode { Driver, Cli, Apply }, StateDirectory?, Vcs, VcsFile, AllowPluginProbe, RunVerification, Actor)` → `MergeRunResult(MergedBytes, Result, State?, Warnings, SelfCheckPassed, ExitKind { Clean, Conflicted, Unsupported, Corrupt, SelfCheckFailed })`.

1. `FastPathDecider`; if decided → build a clean `MergeState` (when state requested) and return.
2. `AdapterRegistry.Resolve(ours header, fileName)`; none → `Unsupported`.
3. Decode + lift base/ours/theirs (base and theirs in parallel); any exception → `Corrupt` naming the side.
4. `ThreeWayMergeEngine.Merge` with the plugin hook (`PluginStateMergeService`, wired in step 11; null before) and `IdAllocatorFactory = adapter.CreateIdAllocator`.
5. `adapter.Apply(oursDoc, ctx)`; each `PatchIssue` becomes a blocking conflict.
6. `adapter.Codec.Encode` (no-ops already returned in step 1, so encoding happens only when something changed).
7. `MergeSelfCheck.Verify`.
8. Optional verification hook (`IVerificationHook`, implemented in step 15; null until then).
9. Build `MergeState` (timestamps only here; inputs saved when `StateDirectory != null`), save, return.

### `dawmerge merge` verb

Options as in step 9. Text output: status, merged hash, auto-resolutions (rule → entity), conflicts (id, kind, path, field, options, recommended), state id, next command. `--decisions <json>` reads `[{ "conflictId": "C-…", "optionId": "theirs" }]` and applies them through `MergeContext.Decisions` before emit.

### Performance fixtures

- `LargeAlsPipelineTests`: builder parameterised to 20 tracks × 40 clips × 64 notes × 10 devices with long parameter blocks → asserts XML ≥ 200,000 lines; measures decode+lift+disjoint merge+patch+encode; ceiling 20 s (target < 5 s locally), allocated memory < 1 GB.
- `LargeRppPipelineTests`: 40 tracks, 200 items, 20 plugin chunks → ceiling 10 s.

## Tests

- `AllAdaptersMergeTests.cs` — 20+ scenarios × 3 adapters: disjoint field merge; identical change; same-field conflict and every option; add track on both sides (id collision remap); add+modify; delete untouched; delete+modify; one-side/both-side reorder; note add/change/delete/pitch-move; plugin blob one-sided (auto) and two-sided (fake hook: merged, conflict); opaque one-sided/two-sided; reference integrity.
- `PatcherDonorImportTests.cs` / `IdRemapTests.cs` — collisions, internal references, ALS `NoteIdGenerator`, DP attribute remap, RPP GUID derivation determinism.
- `MergeDeterminismTests.cs` — merging twice yields identical bytes and identical conflict ids; every option choice yields self-check-passing output.
- `MergePropertyTests.cs` — seeded random edit scripts: one-sided change is a no-op; disjoint edits all present; no entity lost except explicit deletes.
- `MergeSelfCheckTests.cs` — injected mismatch detected.
- CLI smoke: `merge` exit codes for clean, conflicted, unsupported and corrupt fixture files.

## Gate

`dotnet build` / `dotnet test`; run the perf tests with `--filter Category=Perf` once locally and record timings in the PR description.

## Done when

- [ ] All merge scenarios pass for all three adapters; self-check never fires on them
- [ ] Perf tests pass within ceilings
- [ ] `dawmerge merge` works end-to-end on fixture files written to disk

