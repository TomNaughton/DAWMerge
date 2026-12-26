# Step 3 — Ableton Live adapter (`.als`) and semantic diff

**Depends on:** [02](02-native-lossless-layer.md) · **Unlocks:** 5+6, 7, 8 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Decode `.als` (gzip XML), lift the well-defined Live 12 subset into a `ProjectGraph`, keep everything else coverage-protected via `NativeDigest`, and deliver the first semantic diff plus the stable text projection used later by `dawmerge diff` and Git textconv.

## Deliverables

- [ ] `AlsCodec`, `AlsSchema`, `AlsFieldLocator`, `AlsLifter`, `AlsNoiseFields`, `AlsPluginStateExtractor`, `AlsNativeDigest`
- [ ] `Core/Diff/*`: diff DTOs, `SemanticDiffer`, `SemanticTextProjection`
- [ ] `AlsFixtureBuilder` (synthetic Live 12-shaped files) and tests

## Files

```text
src/ConflictResolutionEngine.Formats/Ableton/AbletonAlsAdapter.cs AlsCodec.cs AlsSchema.cs AlsFieldLocator.cs
   AlsLifter.cs AlsNoiseFields.cs AlsPluginStateExtractor.cs AlsNativeDigest.cs
src/ConflictResolutionEngine.Core/Diff/SemanticDiff.cs EntityChange.cs FieldChange.cs DiffSummary.cs
   DiffOptions.cs SemanticDiffer.cs SemanticTextProjection.cs
tests/ConflictResolutionEngine.Tests/Fixtures/AlsFixtureBuilder.cs
tests/ConflictResolutionEngine.Tests/Formats/AbletonAdapterTests.cs
tests/ConflictResolutionEngine.Tests/Core/SemanticDifferTests.cs
```

## Design

### Codec

- FormatId `ableton.als`; extensions `.als`; `CanHandle`: gzip magic `1F 8B` and inflated text starts with `<Ableton` (or contains it in the first 4 KiB).
- `Decode`: `GzipCodec.Decompress` → UTF-8 → `LosslessXmlDocument` stream id `"als:xml"`; retains the gzip header template for `Encode`.
- `Encode`: `GzipCodec.Compress(xmlDoc.Encode(), headerTemplate)` (MTIME/OS preserved from ours).

### Schema table (`AlsSchema`)

Each lifted field is a row `(EntityKind, fieldName) → AlsFieldLocator`. Locator kinds:

- `ElementValue(relativePath, "Value")` — e.g. `<Name><EffectiveName Value="Drums"/>`; the edited span is the `Value` attribute.
- `AttributeValue(relativePath, attrName)`.
- `TextElement(relativePath)` — element text (hex blobs).
- `BlobHex(relativePath)` — lifts as `BlobFieldValue(NativeEncoding="hex", RawText=…)` with the same span as `TextElement`.

Concrete paths are data pinned by schema tests against `AlsFixtureBuilder` output modelled on public Live 12 samples. A locator that does not resolve is absent + advisory `als.schema.missing`; never guessed at runtime.

### Lift (`AlsLifter`)

- **Session**: root `<Ableton>` attributes → `ableton.majorVersion`, `ableton.minorVersion`, `ableton.schemaChangeCount`, `creator`, `revision`; entity `EntityId(Session, "als:liveset")`, locator = index path of `<LiveSet>`.
- **Tracks**: children of the `<Tracks>` container whose element name ends with `Track` (`AudioTrack`, `MidiTrack`, `GroupTrack`, `ReturnTrack`); master from the main-track element. Identity `als:<Id>`; missing `Id` → `~n:track:<sha256(kind|namePath|ordinal)[..12]>` + advisory `als.identity.fallback`. Schema fields: `track.kind` (element name), `name` (`EffectiveName`), `color`, `muted`, `soloed`, `volume`, `pan`, `speakerOn`, `send.*` where present.
- **Devices**: children of a track's `<Devices>` container that carry an `Id` (built-ins, group/rack devices, `PluginDevice`). Identity `als:<Id>`. Fields: `device.kind` (element name), `enabled` (`On/Manual`), `name` (`UserName`), `presetName`, `plugin.format` (`vst3|vst2|builtin`), `plugin.id` (from `Vst3PluginInfo/BranchDeviceId` `device:vst3:…:<hex>` or `Uid/Fields.*` ints), `plugin.name`, `plugin.vendor`, `plugin.state` (`BlobHex` via `AlsPluginStateExtractor`; missing/unparseable → `IsOpaque=true`).
- **Built-in parameters**: scalar leaves under a built-in device matching `*/Manual` (`Value` attr) or simple `<X Value="…"/>` leaves, minus noise, become `p.<relativeElementPath>`; unit from `AlsSchema.ParameterUnits` when listed, else `None`/default epsilons.

- **Clips**: `MidiClip` / `AudioClip` elements under a lifted track. Identity `als:<Id>`; parent = track. Fields: `clip.kind`, `clip.name`, `clip.start` (`CurrentStart`), `clip.end` (`CurrentEnd`), `clip.loopStart`, `clip.loopEnd`, `clip.loopOn`, `clip.disabled`, `clip.warped`, `clip.color`, `clip.velocityAmount` (MIDI), `clip.slotId` (enclosing `ClipSlot` `Id` when present), `audio.filePath` / `audio.relativePath` (`SampleRef`/`FileRef`).
- **MIDI notes**: inside each `MidiClip`, iterate `Notes/KeyTracks/KeyTrack` (has `MidiKey`) → `Notes/MidiNoteEvent`. Identity `als:note:<clipId>:<NoteId>`; parent = clip; fields `note.pitch` (= enclosing `MidiKey`), `note.time`, `note.duration`, `note.velocity`, `note.offVelocity`, `note.enabled` (when `IsEnabled` exists). Locator = index path of the `MidiNoteEvent` element. Pitch edits relocate the element between `KeyTrack`s (step 8).
- **Automation**: `AutomationEnvelope` elements under tracks/devices → kind `AutomationEnvelope`, identity `als:env:<ownerId>:<pointeeId>` from `EnvelopeTarget/PointeeId/@Value`; children = `FloatEvent`/`EnumEvent`/`BoolEvent` (with `Id`) → kind `AutomationEvent`, identity `als:evt:<envKey>:<Id>`, fields `event.time`, `event.value`, `event.kind`.
- **Scenes / locators**: `Scene[@Id]` and `Locator[@Id]` containers → `Scene` / `Locator` entities `als:<Id>`; fields `name`, `time` where present; children of the session.
- **Media**: `SampleRef`/`FileRef` paths are fields on the owning clip (`MediaRef` kind reserved).
- **Order**: `Children` follow native document order; session children = tracks in order, master track last.

### Noise, digest, opaque

- `AlsNoiseFields`: names + relative path suffixes excluded from lift and digest: `LomId`, `LomIdView`, `IsExpanded`, `BreakoutIsExpanded`, `ViewData`, `LastSelectedTimeableIndex`, `LastSelectedClipEnvelopeIndex`, `ShouldShowPresetName`, `IsFolded`, `ScrollerTimePreserver`, `TimeSelection`, `NoteEditorFoldInZoom`, `NoteEditorFoldInScroll`, `NoteEditorFoldOutZoom`, `NoteEditorFoldOutScroll`, `NoteEditorFoldScaleZoom`, `NoteEditorFoldScaleScroll`, `NoteSpellingPreference`, `AccidentalSpellingPreference`, `PreferFlatRootNote`, `GridIntervalPixel`, `WinPosX`, `WinPosY`, `SelectedDevice`, `SelectedEnvelope`, `ClipEnvelopeChooserViewState`, `LastPresetRef`, `IsContentSelectedInDocument`, `PreferredContentViewMode`, `SelectedToolPanel`, `MpeEnabled`, `MpeSettings`, `PowerMacroControlIndex`, `PowerMacroMappingRange`, `ParameterSettings`. Pin the list with tests: editing any of them must change neither the graph nor `NativeDigest`.
- `AlsNativeDigest.Compute(XmlElementNode entityNode)`: canonicalise the subtree (drop noise elements, normalise attribute order, collapse inter-element whitespace, keep text verbatim) → hash; stored on every `ProjectEntity.NativeDigest`.
- Entities that cannot be lifted structurally (malformed device, unknown plugin wrapper, device without `Id`, unparseable state) → `IsOpaque=true`, no fields, digest computed. Un-lifted content inside a lifted entity is still covered by that entity's digest.

### Timeline projection

- Clips → `TimelineClip` (beats kept in fields; seconds only when a tempo is known). v1 does **not** lift Live's master-track tempo automation, so `ProjectTimeline` sets `PreviewUnsupportedReason = "ableton tempo map not lifted in v1"` and `IsPreviewSupported=false` on clips; notes/clips stay visible for reports. Preview rendering for `.als` relies on stems, CLAP renders and DAWproject mirrors instead.

### Diff and text projection

- `SemanticDiffer.Diff(left, right, DiffOptions)`: match by `EntityId`; emit `EntityChange` (Added/Removed/Modified/Moved/Reordered) with `FieldChange`s (`Before`, `After`, descriptor, display strings); plugin blobs produce a `PluginStateChange` placeholder (hash/length diff; evidence filled in step 11).
- `SemanticTextProjection.Format(graph, options)`: one line per field in native order, e.g. `track[als:5] "Drums" | volume = -6.0 dB (raw 0.501187)`, `track[als:5]/device[als:13] "Serum" | plugin.state = blob sha256:ab12… (12345 bytes, hex)`. Deterministic; consumed by `dawmerge diff` / `textconv`.

## Fixture builder (`AlsFixtureBuilder`)

Fluent synthetic Live 12-shaped XML: `WithTrack(name, kind, id?)`, `WithPluginDevice(track, name, pluginId, stateBytes, id?)` (produces `PluginDevice` → `Vst3PluginInfo` → `Vst3Preset` → hex `ProcessorState`), `WithBuiltinDevice(track, "Compressor2", params)`, `WithMidiClip(track, id, startBeats, notes[])`, `WithAudioClip(...)`, `WithScene`, `WithLocator`, `WithAutomationEnvelope`, `WithNoise(...)`; `BuildBytes()` gzips deterministically. Clone helpers produce base/ours/theirs variants.

## Tests

- `AbletonAdapterTests.cs` — lift IDs (`als:13`, `als:note:2:1`, `als:env:…`); noise edits leave graph and digest unchanged; plugin blob extracted with `NativeEncoding=hex` and identity from `BranchDeviceId`; missing `Id` produces `~n:` key + advisory; malformed device → `IsOpaque`; timeline returns the documented `PreviewUnsupportedReason`; `CanHandle` rejects non-gzip / non-Ableton files; encode after decode with zero splices is byte-identical.
- `SemanticDifferTests.cs` — field add/remove/modify/move/reorder; display strings; `PluginStateChange` hash/length; `SemanticTextProjection` stable ordering and determinism.

## Gate

`dotnet build` / `dotnet test` as in step 0.

## Done when

- [ ] `AbletonAlsAdapter` is registered in `AdapterRegistry` (registry file created here, extended in steps 4 and 5)
- [ ] Every fixture entity is reachable, has a locator and a digest; tests prove locators resolve for every lifted field
- [ ] No interpretation of `ProcessorState` bytes exists in `Formats` (blob only)

