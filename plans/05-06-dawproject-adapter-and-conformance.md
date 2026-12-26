# Steps 5+6 — DAWproject adapter (`.dawproject`) and cross-adapter conformance suite

**Depends on:** [03](03-ableton-adapter.md), [04](04-reaper-adapter.md) · **Unlocks:** 7, 8 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Step 5: implement the open, schema-backed DAWproject adapter — the reference adapter for identity, typed parameters, plugin state files and timeline projection, and the bridge for DAWs we cannot parse natively. Step 6: prove all three adapters behave identically against one shared conformance suite.

## Deliverables

- [ ] `DawProjectCodec`, `DawProjectSchema`, `DawProjectLifter`, `DawProjectPluginStateExtractor`, `DawProjectTimelineProjector`
- [ ] `DawProjectFixtureBuilder` (zip + `project.xml` + optional `.vstpreset` entry)
- [ ] `FormatAdapterConformanceTests` + `DerivedConformanceTests` covering ALS, RPP, DAWproject

## Files

```text
src/ConflictResolutionEngine.Formats/DawProject/DawProjectAdapter.cs DawProjectCodec.cs DawProjectSchema.cs
   DawProjectLifter.cs DawProjectPluginStateExtractor.cs DawProjectTimelineProjector.cs
src/ConflictResolutionEngine.Formats/AdapterRegistry.cs            (extended: register dawproject)
tests/ConflictResolutionEngine.Tests/Fixtures/DawProjectFixtureBuilder.cs
tests/ConflictResolutionEngine.Tests/Formats/DawProjectAdapterTests.cs
tests/ConflictResolutionEngine.Tests/Formats/FormatAdapterConformanceTests.cs
tests/ConflictResolutionEngine.Tests/Formats/DerivedConformanceTests.cs
```

## Step 5 design

### Codec

- FormatId `dawproject`; extensions `.dawproject`; `CanHandle`: ZIP magic `PK\x03\x04` and the archive has a `project.xml` entry.
- `Decode`: `ZipProjectDocument.Decode`; `project.xml` parsed with `LosslessXmlDocument` (stream `"zip:project.xml"`); `metadata.xml` and all other entries are preserved untouched. `Encode`: `zipDoc.Encode()`.
- Schema facts pinned from `Project.xsd` (Bitwig, MIT): `referenceable` base carries `xs:ID id`; devices are `BuiltinDevice | Vst2Plugin | Vst3Plugin | ClapPlugin | AuPlugin`; plugin base has `deviceName`, `deviceRole`, `pluginVersion` and an optional `State` child of `fileReference` type; parameters are `RealParameter | BoolParameter | EnumParameter | IntegerParameter | TimeSignatureParameter`; units are an enumeration (`linear`, `normalized`, `percent`, `decibel`, `hertz`, `semitones`, `seconds`, `beats`, `bpm`).

### Lift (`DawProjectLifter`)

- **Project** `dp:project` (root id fixed): fields `version`, `applicationName`, `applicationVersion`, `tempo` (`Transport/Tempo@value`), `timeSignature` (`numerator/denominator`), `timeSignatureUnit`.
- **Structure**: `Project/Structure/Track` and nested `Track` children (groups) and `Channel` children; every entity identity is `dp:<id>` (missing id → `~n:<kind>:<hash(path|ordinal)>` + advisory). Track fields: `name`, `contentType`, `loaded`, `role` (nested `Channel@role`), `mixer.volume`, `mixer.pan`, `mixer.mute`, `mixer.solo` (from nested `Channel` parameter children; units from their `unit` attribute).
- **Devices**: children of a track's `Channel/Devices` container. `BuiltinDevice` → kind `Device`, fields `device.kind`, `device.name`, `device.role`; each typed parameter child → kind `DeviceParameter`, identity `dp:<paramId>`, fields `value`, `unit`, `min`, `max`, `name`, `enumValues` (text). Plugin elements (`Vst2Plugin`, `Vst3Plugin`, `ClapPlugin`, `AuPlugin`) → kind `Device`, fields `device.kind`, `device.name`, `device.role`, `plugin.version`, `plugin.format`, `plugin.statePath` (`State@path`), `plugin.state` (`BlobFieldValue`; bytes read from the ZIP entry named by `path`; `external="true"` or missing entry → no blob field + `IsOpaque=true` + advisory `dp.state.external`).
- **Automation**: `Points` children of a parameter element → kind `AutomationEvent`, identity `dp:<paramId>:pt:<time>` (canonical time string), fields `time`, `value`, `interpolation`.

### Lift (continued)

- **Clips**: `Arrangement/Lanes/Lanes[@track]/Clips/Clip` (plus nested `Clips/Clip` children) → kind `Clip`, identity `dp:<clip id>` or `~n:clip:<trackKey>:<hash(time|ordinal)[..12]>`; parent = track. Fields: `clip.time`, `clip.duration`, `clip.playStart`, `clip.loopStart`, `clip.loopEnd`, `clip.name`, `clip.fadeInTime`, `clip.fadeOutTime`, `clip.contentType`.
  - `Notes/Note` children → kind `MidiNote`, identity `~n:note:<clipKey>:<hash(channel|key|time|duration|vel)[..12]>` (ordinal suffix on collision); fields `note.time`, `note.duration`, `note.key`, `note.vel`, `note.rel`, `note.channel`.
  - `Audio` element → fields on the clip: `audio.algorithm`, `audio.channels`, `audio.duration`, `audio.sampleRate`, `audio.filePath` (`File@path`).
  - `Warps/Warp` → clip fields `warp.count`, `warp[i].time`, `warp[i].contentTime`; a changed count is a field conflict.
- **Scenes**: `Project/Scenes/Scene` → kind `Scene`, identity `dp:<id>`; v1 lifts attributes only and treats nested scene content (`ClipSlot`, `Lanes`, `Clips`, `Notes`) as opaque content covered by the scene digest (advisory `dp.scene.opaque`). Deep scene content is backlog.
- **Markers**: children of the `markers` container → kind `Locator`, identity `dp:<id>` or `~n:marker:<hash(name|time)[..12]>`; fields `marker.name`, `marker.time`.
- **Cosmetic**: `color`-like attributes lifted as fields with `Sensitivity.Cosmetic` (default policy prefers ours when both changed).
- **Digest**: `DawProjectNativeDigest` canonicalises the entity element minus noise/cosmetic attributes and hashes it.
- **Opaque**: `State@external="true"` or missing state entry, unknown plugin element types, missing ids → `IsOpaque=true` + advisory.

### Timeline projector (`DawProjectTimelineProjector`)

- Full projection: tracks (nested groups kept; group mute/solo applied only by the preview mixer), clips (time units respected: `beats` via `Transport/Tempo`, `seconds` directly), notes (for `ToneSynth`), audio files (`zip:audio/…`), `IsPreviewSupported` when the clip has `Audio` without warps and linear fades.
- `ZipMediaResolver(ZipProjectDocument)` resolves `zip:` paths; `FileMediaResolver` resolves relative/absolute paths (both live in `Audio`, step 14).

### Patcher (deferred)

`DawProjectPatcher`, `DawProjectIdAllocator` and `DawProjectReferenceRemapper` are specified and built in [step 8](08-patchers-and-self-check.md). This step delivers codec, lift and timeline only.

## Step 6 design — shared conformance suite

`FormatAdapterConformanceTests` is an abstract xunit v3 class; `DerivedConformanceTests` instantiates it for each adapter via `IAdapterTestFixture` (`AlsAdapterTestFixture`, `RppAdapterTestFixture`, `DawProjectAdapterTestFixture`). A fixture exposes scenario factories (`BuildBase()`, `BuildOurs()`, `BuildTheirs()`, `BuildNoiseEdited()`, `BuildOpaqueEdited()`, …) and capability flags (`SupportsPreview`, `SupportsMidiNotes`, `SupportsPluginState`, `SupportsNativeReorder`). Capability gaps are asserted explicitly (e.g. ALS asserts a non-null `PreviewUnsupportedReason`) instead of skipped silently.

Scenarios:

1. `DecodeEncode_NoOp_IsByteIdentical`
2. `Lift_AllEntitiesReachable_UniqueIds_ParentSymmetry`
3. `Lift_EveryFieldLocatorResolves`
4. `NoiseEdit_DoesNotChangeGraphOrDigest`
5. `FieldEdit_ProducesExactlyOneFieldDiff`
6. `AddRemoveReorderTracks_ReflectedInDiff`
7. `AddNote_ChangeVelocity_MovePitch_ReflectedInDiff`
8. `PluginStateEdit_ProducesBlobChangeWithEncodingAndIdentity`
9. `OpaqueRegionEdit_ChangesDigest_WithoutSemanticDiff` (the coverage-gap contract used by step 7)
10. `TimelineProjection_MatchesSpec_OrReportsUnsupported`
11. `SemanticTextProjection_IsDeterministic_AndShowsChangedField`
12. `ApplyZeroOperations_ReturnsOriginalBytes`

## Fixture builder (`DawProjectFixtureBuilder`)

ZIP with `project.xml` (transport, two tracks with nested `Channel` mixer parameters, a `BuiltinDevice`, a `Vst3Plugin` with `<State path="plugins/p1.vstpreset"/>`, a `ClapPlugin` with `<State path="plugins/p2.clapstate"/>`, clips with notes/audio/warps, scenes, markers), `metadata.xml`, the state entries (`.vstpreset` built with the documented container layout, see step 11) and a tiny dummy audio entry. Deterministic timestamps/ids.

## Tests

- `DawProjectAdapterTests.cs` — `dp:` identities; typed parameter lift with units; plugin state read from ZIP entry and external-state opaque path; note natural keys stable across unrelated edits; warps as fields; round-trip; `CanHandle` on non-zip and zip-without-project.xml.
- `FormatAdapterConformanceTests.cs` / `DerivedConformanceTests.cs` — the 12 scenarios × 3 adapters.

## Gate

`dotnet build` / `dotnet test` as in step 0.

## Done when

- [ ] All three adapters pass the shared conformance suite in one test run
- [ ] `AdapterRegistry.CreateDefault()` resolves `.als`, `.rpp` (text sniff) and `.dawproject` (zip sniff)
- [ ] Any capability difference between adapters is an explicit flag + asserted behaviour, not a silent skip

