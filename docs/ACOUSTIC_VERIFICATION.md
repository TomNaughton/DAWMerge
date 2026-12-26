# Acoustic verification

Invariant 3: **no audio claim without audio evidence.** `dawmerge` never drives a DAW and never
claims that a merge "sounds right" without audio that backs it. This document states exactly what
can and cannot be verified.

## Evidence levels

| Source | How it is produced | Trusted? | Can auto-resolve (opt-in)? |
|---|---|---|---|
| **Stems** | bounced by the user/DAW and registered with `dawmerge audio add-stem` for a project revision, track and time window | yes | yes (`audio.autoResolveAudioEquivalent`) |
| **CLAP render** | offline render of a plugin state through an allowlisted CLAP plugin (`audio.pluginRender`) | yes (config-gated) | yes |
| **Preview render** | in-house deterministic mix of the linear audio-clip subset (`audio.mode = "stems+preview"`) | no — approximate | never |

`audio.mode` defaults to `stems`; preview rendering is opt-in.

## Verdicts

| Verdict | Meaning |
|---|---|
| `Verified` | every scope had trusted evidence and no failure or warning findings |
| `VerifiedWithWarnings` | evidence exists but is incomplete/approximate, or a `Failed` finding was explicitly accepted |
| `Failed` | merged audio contradicts the chosen side, a dropout/clipping was introduced, or a collateral change occurred; becomes a blocking `AcousticVerification` conflict |
| `PendingNoAudio` | no usable audio evidence exists for the scopes (the honest "not verified" state) |

A `Failed` verdict adds a conflict with options `accept-merged` (keep merged bytes, downgrade to
`VerifiedWithWarnings`), `ours` and `theirs`.

## Stems

`dawmerge audio add-stem --project <path> --track <name|key> --scope <track|bus|master|region>
--file <wav> [--revision <sha256|HEAD|merged>] [--state <id>] [--renderer <name>] [--start <s>]
[--duration <s>] [--allow-mismatch]`

- WAV/RF64 only (PCM or IEEE float); sample rate and channel count must match existing stems for
  the project unless `--allow-mismatch` is passed (then a warning is recorded).
- Stored in the content-addressed stem store `<repo>/.dawmerge/audio/`: `manifest.json` index plus
  `blobs/<sha256>.wav` payloads. The manifest may be committed; blobs are git-ignored.
- `dawmerge audio list-stems`, `audio render-plan` (markdown render plan with conflict regions and
  copy-ready commands) and `audio gc [--dry-run]` (unreferenced blobs and missing blobs).
- Revisions: the project file hash (default), `HEAD` via Git, or `merged` from a merge state's
  `FinalMergedHash`/`PartialMergedHash`.

## In-house DSP (`src/ConflictResolutionEngine.Audio/Analysis`)

- WAV/RF64 reader/writer with PCM 8/16/24/32-bit and IEEE float, mono/multi-channel.
- FFT (`Fft`) and spectrum analyzer (`SpectrumAnalyzer`).
- Signal alignment (`SignalAligner`) for identical-layout stems; null test (`NullTest`) with the
  configured `audio.nullTestThresholdDb` (default -60 dB).
- BS.1770 loudness (`LoudnessMeter`) and true peak (`TruePeakMeter`).
- Dropout and clipping detectors (`DropoutDetector`, `ClippingDetector`).
- `AcousticDeltaAnalyzer` + `DeltaClassifier` compare two renders and classify the difference
  (`Identical`, inaudible, audible, phase inversion, dropout, clipping, …).

## Preview renderer (approximate)

`PreviewRenderer` mixes the **linear audio-clip subset** of the lifted timeline: 1:1 48 kHz WAV
clips placed at their absolute start times with the track/clip gain. It does **not** model plugin
processing, fades, warps/time-stretching, resampling, sends or the master bus. Previews are always
marked untrusted; `PreviewInvariantChecker` flags unsupported timelines and approximate output.
`ToneSynth` produces deterministic reference tones used by tests and by the `hear` verb.
## Verification flow (`Engine.VerificationService`)

1. **Scope builder** (`VerificationScopeBuilder`) creates one scope per conflict and per audible
   auto-resolution — track(s) plus a padded time window (`audio.scopePaddingSeconds`, capped by
   `audio.maxScopes`). Missing timeline data yields `ScopeUnresolved`/`ScopeLimit` findings.
2. **Side resolution**: for each scope and each side (base, ours, theirs, merged) audio is resolved
   in order: stem → preview render (only in `stems+preview`) → CLAP render (when enabled) →
   missing. Missing or stale stems produce `stems-missing` / `stems-stale` warnings.
3. **Delta analysis**: base/ours/theirs are compared per scope; findings (`conflict-inaudible`,
   `conflict-audible`, `one-sided-audible`, `phase-inversion`, `dropout-detected`,
   `clipping-introduced`, …) carry severity `Info`, `Warning` or `Failure`.
4. **Acoustic equivalence** (`AudioEquivalencePolicy`, opt-in): trusted sources only; both sides
   inaudible against base → `ours` (`audio.equivalent`); one side inaudible → audible side
   (`audio.inaudible-other-side`); ours vs theirs bit-identical → `ours` (`audio.identical-render`).
   The decision records origin `AcousticEquivalence` and the scope ids as `evidenceRefs`.
5. **Merged checks**: the merged stem (`--revision merged`) is compared against the chosen side
   (`merged-differs-from-chosen-side`); a dropout or clipping newly present in the merged render
   fails; changes outside every verified window are reported as `collateral-change`.
6. **CLAP render probe** (`audio.pluginRender`, requires allowlisted probe): renders each side's
   plugin state for `audio.pluginRenderSeconds` with a deterministic stimulus
   (`TestStimulus`/`ClapRenderStimulus`) in the isolated worker.
7. **Snippets and report**: up to `audio.maxSnippets` WAV snippets are written under
   `<stateDir>/<id>/snippets`; `report.html` embeds up to `report.maxEmbeddedSnippets` as data URIs
   with the exact CSP described in [SECURITY.md](SECURITY.md).

Entry points: `dawmerge verify [--state <id>|--latest|--path <rel>] [--strict] [--report]`,
`driver.runVerification = true` in the Git driver, and `dawmerge report [--open]`.
`dawmerge hear` plays a snippet through the OS default handler (one of the few allowlisted process
launches).

## What cannot be verified in v1

- DAW-rendered audio unless the user bounces stems; the tool never drives a DAW.
- Plugin processing in preview renders (only CLAP render probes cover plugin state).
- Warped/stretched audio, resampling, mixed stem sample rates, sub-sample lag alignment: v1 requires
  identical stem layouts and 1:1 48 kHz preview clips.
- Media other than WAV/RF64 (FLAC/AIFF/MP3) cannot be included in stems or previews.
- Server-side acoustic verification inside Perforce: the `change-content` trigger checks parse and
  invariants only; stem storage for a depot is a roadmap item ([ROADMAP.md](ROADMAP.md)).
