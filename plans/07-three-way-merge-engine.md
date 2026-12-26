# Step 7 — Three-way merge engine (format-agnostic)

**Depends on:** [01](01-core-model-contracts-config-state.md), [03](03-ableton-adapter.md) · **Unlocks:** 8 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Decide, for three lifted `ProjectGraph`s (base, ours, theirs), what the merged graph and the ordered `MergeOperation` list must be — including every conflict, auto-resolution rule and coverage gap — without knowing any file format. The engine is pure: inputs are graphs, output is a `MergeResult`.

## Deliverables

- [ ] `EntityMatcher`, `FieldMerger`, `SequenceMerger`, `PolicyGlob`/`PolicySet`/`PolicyResolver`
- [ ] `CoverageVerifier`, `ReferenceIntegrityChecker`, `DeterministicId`
- [ ] `MergeConflictFactory`, `DecisionApplier`, `MergeStats`, `ThreeWayMergeEngine`
- [ ] Unit tests for every rule and conflict kind

## Files

```text
src/ConflictResolutionEngine.Core/Merge/MergeContext.cs MergeOptions.cs MergeResult.cs MergeOperations.cs EntitySnapshot.cs
   EntityMatcher.cs FieldMerger.cs SequenceMerger.cs PolicyGlob.cs PolicySet.cs PolicyResolver.cs
   CoverageVerifier.cs ReferenceIntegrityChecker.cs DeterministicId.cs MergeConflictFactory.cs
   DecisionApplier.cs MergeStats.cs ThreeWayMergeEngine.cs FieldMergeDecision.cs SequenceMergeResult.cs
src/ConflictResolutionEngine.Core/Conflicts/Conflict.cs ResolutionOption.cs ResolutionAction.cs
   ConflictResolution.cs AutoResolution.cs AcousticScope.cs PluginStateEvidence.cs
tests/ConflictResolutionEngine.Tests/Core/EntityMatcherTests.cs FieldMergerTests.cs SequenceMergerTests.cs
   PolicyResolverTests.cs CoverageVerifierTests.cs ReferenceIntegrityTests.cs MergeConflictFactoryTests.cs
   DecisionApplierTests.cs ThreeWayMergeEngineTests.cs
```

## Design

### Matching (`EntityMatcher`)

- Inputs: base/ours/theirs graphs. Output `EntityMatching` of triples `(EntityId Id, ProjectEntity? Base, Ours, Theirs)` plus `OursOnly`, `TheirsOnly` lists.
- Match key is the full `EntityId` (already includes native id or `~n:` natural key). **No fuzzy pairing**: an entity removed on one side and a different id added on the other stays Remove + Add. Entities matching an id present in ours and theirs but not base are marked `AddAdd`.
- Entities only in ours or only in theirs become adds/removes; a child whose parent is added on the same side is carried with that parent (`EntitySnapshot` captures its subtree for donor import) and is not processed again at top level.

### Field merge (`FieldMerger`)

`Merge(FieldDescriptor d, FieldValue? b, FieldValue o, FieldValue t, MergeStrategy s) → FieldMergeDecision(Value, Source, RuleId, Conflict?)`:

- `Exact` equal shortcuts (`o == b` → t; `t == b` → o; `o == t` → o), then `Tolerant` equal shortcuts with the descriptor epsilons.
- Strategy: `ThreeWay` → conflict if both changed differently; `PreferOurs` / `PreferTheirs`; `PreferLarger` / `PreferSmaller` (numbers only, otherwise conflict); `Ignore` (keep base, record auto-resolution `policy.ignore`); `Reject` (conflict whenever both changed).
- Plugin blobs (`field == "plugin.state"` or `MediaType == "plugin-state"`): one-sided change → take it; both changed → call `IPluginStateMergeHook` (when present). Map hook outcome: `UnchangedOurs|UnchangedTheirs|IdenticalChange` → auto; `MergedByChunks|MergedByCodec|MergedByProbe` → value = merged blob, op `SetPluginStateOperation`, auto-resolution rule `plugin.<method>`; `Conflict` → conflict kind from issue code (`opaque.both-changed-same-chunk` → `PluginOpaqueState`, `residual.would-be-lost` → `PluginResidualState`, `nonparametric.change` → `PluginNonParametric`). Hook absent → `PluginOpaqueState` conflict.
- Conflicts never carry values chosen by the engine: unresolved conflicts default to **ours** only at emit time (`EmitOursForUnresolved`).

### Policies (`PolicyGlob`, `PolicySet`, `PolicyResolver`)

- Glob: `/` separates segments; `**` = zero or more segments; `*` = one segment characters; `[Track]` = segment whose entity kind is `Track`; optional `#fieldGlob` after the last segment matches the field name. Case-sensitive. `PolicyGlob.TryCompile(pattern, out glob, out error)`.
- Default table (priority 0): `plugin.state` → hook; `Sensitivity.Cosmetic` → `PreferOurs` when both changed (`policy.cosmetic`); child lists of `Scene`/`Locator` entities → union ordering (`policy.union`); everything else `ThreeWay`.
- Config rules (`MergePolicyRuleConfig`) override defaults ordered by `Priority` desc, then specificity (literal segment count) desc, then declaration order.

### Sequence merge (`SequenceMerger`)

`Merge(EntityId parent, b, o, t, additionsOurs, additionsTheirs) → SequenceMergeResult(Order, Conflict?)`:

- Common children: keep base relative order; if one side reordered → take that side's order; if both reordered differently → `Reorder` conflict (options `ours`, `theirs`, `base`).
- Additions: anchor = nearest preceding child that exists in base and survives; fallback = before the first surviving child, else append. At one anchor, all ours additions precede all theirs additions; within a side the native order is kept. Deterministic, documented, not a conflict.
- Removals are excluded before ordering. A child removed on one side and modified on the other is a `DeleteModify` conflict; unless resolved to delete it stays at its base position.
- Effective presence: removed only if removed on both sides, or removed on one side and untouched on the other (unresolved conflicts default to ours).

### Coverage and atomic opaque entities (`CoverageVerifier`)

- For each matched entity where a side's fields equal base fields (tolerant) but `NativeDigest(side) != NativeDigest(base)` → `CoverageGap(entity, side)`.
- **Rule: an entity with a coverage gap on either side is atomic** — no field-level merge for it:
  - gap on ours only → `ReplaceNativeSubtree(Ours)`, auto rule `coverage.ours`;
  - gap on theirs only → `ReplaceNativeSubtree(Theirs)` (or `AddEntity` if theirs added it), auto rule `coverage.theirs`;
  - gaps on both sides → `OpaqueChange` conflict (options `ours`, `theirs`; if digests are equal → identical change auto);
  - one side deleted it and the other has a gap → `DeleteModify` conflict.
- `IsOpaque` entities follow the atomic rule unconditionally. Changes the adapters did not lift can therefore never be dropped or mixed silently.

### Reference integrity (`ReferenceIntegrityChecker`)

- After assembling the merged graph: every `ReferenceFieldValue.Target` exists in merged entities or `ExternalReferences`; parent/child symmetry holds; no child listed twice.
- Violations → blocking `ReferenceIntegrity` conflict on the offending entity with options `ours`/`theirs` and an `Explanation` naming the broken reference.

### Conflicts (`MergeConflictFactory`)

- Id: `"C-" + hex(SHA256(kind + "|" + entity.KeyString + "|" + fieldName))[..10]` — stable across runs and re-merges of the same inputs.
- Options per kind: `FieldValue` → `ours`/`theirs`/`base`; `DeleteModify` → `ours` (delete), `theirs` (keep), `base`; `AddAdd` → `ours`, `theirs`, `both`; `Reorder`/`MoveMove` → `ours`, `theirs`, `base`; `ParentChange` → `ours`, `theirs`; `ReferenceIntegrity` → `ours`, `theirs`; `OpaqueChange` → `ours`, `theirs`; plugin kinds → `ours`, `theirs` (+ `merged-blob` when the hook produced one for `PluginResidualState`); `UnsupportedEntity` → `ours`, `theirs`.
- `AcousticScope`: track ids from the entity and its ancestors; time window from clip start/end when known, else 0..timeline length; `RequiresAudibleCheck` = true for gain/pan/mute/volume/`plugin.state`/note fields, false for `Cosmetic`.
- `CreateFieldConflict(...)` and `CreateEntityConflict(...)` are the only constructors of `Conflict`.

### Decisions (`DecisionApplier`)

- Input: `MergeResult` + `DecisionRecord[]`. Map each option: `TakeOurs` → default already present; `TakeTheirs`/`TakeBase` → substitute value; `KeepBoth` → keep both add operations; `TakeMergedPluginState` → `SetPluginStateOperation(MergedBlob)`; `TakeCustomValue` → `SetField`.
- Choosing to delete an entity drops every operation for its subtree and emits `RemoveEntity`. Rebuilds `Merged` and the op list, sets `Conflict.Resolution`, recomputes `Status` (`Conflicted` while any conflict lacks a resolution).

### Pipeline (`ThreeWayMergeEngine.Merge`)

1. `EntityMatcher.Match`.
2. Root triple first, then descendants in parent-before-child order (children of added parents travel in `EntitySnapshot`s).
3. Per triple: presence rules (`DeleteModify`, `AddAdd`, add, remove) → atomic/coverage handling → fields (`FieldMerger`) → children (`SequenceMerger` + recursion).
4. Assemble `Merged` via `ProjectGraphBuilder`; allocate ids for imported additions through `MergeContext.IdAllocator` (created from the target graph).
5. `ReferenceIntegrityChecker.Check`.
6. `MergeStats`: added/removed/modified/moved entities, fields merged, conflicts by kind, auto-resolutions by rule.
7. `DecisionApplier` with `MergeContext.Decisions`; set `Status`.

## Tests (`tests/ConflictResolutionEngine.Tests/Core/`)

- `EntityMatcherTests.cs` — base/ours/theirs triples; add/add; no fuzzy pairing across different ids; child-of-added-parent captured in snapshot only.
- `FieldMergerTests.cs` — shortcut rules; every strategy; tolerant numeric equality; plugin hook outcome mapping with a fake `IPluginStateMergeHook`; hook absent → opaque conflict.
- `SequenceMergerTests.cs` — one-sided / both-sided reorder; insertion anchors; deterministic same-anchor ordering; removals; property test over random permutations (no duplicates, no losses, deterministic).
- `PolicyResolverTests.cs` — glob compiler (`**`, `*`, `[Kind]`, `#field`); priority/specificity/order; defaults (cosmetic, union).
- `CoverageVerifierTests.cs` — gap detection per side; atomic rules; equal-gap auto.
- `ReferenceIntegrityTests.cs` — dangling reference, missing parent, duplicate child.
- `MergeConflictFactoryTests.cs` / `DecisionApplierTests.cs` — id stability; options per kind; each option applied to a tiny graph yields the expected ops and status.

## Gate

`dotnet build` / `dotnet test` as in step 0.

## Done when

- [ ] No type in `Core/Merge` references a file format, XML, ZIP or blob internals
- [ ] Every `ConflictKind` has at least one test that constructs it and one that resolves it
- [ ] `ThreeWayMergeEngine` has no I/O and is deterministic for identical inputs

