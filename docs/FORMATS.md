# Formats

All supported projects are handled by the same adapter contract:

- **Codec** (`IFileCodec`): `CanHandle(bytes, fileName)`, `Decode(bytes, fileName) → NativeDocument`,
  `Encode(document) → bytes`.
- **Lift** (`IProjectAdapter.Lift`): produces a `ProjectGraph` of entities with fields, opaque
  blobs, stable ids, sequence order and a per-entity noise-stripped `NativeDigest`.
- **Apply** (`IProjectAdapter.Apply`): patches the original lossless document with span splices and
  ID remaps; untouched regions are copied byte-for-byte.
- **Timeline** (`IProjectAdapter.ProjectTimeline`): projects tracks/clips/MIDI for stems, preview
  rendering and verification scopes.

No adapter interprets plugin bytes. Blobs are carried with hash, size, encoding and raw text; the
plugin-state layer interprets them behind `IPluginStateMergeHook`.

## Ableton `.als` (`ableton.als`)

- **Container**: gzip-compressed XML (`AlsCodec` over `GzipCodec` + `LosslessXmlDocument`). The
  XML is kept as exact byte spans; gzip re-encode is deterministic (fixed header, no mtime).
- **Lifted fields**:
  - Track: `name`, `volume`.
  - Device: `name`, `plugin.format`, `plugin.id`, `plugin.name`, `plugin.vendor`,
    `plugin.state` (blob; hex text from `ProcessorState`/`Vst3Preset`).
  - Clip: `clip.name`; notes carry `NoteId` for stable matching when present.
  - Scene: `name`; Locator: `name`.
- **IDs**: Live 12 XML `Id` attributes on clips/devices; tracks are identified by their schema
  locator/`Id`; `AlsIdAllocator` allocates unused ids for donor entities.
- **Noise list** (`AlsNoiseFields`): volatile editor/session state such as zoom, view, cache
  counters and timestamps. Noise is excluded from `NativeDigest` and from conflicts.
- **Patching**: `AlsPatcher` writes span splices at the located XML element/attribute/text spans;
  MIDI note relocations preserve spans; reference remapping keeps clip/device `Id` references
  consistent.
- **Plugin blobs**: hex text in the device state element is lifted as `BlobFieldValue` (media type
  `plugin-state`); it may decode to zlib or a `.vstpreset` and is interpreted only by the
  plugin-state hook.

## REAPER `.rpp` (`reaper.rpp`)

- **Container**: plain-text chunk format (`<TOKEN params …>` … `>`). `LosslessChunkParser` keeps
  every chunk's exact text span and token structure.
- **Lifted fields**:
  - Track (GUID `<TRACK ... GUID>`): `name`, `volume` (from `VOLPAN`), pan, mute/solo, colour.
  - FX chunks (`<VST>`, `<CLAP>`, `<AU>`, `<JS>`): plugin identity and base64 state lines lifted
    as opaque plugin-state blobs (`RppPluginChunkCodec`).
  - Items/clips: position, length, name, source file, take names.
  - MIDI events in `<SOURCE MIDI>`: note/tempo/time-signature events (`RppMidiCodec`).
  - Envelopes: envelope points per parameter.
- **IDs**: GUIDs on tracks/FX/items; `RppIdAllocator` generates new GUIDs for donor entities.
- **Noise list** (`RppNoiseFields`): editor-only state, view/zoom, last-touch fields, timestamps.
- **Patching**: `RppPatcher` applies text-span splices inside the original chunk document.
- **MIDI**: events are lifted into comparable records with a codec that can re-emit them into the
  same chunk layout.

## DAWproject `.dawproject` (`dawproject`)

- **Container**: ZIP (`ZipProjectDocument`) with `project.xml`, `metadata.xml`, media and optional
  state files. The lossless ZIP model preserves entry order, timestamps, external attributes and
  untouched entry bytes; text entries accept span splices. ZIP caps, traversal rejection and the
  decompression-ratio guard run on every decode.
- **IDs**: entities are `referenceable` (`xs:ID id`); `DawProjectIdAllocator` mints new ids for
  donor entities. References (`reference` attributes) are remapped on patch.
- **Lifted fields**: Project/arrangement (`tempo`, `timeSignature`), Track (`name`, `color`,
  `volume`, `pan`, `muted`, `solo`), Channel/Device (`name`, `deviceRole`, `load`), plugin
  instances (`Vst3Plugin`, `ClapPlugin`, `Vst2Plugin`, `AuPlugin` with ids/vendor/version and an
  optional `<State>` file reference), typed parameters (`RealParameter`, `BoolParameter`,
  `EnumParameter`, `IntegerParameter` with `id`/`value`), Clip/ClipSlot, Scene, Marker, Warp.
- **Noise list** (`DawProjectNoiseFields`): editor metadata and non-semantic attributes.
- **Patching**: splices into `project.xml` text spans plus binary entry replacement/append for
  plugin-state files; the timeline projector drives stems/preview.
- **Media**: `zip:` references resolve inside the archive (`ZipMediaResolver`), file references are
  confined to the repository/project root by `PathSafety`.

## Opaque formats

`.ptx`, `.cpr`, `.logicx`, `.song`, `.flp`, `.aup3` and any extension matched by
`adapters.opaqueGlobs` use conflict-only mode: a one-sided change auto-resolves to that side
verbatim; a two-sided change is a conflict; no bytes are interpreted. Register extra globs with
`dawmerge git install --opaque <glob>` and `adapters.opaqueGlobs`.

## Determinism and conformance

The shared conformance suite (`Formats/FormatAdapterConformanceTests`, `DerivedConformanceTests`)
runs against all three adapters with synthetic fixtures:

- no-op merge returns the untouched side bytes verbatim;
- repeated merges are byte-identical;
- decode → encode is stable for untouched documents;
- lift is deterministic and idempotent;
- patcher round-trips every lifted field;
- self-check passes on merged output and fails on tampered output.

A new adapter is enabled by default only after this suite passes, its fixtures are synthetic, its
format reference is public and its licence is permissive (see [ROADMAP.md](ROADMAP.md)).
