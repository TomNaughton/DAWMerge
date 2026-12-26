# Step 15 — Acoustic verification orchestration

**Depends on:** [10](10-git-integration.md), [12](12-clap-probe.md), [14](14-stems-preview-report.md) · **Unlocks:** 16 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Connect merge state, stems, preview renders and CLAP renders into verdicts a musician can trust: quantify each conflict's audible impact, auto-resolve only on trusted audio-equivalence evidence, catch structural merge errors with preview invariants, and verify the merged result once a merged stem is bounced.

## Deliverables

- [ ] `VerificationScopeBuilder`, `VerificationService` + `IVerificationHook` in `MergeOrchestrator`
- [ ] `AudioEquivalencePolicy` (pre-decision auto-resolutions)
- [ ] `PreviewInvariantChecker`
- [ ] Post-bounce verification (`MergedVsExpected`)
- [ ] `PluginRenderProbe` (CLAP render mode) + `TestStimulus`
- [ ] CLI `verify`; driver/`resolve --apply` integration; report with acoustic section

## Files

```text
src/ConflictResolutionEngine.Engine/VerificationService.cs VerificationScopeBuilder.cs PreviewInvariantChecker.cs
   AudioEquivalencePolicy.cs PluginRenderProbe.cs TestStimulus.cs VerificationModels.cs
src/ConflictResolutionEngine.Engine/MergeOrchestrator.cs           (add IVerificationHook step)
src/ConflictResolutionEngine.PluginState/Clap/ClapProbeSession.cs  (render operation: activate/process/deactivate)
src/ConflictResolutionEngine.PluginState/Clap/ClapProbeProtocol.cs (render request/response)
src/ConflictResolutionEngine.Cli/Commands/VerifyCommand.cs
tests/ConflictResolutionEngine.Tests/Verify/VerificationScopeBuilderTests.cs AudioEquivalencePolicyTests.cs
   PreviewInvariantCheckerTests.cs PostBounceVerificationTests.cs VerificationServiceTests.cs
tests/ConflictResolutionEngine.Tests/Vcs/DriverVerificationTests.cs
```

## Design

### Scope building (`VerificationScopeBuilder.Build`)

- Inputs: `MergeResult`, timelines (ours/merged), `StemManifest`, `AudioConfig`.
- Per conflict with `AcousticScope` (or derived tracks/window): `VerificationScope(ScopeId, ConflictId?, Tracks, Window = [start − pad, end + pad], Kind = Conflict)`.
- Per auto-resolution touching audible fields (plugin state, gain/pan/mute, note fields): scope `Kind = AutoResolved` for equivalence checks.
- Session-level conflicts without a track → all timeline tracks, full length; no timeline → finding `ScopeUnresolved`, no audio checks.
- Cap `MaxScopes` (32): extra scopes collapse into one session-wide scope or are skipped with `ScopeLimit`.

### Audio sources per side (base / ours / theirs / merged)

1. **Stem**: `StemLocator.Find(projectPath, revisionHash, trackKey, Scope=Track|Region)`; `WavReader.ReadRegion` for the window; `Trusted = true`, source string `stem:<renderer>`.
2. **Preview** (only when `AudioConfig.Mode == "stems+preview"`): `PreviewRenderer` over the side's `TimelineProjection` for `[0, window.End]`; `Trusted = false`, source `preview`.
3. **Plugin render** (CLAP only, opt-in): `PluginRenderProbe` renders each side's plugin state through the plugin with a fixed stimulus; `Trusted = true`, source `plugin-render`; device-scoped, not mix-scoped.
4. Nothing available → scope `PendingNoAudio` (never `Failed`). The producing source is recorded on the scope result.

### `VerificationService.Verify`

`Verify(VerifyRequest(StateId, MergeState, SideBytes, ProjectPath, Config, Stems, Timelines, CancellationToken)) → AcousticVerificationSummary`:

1. Build scopes; load stems; resolve side buffers per the rules above.
2. Per scope compute `DeltaAnalysis`: `ours vs base`, `theirs vs base`, `ours vs theirs`; when a merged stem exists (`revision = hash(merged bytes)` or `state.FinalMergedHash`): `merged vs expected` (post-bounce rules).
3. Findings (codes): `conflict-inaudible` (both sides `InaudiblyDifferent`/`BitIdentical` from base), `conflict-audible`, `one-sided-audible`, `phase-inversion`, `dropout-detected`, `clipping-introduced`, `merged-stem-missing`, `merged-differs-from-chosen-side`, `collateral-change`, `preview-unsupported`, `stems-missing`, `stems-stale` (no stem for the side's revision hash, but older stems exist for the same track).
4. Verdict aggregation:
   - `Failed` — any `merged-differs-from-chosen-side`, `collateral-change`, merged `dropout-detected`, or a resolved conflict whose merged render contradicts the chosen side;
   - `PendingNoAudio` — no scope had any audio source;
   - `VerifiedWithWarnings` — audio present, no failure, but `merged-stem-missing`, `preview-unsupported`, `stems-missing`, `stems-stale` or `conflict-inaudible` findings exist;
   - `Verified` — every conflict scope had trusted audio, no failure, no warning findings.
5. Regenerate the HTML report with the acoustic section (`ReportService`); store the summary on `MergeState.Verification` and save the state.

### `AudioEquivalencePolicy` (pre-decision auto-resolutions)

- Preconditions: `config.Audio.AutoResolveAudioEquivalent == true`; the scope's sources are `Trusted` (stem or plugin-render, **never** preview); conflict kind is acoustic-sensitive (`FieldValue` on audible fields, `Plugin*`), never structural (`DeleteModify`, `AddAdd`, `Reorder`, `OpaqueChange`, `ReferenceIntegrity`, `ParentChange`).
- Rules:
  - both sides `BitIdentical`/`InaudiblyDifferent` from base → resolve `ours`, rule `audio.equivalent`;
  - exactly one side inaudible from base → take the audible side, rule `audio.inaudible-other-side`;
  - `ours vs theirs` `BitIdentical` → take `ours`, rule `audio.identical-render`.
- Applied inside the orchestrator's verification step as pre-decisions before emit; recorded as `AutoResolutions` with origin `AcousticEquivalence` and `EvidenceRefs` to the scope ids.
- Driver integration (`config.Driver.RunVerification`): a `Failed` verdict adds a blocking `AcousticVerification` conflict with options `accept-merged`, `ours`, `theirs`; the driver exits 1 with a resolvable state. `accept-merged` accepts the finding and re-emits without further changes.

### Preview invariant check (`PreviewInvariantChecker`)

- Runs when `AudioConfig.Mode == "stems+preview"`, timelines exist and `AudioConfig.EnablePreviewInvariants` (default true).
- For each auto-merged structural scope (tracks/clips/notes added, removed, moved, reordered): render ours preview and merged preview for the affected tracks and assert:
  - untouched tracks: buffers bit-identical;
  - changed tracks: merged render differs from ours exactly as expected (donor clip present at the new position — cross-checked against the donor preview within tolerance); mismatch → `collateral-change`;
  - merged graph clip sets equal the expected operations (no duplicate, no missing clip ids).
- Preview findings are warnings (`VerifiedWithWarnings`), never `Failed`, because preview is approximate; they catch merge-planning bugs early.

### Post-bounce verification

- Trigger: a merged stem was added (`audio add-stem --revision merged --state <id>`) and `dawmerge verify --state <id>` runs.
- Expected per scope: resolved conflict → the chosen option's side (or a plugin-render comparison when no stem exists for the merged plugin state); untouched region → `ours`.
- Compare merged stem (sliced to the window) vs expected: `BitIdentical`/`InaudiblyDifferent` → match; `Audible`/`Major` → `merged-differs-from-chosen-side` → `Failed`.
- Collateral: outside all scope windows, merged stem vs ours stem must be `BitIdentical`/`InaudiblyDifferent`, else `collateral-change`.
- `dawmerge verify [--state <id> | --latest] [--json] [--strict] [--report]`: exit 1 on `Failed` with `--strict`, else 0; prints verdict, per-scope table and report path.

### `PluginRenderProbe` (CLAP render mode)

- Protocol op `render`: `{ "statePath", "stimulus": "effect"|"instrument", "seconds": 2.0, "sampleRate": 48000 }`.
- Worker: create plugin, `load` state, query `audio-ports`/`note-ports`, `activate(sr, 1, 1024)`, `start_processing()`; per block build `clap_process_t` with float buffers + input events; effect stimulus = 0.25 s silence then 1.75 s of 1 kHz sine at −18 dBFS plus deterministic xorshift noise (seed `0xD4A`); instrument stimulus = note-ons 48 (C3) at 0.1 s, 55 at 0.6 s, 60 at 1.1 s, 0.4 s each, velocity 100 (`CLAP_EVENT_NOTE_ON`/`NOTE_OFF`); `stop_processing`, `deactivate`; raw float32 output file → `AudioBuffer`.
- Unsupported layouts (no audio outputs, instrument stimulus without a note port) → null + reason `render-unsupported`; the scope falls back to stems/preview/pending.
- `TestStimulus` owns the deterministic signal and MIDI definitions; `PluginRenderProbe` reuses `IClapProbeClient`.

## Tests (`tests/ConflictResolutionEngine.Tests/Verify/`)

- `VerificationScopeBuilderTests.cs` — scopes per conflict and auto-resolution; window padding; missing timeline → finding; cap.
- `AudioEquivalencePolicyTests.cs` — table of classifications × kinds × trust levels × config flag; structural kinds never auto-resolved; preview never trusted; evidence refs recorded.
- `PreviewInvariantCheckerTests.cs` — clean merge passes; corrupted plan (duplicated clip, wrong gain) yields `collateral-change`.
- `PostBounceVerificationTests.cs` — match → `Verified`; wrong chosen side → `Failed` (`merged-differs-from-chosen-side`); collateral change outside windows → `Failed`.
- `VerificationServiceTests.cs` — stems for base/ours/theirs + preview fallback; no audio → `PendingNoAudio`; verdict aggregation; report file exists and reloads.
- `DriverVerificationTests.cs` — `TempGitRepo` + stems: `driver.runVerification = true`; equivalent change auto-resolves (policy on); failing verification → exit 1 + `AcousticVerification` conflict; `accept-merged` + apply → exit 0.
- `PluginRenderProbe` tests with the fake client; real-plugin render test is skippable (`ClapProbeTests` category).

## Gate / Done when

- [ ] Every verdict path is reachable in tests (`Verified`, `VerifiedWithWarnings`, `Failed`, `PendingNoAudio`)
- [ ] No audio-equivalence auto-resolution can happen without a trusted stem/plugin render and the explicit config flag
- [ ] `dawmerge verify` works on a state produced by the Git driver, and the regenerated report shows the acoustic section


