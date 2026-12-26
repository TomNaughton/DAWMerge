# Step 14 — Stems, preview renderer, tone synth, snippets, HTML report, audio verbs

**Depends on:** [13](13-audio-foundation.md), [09](09-cli-skeleton.md) · **Unlocks:** 15 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Give humans ears and the verifier audio sources: a content-addressed stem store keyed by project revision, a deterministic preview renderer for the linear audio-clip subset, a tone synth for MIDI notes, WAV snippets per conflict side, and a single-file offline HTML report that plays them.

## Deliverables

- [ ] `StemManifest`, `StemEntry`, `StemStore`, `StemLocator`, `StemsService`
- [ ] `IMediaResolver`, `FileMediaResolver`, `ZipMediaResolver`, `PreviewRenderer`, `TimelineMixer`, `ToneSynth`
- [ ] `SnippetBuilder`, `AcousticReportModel`, `HtmlReportWriter`, `SvgChart`, `SnippetEmbedder`
- [ ] CLI verbs: `audio add-stem|list-stems|render-plan|gc`, `hear`, `report`

## Files

```text
src/ConflictResolutionEngine.Audio/Stems/StemManifest.cs StemEntry.cs StemStore.cs StemLocator.cs StemKey.cs
src/ConflictResolutionEngine.Audio/Render/IMediaResolver.cs FileMediaResolver.cs ZipMediaResolver.cs
   PreviewRenderer.cs TimelineMixer.cs ToneSynth.cs SnippetBuilder.cs
src/ConflictResolutionEngine.Audio/Report/AcousticReportModel.cs HtmlReportWriter.cs SvgChart.cs SnippetEmbedder.cs
src/ConflictResolutionEngine.Engine/StemsService.cs ReportService.cs
src/ConflictResolutionEngine.Cli/Commands/AudioCommands.cs HearCommand.cs ReportCommand.cs
tests/ConflictResolutionEngine.Tests/Audio/StemStoreTests.cs PreviewRendererTests.cs ToneSynthTests.cs
   SnippetAndReportTests.cs
tests/ConflictResolutionEngine.Tests/Cli/AudioVerbTests.cs
```

## Design

### Stem store (`StemStore`)

- Location: `<repo>/.dawmerge/audio/manifest.json` + `<repo>/.dawmerge/audio/blobs/<sha256>.wav` (git-ignored; teams may commit the manifest, rarely the blobs).
- `StemEntry`: `Id` (`st-` + 10 hex of sha256(projectPath|revision|trackKey|scope|start|duration)), `ProjectPath` (repo-relative, `/` separators), `ProjectRevision` (`ContentHash` of the project file bytes at that revision; `HEAD` resolves via `git show HEAD:<path>`, `merged` needs `--state` and uses `state.FinalMergedHash` or `PartialMergedHash`), `TrackKey`, `TrackName`, `Scope` (`Track|Bus|Master|Region`), `StartSeconds`, `DurationSeconds`, `Format`, `BlobFile`, `BlobHash`, `Renderer`, `ToolVersion`, `RenderedAtUtc`, `StateId`.
- `Add(wavBytes, entry)`: reads WAV info (PCM 16/24/32 or float 32/64), stores the blob by SHA-256 (dedup, atomic), upserts the manifest entry (same `Id` = re-render wins; old blob left for `gc`).
- `StemLocator.Find(manifest, projectPath, revision, trackKey, scope)`; `Gc(dryRun)` deletes blobs no entry references.
- `audio add-stem --project <path> --file <wav> --scope track|bus|master|region --track <name|key> [--revision <hash|HEAD|merged>] [--state <id>] [--renderer <name>] [--start <s> --duration <s>] [--json]`: resolves `--track` by unique case-insensitive name in the lifted graph (ambiguity → error listing candidate keys), checks sample rate/channels against existing entries of the same project (mismatch → error unless `--allow-mismatch`, which records a warning), stores.
- `audio render-plan --project <path> [--state <id>] [--out <md>]`: tracks (name, key, kind), conflict regions per track when a state is given, and ready-to-copy `dawmerge audio add-stem …` commands; markdown output.

### Media resolution and preview

- `IMediaResolver`: `ResolvedMedia? Resolve(string source)` → `AudioBuffer?` + `Resolved(bool)` + `Reason`. `FileMediaResolver(baseDir)`: relative/absolute WAV paths under the repo root (outside → refused unless `--allow-external-media`). `ZipMediaResolver(ZipProjectDocument)`: `zip:<entry>` paths. Per-instance cache.
- `PreviewRenderer.Render(TimelineProjection timeline, IMediaResolver media, RenderOptions options, ct) → PreviewRenderResult(Buffer, SkippedClips, UnsupportedReason?)`:
  - length = max clip end + `PadSeconds` (default 0); output 48 kHz stereo (option `SampleRate`; sources at other rates → skipped `sample-rate-unsupported`, resampling is backlog);
  - per clip: `IsPreviewSupported` required (else skipped + reason); resolve media (missing → skipped `media-missing`); slice `[SourceOffsetSeconds, +LengthSeconds]`; clip gain; linear fade-in/out; place at `StartSeconds`; sum;
  - track pass: mute/solo (any solo → only soloed tracks); linear volume; pan = **linear balance approximation** (`left = 1 − max(0, pan)`, `right = 1 + min(0, pan)`); mono sources duplicated to stereo; the approximation is stated in report notes;
  - deterministic: same inputs → identical float buffer (no randomness, no wall clock).
- `ToneSynth.Render(TimelineProjection timeline, ToneSynthOptions options) → AudioBuffer`: per note a sine at `440·2^((pitch−69)/12)`, 5 ms attack, exponential decay τ = 0.25 s, amplitude 0.2, centred; deterministic; labelled synthetic in every consumer.

### Snippets (`SnippetBuilder`)

- `Build(scope, sides, options) → SnippetSet`: region = `[scope.StartSeconds − 1, scope.EndSeconds + 1]` clamped to the buffer; sides supplied by the caller: `base`, `ours`, `theirs`, optional `merged`, optional `delta` (aligned `ours − theirs`); each rendered to 16-bit WAV with `WavWriter` (optional deterministic TPDF dither seeded from `StateId`), written to `<stateDir>/<id>/snippets/<scopeId>-<side>.wav`; capped by `AudioConfig.MaxSnippets`.

### Report model and writer

- `AcousticReportModel` (JSON-serialisable): `StateId`, `ProjectPath`, `GeneratedAtUtc`, `ToolVersion`, `Verdict`, `Conflicts[]` (id, kind, path, field, options, resolution), `Scopes[]` (`AcousticScopeResult` with window, track, per-side metrics, classification, reasons, findings), `Snippets[]` (`ScopeId`, `Side`, `File`, `DataUri?`), `Notes[]`.
- `HtmlReportWriter.Write(model, snippets, path)`: single HTML file; inline CSS; `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; media-src data:">`; **no scripts, no external URLs**; header (project, state, tool version, generated-at, verdict banner), conflict table, per-scope cards with a metrics table (residual dBFS, LUFS ref/cand/Δ, true peak, classification, reasons), `<audio controls src="data:audio/wav;base64,…">` when `EmbedAudio` and within `MaxEmbeddedSnippets` (else link to the snippet file), inline SVG band-energy chart (`SvgChart`), findings list, and a `<script id="dawmerge-report" type="application/json">` block carrying the model JSON (`</` escaped as `<\/`).
- `SnippetEmbedder.ToDataUri(wavBytes)`; `ReportService.WriteReport(state, verification?) → path` regenerates `<stateDir>/<id>/report.html` (called by the driver on conflicts when `driver.writeReport`, by `resolve`, `verify`, `report`).

### CLI

- `audio add-stem|list-stems|render-plan|gc` as specified; `audio list-stems --json` returns entries.
- `hear [--state <id>] <conflictId|scopeId> --side base|ours|theirs|merged|delta [--out <wav>]`: reads the latest verification summary on the state; without `--out` writes a temp WAV and opens it with the OS default handler (`Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })`, allowlisted in `HearCommand.cs`); `--side merged` before a merged snippet exists → clear message, exit 1.
- `report [--state <id>] [--open]`: rebuilds/prints the report path; `--open` uses the same OS handler (`ReportCommand.cs` allowlisted).

## Tests

- `StemStoreTests.cs` — add/dedup/replace; `StemLocator` by all keys; `gc` keeps referenced blobs; manifest round-trip; revision `HEAD`/`merged` resolution (inject a revision-resolver delegate until the git helper exists, then use `TempGitRepo`).
- `PreviewRendererTests.cs` — two tones at known offsets/gains mix to expected samples; fades; mute/solo; unsupported clip → skipped, never silent; zip media resolver; media missing → skipped with reason.
- `ToneSynthTests.cs` — determinism, pitch frequency, envelope bounds, clipping safety for stacked notes.
- `SnippetAndReportTests.cs` — snippet WAV valid and 16-bit; report contains CSP meta, data URIs and the JSON block with `</script` escaped; zero `http`/`https` occurrences; SVG present; report size bounded by `MaxEmbeddedSnippets`.
- `AudioVerbTests.cs` — add-stem/list/render-plan/gc JSON contracts; `hear --out` writes a WAV; `report` prints the path.

## Gate / Done when

- [ ] `dawmerge audio …`, `hear`, `report` work end-to-end on a fixture DAWproject that contains a generated WAV media entry
- [ ] Guard allowlist contains only `HearCommand.cs` and `ReportCommand.cs` for the OS-open calls
- [ ] Reports open offline with audio playback and zero network requests (CSP + grep test)


