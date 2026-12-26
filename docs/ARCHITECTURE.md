# Architecture

## Projects and layering

```text
Core (no deps)  ←  Native  ←  Formats      (ableton.als, reaper.rpp, dawproject)
                           ←  PluginState  (envelopes, vst3 container, codecs, clap probe)
                           ←  Audio        (wav/rf64, dsp, stems, preview, report)
                                   ↑
                                 Engine       (MergeOrchestrator, resolver, verification, doctor)
                                   ↑
                                   Vcs         (git driver/installer/textconv, p4 resolve/trigger)
                                   ↑
                                 Cli         (dawmerge verb dispatch, text/JSON output)
```

- `Core` references no other project and never `System.IO.Compression` or `System.Xml`. It owns
  the entity graph, field values, contracts (`IProjectAdapter`, `IPluginStateMergeHook`,
  `IFileCodec`, …), configuration, merge state, conflict/decision/auto-resolution records and the
  deterministic JSON source-generated context.
- `Native` owns lossless text documents (XML span model, RPP chunk parser, ZIP project container),
  codecs (gzip, zlib, hex lines, base64 lines), `AtomicFile`, `PathSafety` and `TempWorkspace`.
  Nothing in `Native` interprets project semantics.
- `Formats` contains the three adapters: codec, lifter (graph + fields + opaque blobs + noise
  digest), patcher (span splices + ID remap), reference remapper and timeline projector. Adapters
  lift plugin blobs but never interpret them.
- `PluginState` owns envelope sniffing, the `.vstpreset` container, JSON/XML state codecs, the
  plugin-state merge hook implementation and the CLAP probe host/worker.
- `Audio` owns WAV/RF64 reading and writing, the in-house DSP (FFT, alignment, null test, BS.1770
  loudness, true peak, dropout/clipping, spectrum, delta classifier), the content-addressed stem
  store, the preview renderer, snippet builder and the offline HTML report writer.
- `Engine` sits on Core/Native/Formats/PluginState/Audio. `MergeOrchestrator` is the single merge
  code path; `ResolverService` records decisions and applies them; `VerificationService` runs
  acoustic verification; `StemsService` manages stems; `ReportService` writes reports;
  `DoctorService` produces diagnostics.
- `Vcs` sits on Core/Engine. It never re-implements merging: the Git merge driver and Perforce
  resolve flow call `MergeOrchestrator.Run`. All process launches live in `GitProcess` and
  `PerforceClient`.
- `Cli` dispatches verbs (`CommandSpec` + `OptionSpec` tables), renders text or one JSON envelope,
  maps exceptions to exit codes and error codes, and performs the git/p4 probes doctor needs.

## Merge pipeline (`Engine.MergeOrchestrator.Run`)

1. **Inputs**: base, ours, theirs bytes + repository-relative path + `DawmergeConfig` + stored
   decisions.
2. **Fast paths** (`FastPathDecider`): identical → ours verbatim; one-sided change → that side
   verbatim; no decode, no re-encode.
3. **Adapter resolution**: `AdapterRegistry.Resolve(bytes, fileName)` sniffs gzip XML, RPP text or
   ZIP/DAWproject. Unknown input → `Unsupported` (exit 3) with the untouched ours bytes.
4. **Decode + lift** all three sides in parallel; decode/lift failures → `Corrupt` (exit 3) with the
   failing side named.
5. **Three-way merge** (`ThreeWayMergeEngine`): entity matching, field merging with policies,
   sequence merging, conflict factory, auto-resolutions, coverage via per-entity `NativeDigest`.
6. **Plugin-state evidence**: conflicts carrying plugin blobs are offered to
   `IPluginStateMergeHook` (`PluginStateMergeService`) which returns decisions or explicit opaque
   conflicts. The probe is used only when configured allowlisted and permitted.
7. **Acoustic pre-decisions** (when verification is attached and
   `audio.autoResolveAudioEquivalent` is set): trusted evidence may auto-resolve acoustic-sensitive
   conflicts; decisions carry scope ids as evidence.
8. **Patching** (`adapter.Apply`): the adapter applies non-overlapping span splices to the original
   ours document, remaps ids for donor entities, and copies untouched bytes verbatim.
9. **Self-check** (`MergeSelfCheck`): re-decode and re-lift the merged bytes; the result must match
   the merge result and reference integrity. A failure keeps ours and reports `self-check-failed`.
10. **Verification** (optional): `VerificationService` verifies the emitted bytes, stores the
    verdict on the state, writes snippets and the report. A `Failed` verdict becomes a blocking
    `AcousticVerification` conflict (unless a decision accepts it).
11. **State**: `<stateDir>/<id>/state.json` and stored inputs, written atomically.

## Plugin-state hook

`Formats` lift opaque blobs as `BlobFieldValue` with hash, size, encoding and raw text. The engine
passes plugin conflicts to `IPluginStateMergeHook`; `Engine.PluginStateMergeService` (over
`PluginState`'s `PluginStatePipeline`) sniffs documented envelopes, parses self-describing payloads
or `.vstpreset` chunks, and merges parameter-level changes where evidence exists. Everything else
stays an explicit `PluginOpaqueState` / `PluginResidualState` conflict.

## State, determinism and atomicity

- State rotation is inside the Git directory for Git worktrees, `.dawmerge/state` otherwise; the
  user may pass `--state-dir` or `DAWMERGE_STATE_DIR`.
- Deterministic output: fixed gzip headers, fixed ZIP ordering/timestamps, deterministic JSON
  property order, no timestamps in project output bytes.
- All writes use `AtomicFile` (temp file in the same directory, flush, rename, cleanup on failure).
- No-op merges and one-sided changes return the untouched side bytes.

## Verification and VCS

Git and Perforce only orchestrate: obtain base/ours/theirs bytes, invoke the single merge path,
write outputs, persist state and print the next command. Git uses `.gitattributes` + merge driver
(`%O %A %B %L %P`) + textconv; Perforce uses `p4 resolve`, `-ay`, `p4 print`, `p4 resolve -o` and a
`change-content` trigger. See [VCS_INTEGRATION.md](VCS_INTEGRATION.md).

## Guard rails and tests

- `Guards/ZeroNetworkGuardTests`: no network tokens or `#if NETWORK` in `src/**`.
- `Guards/PermissiveDependencyGuardTests`: no runtime packages; only `xunit.v3` test-only; no DLL
  references; `Directory.Packages.props` pins only xunit.
- `Guards/NoForbiddenBinariesTests`: no forbidden binaries/SDKs in `src/**`; `Process` only in
  allowlisted files.
- `Guards/AdrAndDocsTests`: AGENTS.md invariants/protocol and plan/doc layout.
- Conformance suite exercises all three adapters with synthetic fixtures generated in tests.
