# Roadmap (post-v1 backlog)

v1 is feature-complete: semantic three-way merge for Ableton `.als`, REAPER `.rpp` and DAWproject
`.dawproject`; plugin-state introspection (documented envelopes/containers/codecs + CLAP probe);
acoustic verification (stems, preview renderer, CLAP render probe, snippets, offline HTML report);
Git integration (merge driver, installer, textconv, resolve loop); Perforce integration
(`p4 resolve`, `-ay`, `change-content` trigger); opaque-format conflict-only mode; and hardening
(`doctor`, `config init`, state housekeeping, error taxonomy, security review, publish).

The items below are deliberately deferred. **Entry criteria for every item:** a public
format/spec reference, no forbidden licence, synthetic fixtures only, and the shared conformance
suite passing before the adapter is enabled by default.

| Item | Why deferred | Entry criteria / notes |
|---|---|---|
| Ardour `.ardour` adapter (XML) | needs its own schema mapping + fixtures | XML lift like ALS; ids from session XML; preview via its tempo map |
| LMMS `.mmpz` adapter (gzip XML) | not required for v1 | reuse `GzipCodec` + XML lift |
| FL Studio `.flp` adapter | binary event format with a community-documented spec (PyFLP); parser must be written from the public spec only | fixture builder from the spec; no reverse engineering |
| Audacity `.aup3` adapter | SQLite container; would add `Microsoft.Data.Sqlite` (MIT) — needs owner licence review | project/document table merge; sample blocks opaque |
| Deep scene/arranger content for DAWproject | scenes are opaque in v1 | lift `ClipSlot`/scene lanes as children |
| Warped/stretched audio and resampling in preview | preview limited to 1:1 48 kHz clips | windowed-sinc resampler + documented warp approximation, labelled approximate |
| Sub-sample lag alignment; mixed stem sample rates | v1 requires identical layout | fractional lag + resampling, trust flag stays |
| VST3 parameter probe | VST3 SDK licence is not permissive | owner decision: external helper protocol (same JSON as CLAP probe) or licence approval; `IPluginStateMergeHook` isolates it |
| External probe helper protocol | reserved extension point | stdin/stdout JSON inspect/resynthesize/render, same allowlist rules |
| Binary plist state codec | text plists already parse as XML | add `bplist00` reader when a real payload needs it |
| FLAC/AIFF/MP3 media | WAV/RF64 only in v1 | decoders only if licence-clean; stems stay WAV |
| Linux/macOS plugin catalog verification | Windows-first | catalog already lists POSIX roots; verify against real installs |
| Richer report UI (waveform overlay, keyboard A/B) | static no-script report in v1 | inline JS only with CSP updated; must stay offline |
| Perforce server-side acoustic gate | trigger checks parse/invariants only | requires a stem storage design for the depot |

## Explicit non-goals (v1)

- No native parsing of Pro Tools, Cubase, Logic, Studio One, FL Studio, Audacity projects in v1
  (opaque conflict-only mode only).
- No VST3 parameter probing (SDK licence); no SDK, no JUCE, no FFmpeg, no NAudio.
- The headless engine and static report remain usable independently. The [desktop application](DESKTOP.md) adds a graphical workflow.
- No automatic DAW rendering, no audio decoding beyond WAV/RF64, no cloud sync, no telemetry, no
  auto-update, no network code in `src/**`.
