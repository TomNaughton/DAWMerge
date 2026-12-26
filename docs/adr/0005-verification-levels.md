# ADR 0005 — Verification levels and the four verdicts

- Status: Accepted
- Date: 2026-12-26
- Related: [implementation_plan.md](../../implementation_plan.md), [plans/15-verification-orchestration.md](../../plans/15-verification-orchestration.md)

## Context

The project never drives a DAW, never decodes media beyond WAV/RF64, and cannot render a real
project the way a DAW would. Any claim that a merge "sounds the same" must therefore state exactly
which audio evidence backs it. Invariant 3: **no audio claim without audio evidence.**

Audio evidence comes in three levels of trust:

1. **Stems** — WAV files rendered by a DAW or another tool and registered with
   `dawmerge audio add-stem` for a specific project revision, track and time window. Trusted.
2. **CLAP render probe** — a CLAP plugin state rendered offline through the allowlisted plugin in a
   child process (`audio.pluginRender`). Trusted for plugin-state evidence when the probe is
   enabled and the plugin is allowlisted.
3. **Preview render** — an in-house deterministic mix of the linear audio-clip subset of the
   timeline (`audio.mode = "stems+preview"`). Approximate: it ignores plugin processing, fades,
   warping and anything outside 1:1 WAV clips. Never trusted for auto-resolution.

## Decision

### Verdicts

Every verification run produces exactly one verdict on the merge state:

| Verdict | Meaning |
|---|---|
| `Verified` | Every scope had trusted evidence and no failure or warning findings. |
| `VerifiedWithWarnings` | Evidence exists but is incomplete/approximate, or a failure was explicitly accepted (`accept-merged`). |
| `Failed` | Merged audio contradicts the chosen side, a dropout/clipping was introduced, or a collateral change was detected. Becomes a blocking `AcousticVerification` conflict. |
| `PendingNoAudio` | No usable audio evidence exists for the scopes (the honest "not verified" state). |

### Levels and rules

- Scopes are built from conflicts and auto-resolutions (track + padded time window). Stems are
  trusted; preview renders fill gaps only in `stems+preview` mode and are marked untrusted.
- A conflict is auto-resolved by acoustics only when `audio.autoResolveAudioEquivalent` is enabled,
  every side resolves to a **trusted** source, and the conflict is acoustic-sensitive (never
  structural). Rule ids: `audio.equivalent`, `audio.inaudible-other-side`, `audio.identical-render`;
  the scope ids are recorded as `evidenceRefs`.
- Analysis uses the in-house DSP: FFT, spectrum analysis, signal alignment, null test, BS.1770
  loudness, true peak, dropout/clipping detection and a delta classifier.
- Post-bounce: the merged stem (`--revision merged`) is compared against the chosen side; the
  whole session is checked for changes outside the verified windows (`collateral-change`).
- The CLAP render probe can render each side's plugin state for a short stimulus; it requires the
  probe to be allowlisted and `audio.pluginRender` to be enabled.
- A `Failed` verdict adds a conflict with options `accept-merged`, `ours`, `theirs`. Accepting keeps
  the merged bytes and downgrades to `VerifiedWithWarnings`.

### What cannot be verified in v1

- DAW-rendered audio (no DAW is driven; the user bounces stems).
- Plugin processing in preview renders (only CLAP render probes cover plugin state).
- Audio outside the linear 1:1 48 kHz clip subset: warping, time-stretching, resampling, mixed stem
  sample rates, sub-sample lag.
- Non-WAV/RF64 media (FLAC/AIFF/MP3) cannot be decoded into stems.

## Consequences

- A merge without stems is reported `PendingNoAudio`, never `Verified`.
- Preview-mode evidence never auto-resolves a conflict; it only adds warnings/observations.
- Verdicts, findings, scopes and snippets are persisted on the merge state and in the offline HTML
  report (`report.html`), so reviewers can see the exact evidence behind a verdict.
