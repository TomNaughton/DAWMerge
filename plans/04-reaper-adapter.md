# Step 4 — REAPER adapter (`.rpp`)

**Depends on:** [02](02-native-lossless-layer.md) · **Unlocks:** 5+6, 7, 8 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Decode `.rpp` text chunks into a lossless tree, lift the project/track/FX/item/MIDI/envelope subset into a `ProjectGraph` with GUID identities, and extract plugin state payloads (base64 lines inside `<VST>`/`<CLAP>` chunks) without interpreting them.

## Deliverables

- [ ] `RppCodec`, `RppSchema`, `RppLifter`, `RppNoiseFields`, `RppPluginChunkCodec`, `RppMidiCodec`, `RppGuid`, `RppNativeDigest`
- [ ] `RppFixtureBuilder` and tests

## Files

```text
src/ConflictResolutionEngine.Formats/Reaper/ReaperRppAdapter.cs RppCodec.cs RppSchema.cs RppLifter.cs
   RppNoiseFields.cs RppPluginChunkCodec.cs RppMidiCodec.cs RppGuid.cs RppNativeDigest.cs
tests/ConflictResolutionEngine.Tests/Fixtures/RppFixtureBuilder.cs
tests/ConflictResolutionEngine.Tests/Formats/ReaperAdapterTests.cs
```

## Design

### Codec

- FormatId `reaper.rpp`; extensions `.rpp`; `CanHandle`: text (after optional BOM) starts with `<REAPER_PROJECT`.
- `Decode`: `LosslessChunkDocument` stream id `"rpp:text"`; `Encode`: UTF-8 text (BOM/line endings preserved because they live in the spans).

### Lift (`RppLifter`)

- **Project** `rpp:project`: fields from top-level structs via `RppSchema` — `tempo` (`TEMPO`), `timeSignature` (first `TEMPOENVEX` point), `sampleRate` (project sample-rate struct where present), `loopStart`/`loopEnd` (`LOOP`), `projectLength` (`PROJECT_LENGTH` if present). Render/record/UI structs are noise.
- **Tracks**: every `<TRACK>` chunk. Identity from the header GUID param (`{XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX}`) → `rpp:track:{guid}`; missing GUID → `~n:track:<hash(name|ordinal)>` + advisory. Nested `<TRACK>` chunks are children of the enclosing track (folder depth); top-level tracks are children of the project. Fields: `name` (`NAME`), `volume`, `pan` (`VOLPAN` params 0/1), `mute`, `solo` (`MUTESOLO` bit flags: bit0 mute, bit1 solo), `phase` (`IPHASE`), `width` (`WIDTH`), `isBus` (`ISBUS`), `busComp` (`BUSCOMP`), `mainSend` (`MAINSEND`), `automationMode` (`AUTOMODE`), `color` (`PEAKCOL`).
- **FX**: children of `<FXCHAIN>` other than plain control structs (`BYPASS`, `PRESETNAME`, `FLOATPOS`, `FXID`, `WAK`, `PARMENV`) are plugin chunks (`VST`, `CLAP`, `JS`, `AU`, `DX`). Entity kind `Device`, identity `rpp:fx:{FXID guid}` when an `FXID {guid}` child exists, else `~n:fx:<trackKey>:<ordinal>`. Fields: `pluginName` (header param 0, e.g. `VST3: Serum (Xfer Records)`), `pluginPath` (param 1), `presetName` (param 2), `plugin.format` (prefix of `pluginName`: `VST3:`→vst3, `CLAP:`→clap, `JS:`→js, `VST:`→vst2, `AU:`→au, `DX:`→dx), `plugin.id` (`pluginName + "|" + pluginPath`), `bypassed` (`BYPASS` child), `plugin.state` (`BlobFieldValue(NativeEncoding="base64", RawText=payload lines)` via `RppPluginChunkCodec`).
- **`RppPluginChunkCodec`**: header = plugin chunk header line; payload = following lines up to the closing `>` that match base64 (`^[A-Za-z0-9+/=]+$`, length % 4 == 0). `ExtractBlob(chunk) → RppPluginBlob(Bytes, LineWidth, Indent, PayloadStart, PayloadLength)`; `RewriteBlob(chunk, byte[] bytes) → TextSplice` (re-encodes at the detected line width/indent); `TryExtract` fails → entity `IsOpaque=true` (the chunk text is still coverage-protected by `NativeDigest`).

- **Items and takes**: `<ITEM>` chunks (children of tracks) → `Clip` entities; identity `rpp:item:{GUID}` when a `GUID` struct exists, else `~n:item:<trackKey>:<ordinal>`. Fields: `position` (`POSITION`), `length` (`LENGTH`), `snapOffset` (`SNAPOFFS`), `mute` (`MUTE`), `loopSource` (`LOOP`), `volume`, `pan` (`VOLPAN`), `takeName` (`NAME`), `fadeIn`, `fadeOut` (`FADEIN`/`FADEOUT` first group), `playbackRate` (`PLAYRATE`), `sourceType` (`SOURCE` tag param), `sourceFile` (`FILE`), `itemNotes` (`NOTES` text when present).
- **MIDI (`RppMidiCodec`)**: for `<SOURCE MIDI>` items, parse text event lines into `MidiNote` entities `rpp:note:<itemKey>:<n>` where the natural key is `~n:note:<itemKey>:<ticks>:<pitch>` (ordinal suffix only on collision); fields `note.pitch`, `note.startSeconds`, `note.durationSeconds`, `note.velocity`, `note.channel`. The exact event-line grammar must be pinned against a documented source and locked by `RppMidiCodec` unit tests; anything not matched → item lifted without notes and flagged with advisory `rpp.midi.unparsed`, and its `<SOURCE MIDI>` chunk is protected by the item's `NativeDigest`.
- **Envelopes**: `<VOLENV2>`, `<PANENV2>`, `<WIDTHENV2>`, generic `<ENVELOPE>` → kind `AutomationEnvelope`, identity `rpp:env:<trackKey>:<kind>:<index>`; child `PT` structs → `AutomationEvent` entities keyed by canonical time (`rpp:pt:<envKey>:<time>`), fields `event.time`, `event.value`, `event.shape`, `event.tension`; the per-point `selected` flag is noise (masked before digesting).
- **Noise (`RppNoiseFields`)**: `WNDRECT`, `LASTSEL`, `DOCKED`, `SHOW`, `LANEHEIGHT`, `FLOATPOS`, `SELECTION`, `SCROLL`, `CURSOR`, `VU`, `REC`, `RENDER_*`, `RECORD_*`; `PT` selected flags. Test: editing noise leaves graph/digest unchanged.
- **Opaque**: plugin chunk without parsable payload, unparseable MIDI source, unknown chunk types that contain user data → `IsOpaque=true` (digest computed). Plain unknown chunks (metadata) stay digest-covered by the owning entity.

### Timeline projection

- `ProjectTimeline` maps items to `TimelineClip` (audio: `SourceFile` resolved relative to project directory; `IsPreviewSupported` requires `playbackRate == 1`, no stretch markers, take volume/pan only; MIDI: `Notes` filled for `ToneSynth`). Tempo from `TEMPO` / first `TEMPOENVEX` point; seconds↔beats conversions documented in code.

## Fixture builder (`RppFixtureBuilder`)

Emits a `<REAPER_PROJECT>` text with: `TEMPO`, `TEMPOENVEX`, top-level `<TRACK {GUID}` with `NAME`, `VOLPAN`, `MUTESOLO`, `PEAKCOL`, nested folder tracks, `<FXCHAIN>` with `BYPASS`, `<VST "VST3: Test Synth (Synthetic)" "C:\Plugins\test_synth.vst3" 0 "" 1234>` + base64 payload lines + `FXID {guid}`, a `<CLAP ...>` variant, `<ITEM>` with `POSITION`, `LENGTH`, `NAME`, `SOURCE WAVE` + `FILE "audio/kick.wav"`, a MIDI item with `<SOURCE MIDI>` events, `<VOLENV2>` with `PT` points, and noise structs. Deterministic GUIDs from a seed.

## Tests

- `ReaperAdapterTests.cs` — track GUID identity and hash fallback; folder nesting; FX identity via `FXID`; header params parsed into `pluginName`/`pluginPath`/`presetName`/format; base64 payload extracted and `RewriteBlob` reproduces the original payload lines byte-for-byte when bytes are unchanged; round-trip of line width/indent; MIDI notes lifted (or advisory path exercised); envelope point identity and `selected` noise masking; timeline projection for audio and MIDI items; decode→encode byte-identical.
- `RppMidiCodecTests.cs` — event-line parse/serialise round-trip on synthetic input; unsupported events → `Unparsed` result (never throw).

## Gate

`dotnet build` / `dotnet test` as in step 0.

## Done when

- [ ] `ReaperRppAdapter` registered in `AdapterRegistry`
- [ ] FX payload extraction + `RewriteBlob` proven lossless on fixtures (unchanged bytes → identical text)
- [ ] All lifted structs have exact `ParamSpans`; tests edit each semantic field through the locator metadata and observe the diff

