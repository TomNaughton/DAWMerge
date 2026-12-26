# Plugin state

Plugin state is opaque unless it is a documented envelope/container, a documented compression
format, a self-describing text payload, or a value the plugin reports through CLAP. Invariant 2:
**no guessing inside opaque bytes**.

## Pipeline

```text
blob bytes/text
  → EnvelopeSniffer            (documented layers, depth cap 8)
  → Vst3PresetContainer        (.vstpreset: Comp/Cont/Prog/Info chunks)
  → JsonStateCodec / XmlStateCodec / VST3 chunk merge
  → PluginStateMerger          (parameter deltas vs opaque decision)
  → IPluginStateMergeHook      (Engine.PluginStateMergeService)
```

### Envelopes and codecs

- **Hex lines** (`HexLinesCodec`) and **base64 lines** (`Base64LinesCodec`): the text encodings used
  by Ableton (`ProcessorState` hex) and REAPER (`<VST>`/`<CLAP>` base64 lines).
- **Gzip** (`GzipCodec`) and **zlib** (`ZlibCodec`): documented compression only; output is bounded
  by `PluginProbeConfig.MaxStateBytes` and per-layer caps. Gzip re-encode is deterministic (fixed
  header, no mtime).
- **ZIP** state payloads use the capped `ZipProjectDocument`.
- **EnvelopeSniffer** peels documented layers (hex/base64/zlib/gzip) up to `MaxDepth = 8`; when
  the cap is reached the remaining layers stay unopened and a warning is recorded.
- **JSON/XML text codecs** (`JsonStateCodec`, `XmlStateCodec`) read self-describing parameter maps
  (name/value pairs) into `ParameterSnapshot`s and can write edited values back only where the
  text structure is unambiguous.
- **VST3 `.vstpreset`** (`Vst3PresetContainer`, `Vst3PresetParser`): publicly documented header
  (`VST3`, version, 32-byte class id, int64 chunk-list offset), chunk list (`List`, count, entries
  with 4-char id/offset/size) and chunk ids `Comp`, `Cont`, `Prog`, `Info`. Offsets and sizes are
  validated against the blob length, chunk count is capped, and malformed containers are rejected
  with an error, never partially applied.

### Merge behaviour

The hook (`PluginStateMergeService`) receives base/ours/theirs blobs plus display path and identity:

- When both sides changed parameters that the codec can edit independently, the parameter deltas
  are merged and the resulting bytes are produced from the base/ours document (chunk-level merge
  for `.vstpreset`, text-level edit for JSON/XML).
- When only one side changed the blob, that side's blob is taken verbatim.
- When both sides changed opaque bytes, or the parameter map does not cover the change, the result
  is an explicit conflict:
  - `PluginOpaqueState` — cannot interpret the payload;
  - `PluginResidualState` — parameters merged but residual bytes differ;
  - `PluginNonParametric` — payload exposes no mergeable parameters.
  Conflicts carry hashes, sizes and raw text for review and offer wholesale side choices.
- Audio evidence (stems) can later auto-resolve a plugin conflict only under
  `audio.autoResolveAudioEquivalent` and only when all sides resolve to trusted audio (see
  [ACOUSTIC_VERIFICATION.md](ACOUSTIC_VERIFICATION.md)).

## CLAP probe

The probe is the only way to obtain plugin-reported values. It is **off by default**.

- **Policy** (`ClapProbePolicy`): requires `pluginProbe.mode = "allowlist"`, a CLAP identity or a
  matching binding, an `allowedPlugins` entry matching plugin id or binary path, and a binary that
  resolves inside an OS plugin root. `DAWMERGE_PLUGIN_PROBE=1` only flips the mode; it never widens
  the allowlist.
- **Catalog** (`ClapPluginCatalog`): OS plugin roots only — `%CommonProgramFiles%\CLAP` on Windows,
  `/usr/lib/clap` and `~/.clap` on Linux, `~/Library/Audio/Plug-Ins/CLAP` and
  `/Library/Audio/Plug-Ins/CLAP` on macOS. Symlinks escaping the root and any path inside a Git
  work tree are rejected.
- **Bindings** (`pluginProbe.bindings`): map a device display-path glob to a `pluginId` and
  absolute `binaryPath` when the project does not carry the binary path (for example DAWproject
  `ClapPlugin`).
- **Worker** (`ProcessClapProbeClient` → hidden `dawmerge plugin-probe --request <file> --response <file>`):
  a separate child process with a timeout, minimal environment, working directory inside a temp
  workspace and writes confined to the workspace. The worker re-checks the allowed root before
  `NativeLibrary` loads the plugin. The process tree is killed on timeout; outcomes map to
  `probe-denied`, `probe-timeout` or `probe-crashed`.
- **ABI** (`ClapAbi`): mirrors the MIT CLAP C headers in `third_party/clap` — `clap_entry`
  (`init`/`deinit`/`get_factory`), plugin factory, `clap.state` save/load over
  `clap_ostream`/`clap_istream`, and `clap.params` (`count`/`get_info`/`get_value`/`value_to_text`/
  `flush`).
- **Uses**:
  - parameter introspection: read parameter ids, names, values and text for evidence/classification;
  - resynthesis (`pluginProbe.allowResynthesis`, opt-in): load a side's state, apply parameter
    changes and save the resulting state;
  - render probe (`audio.pluginRender`): render the plugin state offline for a short stimulus to
    produce trusted audio evidence.
- **Caps**: `pluginProbe.maxStateBytes` (default 64 MiB), `pluginProbe.timeoutSeconds` (default
  10 s), request/response JSON size caps.

The synthetic MIT test plugin (`tests/native/ClapTestPlugin`) exercises the ABI and probe in tests;
it is never committed as a prebuilt binary outside its build folder.
