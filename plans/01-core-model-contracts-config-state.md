# Step 1 — Core model, contracts, config, state

**Depends on:** [00](00-bootstrap.md) · **Unlocks:** 2, 3, 7, 10, 11 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Define the format-independent vocabulary every other project compiles against: entity graph, field values, adapter contracts, configuration, and persistent merge state. Nothing here parses formats, merges, or touches the network.

## Deliverables

- [ ] `Core/Model/*` complete with tests
- [ ] `Core/Abstractions/*` interfaces + DTOs (`NativeDocument` abstract, `IFormatCodec`, `IProjectAdapter`, `IPluginStateMergeHook`, merge contracts)
- [ ] `Core/Config/*` with defaults, loader, validation
- [ ] `Core/State/*` with `StateId`, `MergeState`, `MergeStateStore` (explicit directory only in this step)
- [ ] Source-generated JSON context for all DTOs

## Files

```text
src/ConflictResolutionEngine.Core/
  Model/EntityKind.cs EntityId.cs EntityPath.cs ContentHash.cs FieldValue.cs FieldValueComparer.cs
        ValueUnit.cs FieldDescriptor.cs NativeLocator.cs ProjectEntity.cs ProjectGraph.cs
        ProjectGraphBuilder.cs GraphAdvisory.cs TimelineProjection.cs
  Abstractions/IFormatCodec.cs IProjectAdapter.cs NativeDocument.cs TextSplice.cs
        NativePatchContext.cs NativePatchResult.cs PatchIssue.cs PatchOptions.cs LiftOptions.cs
        IEntityIdAllocator.cs IPluginStateMergeHook.cs PluginStateMergeContracts.cs
  Config/DawmergeConfig.cs ConfigLoader.cs MergePolicyConfig.cs PluginProbeConfig.cs AudioConfig.cs
        DriverConfig.cs PerforceConfig.cs ReportConfig.cs AdaptersConfig.cs ConfigException.cs
  State/MergeState.cs StateId.cs MergeStateStore.cs StateLocationResolver.cs DecisionLog.cs
  Json/DawmergeJsonContext.cs JsonDefaults.cs ContentHashJsonConverter.cs FieldValueJsonConverter.cs
        EntityIdJsonConverter.cs StateIdJsonConverter.cs
```

## Design

### Identity and addressing

- `EntityId(EntityKind Kind, string LocalId)`; `LocalId` is adapter-namespaced (`als:13`, `als:note:2:1`, `rpp:track:{guid}`, `dp:id2`, `~n:<kind>:<12-hex>` for natural keys). Equality is ordinal on both parts. `EntityId.None` is `(Session, "")`.
- `EntityPath(EntityPath? Parent, EntityId Id)` — immutable linked list; `Segments`, `Depth`, `KeyString()` (ids joined by `/`); display strings are built by `ProjectGraph.DisplayPath` (ids plus names when known).
- `ContentHash` — 32-byte struct wrapping SHA-256; `Of(ReadOnlySpan<byte>)`, `OfString(string)`, `OfStream(Stream)`, `TryParseHex`, `ToString()` lower-case hex, `ShortHex` = first 12 chars.

### Field values

- Closed `FieldValue` hierarchy: `NullFieldValue`, `BoolFieldValue(bool)`, `NumberFieldValue(double Value, ValueUnit Unit, string Raw)`, `TextFieldValue(string)`, `EnumFieldValue(int Code, string? Name)`, `ReferenceFieldValue(EntityId Target)`, `BlobFieldValue(ContentHash Hash, long Length, string NativeEncoding, string? MediaType, string? RawText)`.
- `NumberFieldValue.Raw` preserves source text (`"0.5"`, `"1e-3"`) so patching can write donor text verbatim; `Value` is the invariant-parsed double.
- `FieldValueComparer` modes: `Exact` (kind + raw text + unit), `Tolerant(FieldDescriptor)` (numbers equal when `|a-b| <= max(absEps, relEps*max(|a|,|b|))`; other kinds exact). `SemanticDiffer`/`FieldMerger` use `Tolerant`; fast paths use `Exact`.
- Field keys: `volume`, `mute`, `p.<elementPath>` for built-in device parameters, `plugin.state`, `note.velocity`, etc. Defaults when no schema entry: `Unit=None`, `relEps=1e-6`, `absEps=1e-9`, `ThreeWay`, `Sensitivity=Parametric`.

### Project graph

- `ProjectGraph`: `FormatId`, `FormatVersion`, `AdapterVersion`, `RootId`, `Entities` (ordinal dictionary), `Paths`, `Source` (`SourceFingerprint`: `Hash`, `ByteLength`, `FileName`, `ContainerKind`), `Timeline` (`TimelineProjection?`), `Advisories`. Methods: `Entity`, `TryGetEntity`, `ChildrenOf`, `Descendants`, `PathOf`, `DisplayPath`, `EnumerateFields`, `WithEntity`, `WithEntities`.
- `ProjectEntity`: `Id`, `Kind`, `Parent`, `Name`, `Children` (ordered), `Fields`, `Locator`, `NativeDigest`, `IsOpaque`.
- `ProjectGraphBuilder`: `AddEntity`, `SetField`, `AddChild(parent, child, index?)`, `MoveChild`, `WithEntity`; `Build()` validates single root, parent/child symmetry, duplicate children, cycles, `ReferenceFieldValue.Target` existence (or membership in an explicit `ExternalReferences` set) and reachability; throws `InvalidOperationException` naming the offending `EntityId`.
- `TimelineProjection` records: `TimelineTrack`, `TimelineClip` (incl. `IsPreviewSupported`), `TimelineNote`, `TimelineContentKind { Audio, Midi }`.

### Contracts

- `NativeDocument` (abstract): `FormatId`, `ContainerKind`, `Streams` (`NativeTextStream(string Id, string Text)`), `Apply(IReadOnlyList<TextSplice>) → NativeDocument`, `Encode() → byte[]`.
- `IFormatCodec`: `FormatId`, `Extensions`, `CanHandle(ReadOnlySpan<byte>, string? fileName)`, `Decode(bytes, fileName) → NativeDocument`, `Encode(NativeDocument) → byte[]`.
- `IProjectAdapter`: `FormatId`, `DisplayName`, `Codec`, `Lift(NativeDocument, LiftOptions, ct) → ProjectGraph`, `Apply(NativeDocument ours, NativePatchContext ctx, ct) → NativePatchResult`, `ProjectTimeline(ProjectGraph, ct) → TimelineProjection?`, `CreateIdAllocator(ProjectGraph targetGraph) → IEntityIdAllocator`.
- `IEntityIdAllocator`: `EntityId Allocate(EntityKind kind, EntityId donorId, DonorSide side)` — deterministic per adapter (ALS ints, DP `idN`, RPP derived GUIDs).
- `MergeOperation` hierarchy: `SetFieldOperation(Entity, Field, Value, Source)`, `AddEntityOperation(Entity, Parent, Index, EntitySnapshot, Donor, Overrides?)`, `RemoveEntityOperation(Entity)`, `MoveEntityOperation(Entity, NewParent, Index)`, `ReorderOperation(Parent, NewChildOrder)`, `SetPluginStateOperation(Device, PluginStateAssignment)` (`TakeSide(DonorSide)` | `MergedBlob(bytes, method, evidence)`), `ReplaceNativeSubtreeOperation(Entity, Donor)`.
- `IPluginStateMergeHook` + records: `PluginStateMergeRequest(Device, DisplayPath, Identity, BaseBlob, OursBlob, TheirsBlob, NativeEncoding, ProbeAllowed, AllowResynthesis)`, `PluginStateMergeResult(Outcome, MergedBlob, Method, Evidence, Issues, Decisions)`, `PluginStateMergeOutcome { UnchangedOurs, UnchangedTheirs, IdenticalChange, MergedByChunks, MergedByCodec, MergedByProbe, Conflict }`, `PluginStateMergeEvidence`, `ParameterDecision`, `PluginStateMergeIssue(Code, Message, ParameterIds)`, `PluginIdentity`, `PluginFormat`, `ParameterDeltaSummary`, `ChunkDeltaSummary`. Core stays independent of the PluginState project.

### Config

- `DawmergeConfig` + `AdaptersConfig(DisabledFormats, OpaqueGlobs)`, `MergePolicyConfig(Rules, AllowSequenceMerge, AllowAudioEquivalence)`, `PluginProbeConfig(Mode=off|allowlist, AllowedPlugins, TimeoutSeconds=10, MaxStateBytes=64MB, AllowResynthesis)`, `AudioConfig(...)`, `DriverConfig(Fallback=ours|binary, RunVerification=false, AllowPluginProbe=false, WriteReport=true)`, `PerforceConfig`, `ReportConfig`.
- `ConfigLoader.Load(repoRoot, cliArgs, env)` precedence: defaults → `<repoRoot>/.dawmerge/config.json` → env (`DAWMERGE_CONFIG`, `DAWMERGE_STATE_DIR`, `DAWMERGE_PLUGIN_PROBE=1`) → CLI flags. Unknown JSON properties → warning in `ConfigLoadResult`; bad types/values → `ConfigException("config", jsonPath)`.
- `MergePolicyRuleConfig(string Match, MergeStrategy Strategy, int Priority)`; glob syntax documented here, compiled in step 7 (`**`, `*`, `[kind]` segments, optional `#field` suffix, e.g. `tracks/[Track]/devices/[Device]#plugin.state`).

### State

- `StateId.Compute(projectPath, base, ours, theirs)` = `"s-" + hex(SHA256(relPath + "\n" + baseHex + oursHex + theirsHex))[..12]`; `relPath` uses `/` separators.
- `MergeState` fields: `SchemaVersion=1`, `Id`, `ProjectPath`, `FormatId`, `ToolVersion`, `CreatedAtUtc`, `Sides` (`SideFingerprints`), `Status`, `Conflicts`, `AutoResolutions`, `Decisions`, `Stats`, `Verification`, `PartialMergedHash`, `FinalMergedHash`, `Applied`, `Vcs` (`none|git|p4`), `VcsFile`, `ErrorCode`, `ErrorMessage`, `Warnings`. Timestamps exist only in state/report, never in project output bytes.
- `MergeStateStore(stateDirectory)`: `Save`, `Load`, `TryLoad`, `List`, `FindLatest(projectPath)`, `Delete`, `SaveInputs(id, base, ours, theirs)` / `ReadInputs(id)` under `<stateDir>/<id>/inputs/{base,ours,theirs}.bin`, `StatePath(id)`. `StateLocationResolver.Resolve(repoRoot, explicitDir)` → explicit dir, else `<repoRoot>/.dawmerge/state` (git-dir resolution is added in step 10).
- `DawmergeJsonContext`: camelCase, no indentation by default, `WhenWritingNull`; converters emit lower-case hex for hashes and `{ "kind": "number", "value": 0.5, "unit": "linearGain", "raw": "0.5" }` for `FieldValue`.

## Tests (`tests/ConflictResolutionEngine.Tests/Core/`)

- `ModelTests.cs` — `ContentHash` hex round-trip; `EntityPath` keys/depth; `FieldValueComparer` tolerant vs exact; `ProjectGraphBuilder` rejects orphan children, duplicates, cycles, dangling references; `TimelineProjection` equality.
- `ConfigLoaderTests.cs` — defaults; file overrides; env overrides file; CLI overrides env; unknown property → warning; malformed JSON / bad enum → `ConfigException` with path.
- `MergeStateStoreTests.cs` — save/load round-trip in temp dir; identical serialization for identical state; `FindLatest`; input blobs round-trip; `StateId` stability and sensitivity to each side hash.
- `JsonConverterTests.cs` — every `FieldValue` variant, `ContentHash`, `EntityId`, `StateId` round-trip; nulls omitted.

## Gate

`dotnet build ConflictResolutionEngine.slnx -c Release` and `dotnet test --solution ConflictResolutionEngine.slnx -c Release --no-build`.

## Done when

- [ ] All tests above pass; guard tests still pass
- [ ] `Core` has no reference to `Native`, `Formats`, `PluginState`, `Audio`, `System.IO.Compression`, `System.Xml`
- [ ] `SemanticDiffer` and format code do not exist yet (steps 3–7)

