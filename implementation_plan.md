# Implementation Plan — `dawmerge` (`ConflictResolutionEngine`)

**Goal:** build `dawmerge`, a local-first, headless .NET 10 CLI that semantically three-way-merges native DAW project files (Ableton `.als`, REAPER `.rpp`, DAWproject `.dawproject`), introspects plugin state without binary reverse engineering, verifies merges acoustically, and runs inside Git and Perforce workflows.

This is the master index. Every implementation step has its own plan file under [`plans/`](plans/), written in execution order. Simple steps share a file (5+6, 17+18). Execute the steps in order; each file ends with its own gate and "done when" checklist.

## Verified context

- Workspace was greenfield (no git repo) when this plan was written.
- Ableton `.als` is gzip-compressed XML; `mattypie/alsdiff` documents that a 20-track project can reach 200,000 lines of XML and that plugin state is an opaque blob it cannot interpret. Live 12 XML carries `Id` on clips/devices and `NoteId` on notes (public fixtures); VST3 state in Live is hex text in `ProcessorState`, and a public sample decodes to bytes containing a zlib header (`78 9C`).
- REAPER `.rpp` is a plain-text chunk format (`<TOKEN params … >`, closing `>`) with GUIDs on tracks/FX/items; plugin state is text-encoded (base64 lines) inside `<VST>`/`<CLAP>` chunks.
- DAWproject (MIT, Bitwig) is a ZIP (`project.xml`, `metadata.xml`, audio) whose XSD makes entities `referenceable` (`xs:ID id`), models plugin instances as `Vst3Plugin`/`ClapPlugin`/`Vst2Plugin`/`AuPlugin` with an optional `<State>` file reference, and types device parameters (`RealParameter`, `BoolParameter`, `EnumParameter`, `IntegerParameter`). Supported by Bitwig 5.0.9, Studio One 6.5, Cubase 14, Cubasis 3.7.1, VST Live 2.2, n-Track 10.2.2.
- The VST3 `.vstpreset` container is publicly documented (`vstpresetfile.h`): header id `VST3`, `int32` version, 32-byte ASCII class id, `int64` chunk-list offset; chunk list id `List`, `int32` count, entries `(4-char id, int64 offset, int64 size)`; chunk ids `Comp`, `Cont`, `Prog`, `Info`.
- CLAP is MIT with a plain C ABI: `clap_entry` (`init`/`deinit`/`get_factory`), plugin factory, `clap.state` (`save`/`load` over `clap_ostream`/`clap_istream`), `clap.params` (`count`/`get_info`/`get_value`/`value_to_text`/`flush`). Hostable from C# with `NativeLibrary` + unmanaged function pointers; no SDK licence needed.
- Git merge drivers: `merge.<name>.driver` invoked with `%O %A %B %L %P`, selected by `.gitattributes` `merge=<name>`, exit 0 clean / non-zero conflict, result written into `%A`; `diff.<name>.textconv` powers `git diff`. Perforce: `p4 resolve -ay` (accept yours), `p4 print -q file#rev` and `file@=change`, `p4 resolve -o` (base change), `change-content` triggers reject submit on non-zero exit.
- Local environment: .NET SDK 10.0.116 / 10.0.405 / 11.0.101, VS 18 Community (MSVC 14.52), CMake 4.2, Git 2.56, `gh`; no DAWs, no VST3/CLAP plugins, no `p4`, no ffmpeg — therefore all fixtures are synthetic and Perforce is tested through a fake `p4` shim.
- Conventions adopted from the user's `CodeAlias` repo: `.slnx`, `Directory.Build.props` (`net10.0`, nullable, `TreatWarningsAsErrors`, deterministic, lock files), Central Package Management, `global.json` with `Microsoft.Testing.Platform`, `xunit.v3` 4.0.4, `sealed` by default, records for DTOs, `CancellationToken` everywhere, permissive licences only, no FFmpeg, zero network.

## Invariants (apply to every step)

1. **No silent loss.** Every base→side difference is explained by lifted fields, plugin-state evidence, or an explicit decision. A noise-stripped `NativeDigest` per entity catches un-lifted native changes; entities with opaque changes merge only by wholesale side choice.
2. **No guessing inside opaque bytes.** Only documented containers, documented compression (zlib/gzip/zip), self-describing payloads (JSON/XML text) and values a plugin reports through CLAP are interpreted. Everything else is an opaque conflict with hashes, sizes and audio evidence.
3. **No audio claim without audio evidence.** Verification verdicts are `Verified`, `VerifiedWithWarnings`, `Failed`, `PendingNoAudio`.
4. **Local-first.** Zero network code in `src/**` (guard test). The HTML report is one file with `Content-Security-Policy default-src 'none'` and data-URI audio.
5. **Permissive licences only.** No runtime NuGet packages; test-only `xunit.v3`; vendored CLAP headers (MIT) only. No VST3 SDK, JUCE, FFmpeg, NAudio, System.CommandLine.
6. **Deterministic + atomic.** Same inputs and tool version → byte-identical output. No-op merges return the untouched side verbatim (no re-encode churn). All writes go through `AtomicFile`.
7. **Plugins are code.** Probe off by default, allowlisted, OS plugin directories only (never repo paths), always in a killable child process with a timeout.

## Architecture at a glance

```text
Core (no deps)  ←  Native  ←  Formats      (als, rpp, dawproject)
                           ←  PluginState  (envelopes, vst3 container, codecs, clap probe)
                           ←  Audio        (wav, dsp, stems, preview, report)
                                   ↑
                                 Engine       (MergeOrchestrator, resolver, verification, services)
                                   ↑
                                   Vcs         (git driver/installer/textconv, p4 resolve/trigger)
                                   ↑
                                   Cli         (dawmerge verb dispatch, text/JSON output)
```

- One merge code path: `Engine.MergeOrchestrator.Run` is used by `dawmerge merge`, the Git merge driver, `dawmerge p4 resolve`, and `dawmerge resolve --apply`.
- `Core` never references `Native`, formats, plugin state, audio, or `System.IO.Compression`/`System.Xml`.
- Formats lift blobs but never interpret them; interpretation happens behind `IPluginStateMergeHook`, implemented by `Engine.PluginStateMergeService` over the `PluginState` project.
- Audio verification is evidence-based: stems → preview renderer (linear audio-clip subset) → CLAP render probe → post-bounce verification; no DAW is ever driven.

## Step index

| Step | Plan file | Scope | Depends on |
|---|---|---|---|
| 0 | [00-bootstrap.md](plans/00-bootstrap.md) | Repo, solution, build props, guard tests, AGENTS.md, ADRs | — |
| 1 | [01-core-model-contracts-config-state.md](plans/01-core-model-contracts-config-state.md) | Entity graph, field values, contracts, config, merge state, JSON | 0 |
| 2 | [02-native-lossless-layer.md](plans/02-native-lossless-layer.md) | Lossless XML/RPP/ZIP docs, gzip/zlib/hex/base64, atomic IO | 1 |
| 3 | [03-ableton-adapter.md](plans/03-ableton-adapter.md) | `.als` codec, lift, noise list, plugin blob, semantic diff + text projection | 2 |
| 4 | [04-reaper-adapter.md](plans/04-reaper-adapter.md) | `.rpp` codec, lift, FX chunk blobs, MIDI events, envelopes | 2 |
| 5+6 | [05-06-dawproject-adapter-and-conformance.md](plans/05-06-dawproject-adapter-and-conformance.md) | `.dawproject` adapter + shared conformance suite for all three adapters | 2, 3, 4 |
| 7 | [07-three-way-merge-engine.md](plans/07-three-way-merge-engine.md) | Format-agnostic three-way merge, policies, conflicts, coverage, decisions | 1, 3 |
| 8 | [08-patchers-and-self-check.md](plans/08-patchers-and-self-check.md) | Patchers for all three adapters, ID remap, orchestrator, `merge` verb, perf | 5+6, 7 |
| 9 | [09-cli-skeleton.md](plans/09-cli-skeleton.md) | Arg reader, host, exit codes, JSON envelope, `diff`/`textconv`/`merge` verbs | 8 |
| 10 | [10-git-integration.md](plans/10-git-integration.md) | Merge driver, installer, textconv, resolve flow, state in git dir, e2e tests | 9 |
| 11 | [11-plugin-state-foundation.md](plans/11-plugin-state-foundation.md) | Envelope sniffer, VST3 `.vstpreset` container, JSON/XML codecs, merge hook | 8 |
| 12 | [12-clap-probe.md](plans/12-clap-probe.md) | CLAP ABI host, worker protocol, param read/resynthesis, allowlist, test plugin | 11 |
| 13 | [13-audio-foundation.md](plans/13-audio-foundation.md) | WAV/RF64, FFT, alignment, null test, BS.1770 loudness, spectra, classifier | 2 |
| 14 | [14-stems-preview-report.md](plans/14-stems-preview-report.md) | Stem store, preview renderer, tone synth, snippets, HTML report, audio verbs | 13, 9 |
| 15 | [15-verification-orchestration.md](plans/15-verification-orchestration.md) | Scope builder, audio-equivalence, preview invariants, post-bounce, CLAP render | 10, 12, 14 |
| 16 | [16-perforce.md](plans/16-perforce.md) | `p4 resolve` flow, `--p4-accept`, `change-content` trigger, fake-p4 tests | 10, 15 |
| 17+18 | [17-18-hardening-packaging-backlog.md](plans/17-18-hardening-packaging-backlog.md) | Doctor, config init, state pruning, security review, publish, docs, backlog | 16 |

Grouped files: **5+6** (the conformance suite is only meaningful once all three adapters exist) and **17+18** (hardening and backlog are both documentation/packaging work).

## v1 scope

- Native semantic three-way merge for `ableton.als`, `reaper.rpp`, `dawproject` (all three required together).
- Plugin-state introspection: documented envelopes/containers/codecs + CLAP probe; explicit opaque/residual conflicts otherwise.
- Acoustic verification: in-house WAV/RF64 + DSP, stems, preview renderer, CLAP render probe, snippets, offline HTML report.
- Git (driver, textconv, installer, resolve flow) and Perforce (`p4 resolve`, `-ay`, `change-content` trigger).
- Opaque-format conflict-only mode for `.ptx`, `.cpr`, `.logicx`, `.song`, `.flp`, `.aup3` (one-sided changes auto-resolve; two-sided → conflict state) and the DAWproject mirror bridge.

## Explicit non-goals

- No native parsing of Pro Tools, Cubase, Logic, Studio One, FL Studio, Audacity projects in v1.
- No VST3 parameter probing (SDK licence); VST3 is handled only via the documented `.vstpreset` container and text codecs; an external helper hook is reserved.
- No GUI application; the only UI is the static HTML report opened in the user's browser.
- No automatic DAW rendering, no audio decoding beyond WAV/RF64, no cloud sync, no telemetry, no auto-update.

## Global gates (run before every commit)

```powershell
dotnet build ConflictResolutionEngine.slnx -c Release
dotnet test  --solution ConflictResolutionEngine.slnx -c Release --no-build
```

Optional, only when changing the native test plugin: `pwsh tests/native/ClapTestPlugin/build.ps1` (skipped on machines without CMake/MSVC).

## Progress

- [ ] 0 Bootstrap · [ ] 1 Core · [ ] 2 Native · [ ] 3 Ableton · [ ] 4 REAPER · [ ] 5+6 DAWproject + conformance
- [ ] 7 Merge engine · [ ] 8 Patchers + self-check · [ ] 9 CLI · [ ] 10 Git · [ ] 11 Plugin state · [ ] 12 CLAP probe
- [ ] 13 Audio · [ ] 14 Stems/preview/report · [ ] 15 Verification · [ ] 16 Perforce · [ ] 17+18 Hardening + backlog


