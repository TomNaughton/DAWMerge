# Step 13 — Audio foundation: WAV/RF64, DSP, loudness, spectra, classification

**Depends on:** [02](02-native-lossless-layer.md) · **Unlocks:** 14, 15 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Every signal-level primitive the verification pillar needs, with no external audio library: WAV/RF64 IO, FFT, alignment, null test, ITU-R BS.1770-4 loudness, true peak, band spectra, dropout/clipping detectors, and the classifier that turns measurements into an evidence-backed verdict.

## Deliverables

- [ ] `WavReader`, `WavWriter`, `Rf64Writer`, `AudioBuffer`, `WavFormat`, `WavInfo`
- [ ] `Fft`, `SignalAligner`, `NullTest`
- [ ] `LoudnessMeter`, `TruePeakMeter`, `SpectrumAnalyzer`, `DropoutDetector`, `ClippingDetector`
- [ ] `DeltaClassifier`, `AcousticDeltaAnalyzer`, `DeltaThresholds`
- [ ] Synthetic-signal tests for every primitive

## Files

```text
src/ConflictResolutionEngine.Audio/Wav/WavSampleFormat.cs WavFormat.cs WavInfo.cs WavReader.cs WavWriter.cs
   Rf64Writer.cs AudioBuffer.cs
src/ConflictResolutionEngine.Audio/Analysis/Fft.cs SignalAligner.cs NullTest.cs LoudnessMeter.cs TruePeakMeter.cs
   SpectrumAnalyzer.cs DropoutDetector.cs ClippingDetector.cs DeltaClassifier.cs AcousticDeltaAnalyzer.cs DeltaThresholds.cs
tests/ConflictResolutionEngine.Tests/Fixtures/WavFixtureBuilder.cs TestSignals.cs
tests/ConflictResolutionEngine.Tests/Audio/WavReaderWriterTests.cs FftTests.cs SignalAlignerTests.cs NullTestTests.cs
   LoudnessMeterTests.cs TruePeakMeterTests.cs SpectrumAnalyzerTests.cs DropoutClippingTests.cs
   DeltaClassifierTests.cs AcousticDeltaAnalyzerTests.cs
```

## Design

### WAV and buffers

- `WavReader.ReadInfo(Stream)`: scans RIFF chunks; supports `RIFF/WAVE` and `RF64/WAVE` with `ds64` (`dataSize64`, `sampleCount64`; a `data` size of `0xFFFFFFFF` uses the 64-bit value). `fmt ` accepts PCM (1), IEEE float (3) and `WAVE_FORMAT_EXTENSIBLE` (`0xFFFE`, sub-format 1/3). `ReadAll` / `ReadRegion(stream, startFrame, frameCount)` decode to float interleaved: Pcm16 `/32768f`, Pcm24 sign-extended 3 bytes `/8388608f`, Pcm32 `/2147483648f`, Float32 as-is, Float64 → float. Unknown chunks skipped; missing `data` → `FormatException`.
- `AudioBuffer(int SampleRate, int Channels, float[] Interleaved, long FrameCount, WavFormat? SourceFormat, ContentHash? SourcePcmHash)`: `DurationSeconds`, `Slice`, `MonoDownmix`, `Channel`, `PeakDbfs`, `RmsDbfs`; `SourcePcmHash` = SHA-256 over `format + raw PCM bytes` for bit-identity shortcuts (only set when read whole and unmodified).
- `WavWriter.Write(Stream, AudioBuffer, WavSampleFormat)`: canonical 44-byte header; PCM 16/24/32, float 32/64; 24-bit rounding half-away-from-zero with clamp; no dither by default (`Dither` option exists for snippets). `Rf64Writer` writes `RF64` + `ds64` for data > 4 GiB.

### FFT and alignment

- `Fft`: in-place iterative radix-2 Cooley–Tukey (float), bit reversal, `NextPowerOfTwo`, `RealCrossCorrelation(a, b) → float[]` (zero-pad to ≥ 2N), twiddle cache per size.
- `SignalAligner.FindLag(reference, candidate, maxLagFrames)`: mono downmix; coarse lag by box-decimating ×16 and FFT cross-correlation; refine ±32 samples at full rate with normalized correlation; evaluate both polarities. Returns `AlignmentEstimate(LagFrames, Correlation, PolarityInverted)`. Integer-sample lag only (documented).

### Null test

- `NullTest.Analyze(reference, candidate, NullTestOptions{MaxLagFrames = 1 s, GainMatch = true, PolarityMatch = true})`:
  - sample-rate or channel mismatch → `IsIncomparable = true` result (v1 requires identical layout);
  - bit-identical shortcut: same `SourceFormat` + same `SourcePcmHash` → `IsBitIdentical = true`, `ResidualRmsDbfs = −∞`;
  - align + polarity, optional least-squares gain `g = Σ(ref·cand) / Σ(cand²)` → `GainDb`; residual `ref − g·cand` → `ResidualRmsDbfs`, `ResidualPeakDbfs`, `SnrDb`, `Correlation`; exact zero residual reported as `double.NegativeInfinity`.

### Loudness (`LoudnessMeter.Measure(AudioBuffer) → LoudnessResult`)

- ITU-R BS.1770-4 K-weighting: stage 1 high-shelf (+4 dB near 1681 Hz, Q 0.707), stage 2 high-pass (38 Hz, Q 0.5). At 48 kHz use the coefficient sets from the standard; for other rates re-derive by bilinear transform from the analog prototypes (formulas in code comments); tests pin 48 kHz coefficients and check 44.1 kHz against the transform.
- Channel weights: L/R/C = 1.0, Ls/Rs = 1.41 for standard layouts; unknown layouts → 1.0 + warning.
- 400 ms blocks at 75 % overlap (100 ms hop); block loudness `−0.691 + 10·log10(Σ G_i z_i)`; absolute gate −70 LUFS, relative gate −10 LU; integrated loudness from gated blocks; short-term max (3 s), momentary max (400 ms); `GatedToSilence` when nothing passes the gate.
- Test anchors: mono 997 Hz sine at −20 dBFS RMS ≈ −20.7 LUFS (±0.2); stereo at equal per-channel RMS → +3.0 LU higher (±0.1); ±0.1 LU agreement between 48 kHz and a 44.1 kHz resample of the same sine; a 100 Hz sine at the same RMS reads lower than 1 kHz (K-weighting HPF).

### True peak (`TruePeakMeter.Measure(AudioBuffer)`)

- 4× oversampling with the BS.1770 Annex 2 low-pass FIR (zero-stuffing + filtering); max |x| over interpolated samples → `dBTP`. Anchor: an `fs/4` sine at amplitude 1.0 sampled at 45° (samples 0.7071) → true peak ≈ +3.01 dBTP above sample peak (±0.3 dB).

### Spectra (`SpectrumAnalyzer.Analyze(reference, candidate, SpectrumOptions)`)

- STFT on the mono downmix: Hann window, frame 4096 (or the largest power of two ≤ length), hop frame/4; average power per band: Sub 20–60, Bass 60–250, LowMid 250–500, Mid 500–2000, HighMid 2000–6000, Presence 6000–12000, Air 12000–20000 Hz; band energies in dB, per-frame centroid, `MaxBinDeltaDb`, `CentroidShiftHz`. Bands above Nyquist are inactive/omitted.

### Dropouts and clipping

- `DropoutDetector.Find`: 10 ms RMS frames; merged windows ≥ 50 ms where reference RMS ≥ −45 dBFS and candidate RMS ≤ reference − 40 dB.
- `ClippingDetector.Count`: runs of ≥ 3 consecutive samples with |x| ≥ 0.99997; introduced = candidate runs not overlapping a reference run; removed = the reverse.

### Classification (`DeltaClassifier.Classify`)

Ordered rules (first match wins), thresholds from `DeltaThresholds` (defaults mirror `AudioConfig`):

1. `IsBitIdentical` → `BitIdentical`.
2. `IsIncomparable` → `Incomparable`.
3. Polarity inverted → `Major` (`phase-inverted`).
4. Dropout detected or clipping introduced → `Major` (`dropout` / `clipping-introduced`).
5. `|ΔLUFS| > 3.0` → `Major`; `|ΔLUFS| > 1.0` or any active band delta > 1.5 dB → `Audible`.
6. Residual RMS ≤ −60 dBFS **and** `|ΔLUFS| ≤ 0.1` **and** all active band deltas ≤ 0.1 dB → `InaudiblyDifferent`.
7. Anything else → `Audible` (or `Subtle` when only `|ΔLUFS| ≤ 1.0` and band deltas ≤ 1.5 dB — decided by rule 5 before this fallback).

`AcousticDeltaAnalyzer.Analyze(reference, candidate, options)` runs null test → loudness of both → spectrum → dropouts → clipping → classifier and returns `DeltaAnalysis` with `Reasons` (machine-readable strings + display text).

## Tests (`tests/ConflictResolutionEngine.Tests/Audio/`)

- `WavReaderWriterTests` — round-trip for all five formats; header parsing incl. extensible and RF64 `ds64`; `ReadRegion`; missing `data` throws; `SourcePcmHash` set only for whole unmodified reads; writer 24-bit rounding/clamping.
- `FftTests` — against naive DFT; round-trip; cross-correlation of known shifts.
- `SignalAlignerTests` — recovers known lags (0, ±1, ±137, ±48000), polarity and correlation; decimation path consistent with brute force on short buffers.
- `NullTestTests` — identical buffer → `IsBitIdentical`; gain-only change → `GainDb` and residual below −80 dBFS; delayed copy → aligned residual; inverted copy → `Major`; channel mismatch → `Incomparable`.
- `LoudnessMeterTests` / `TruePeakMeterTests` — anchors above; gating (quiet intro excluded); silence.
- `SpectrumAnalyzerTests` — inserted low-pass yields HighMid/Presence/Air drops and Mid near zero; tone shift moves centroid.
- `DropoutClippingTests` — crafted dropout windows; clipping runs counted, overlapping runs not "introduced".
- `DeltaClassifierTests` — one case per rule and boundary (0.1 LU, 1.0 LU, 3.0 LU, 1.5 dB, −60 dBFS, dropout, inversion).
- `AcousticDeltaAnalyzerTests` — end-to-end reason lists and classification for generated `TestSignals` (sine, noise, chirp, delayed/gained/inverted/low-passed copies).

## Gate

`dotnet build` / `dotnet test`; `Audio` has no package references and no `System.Diagnostics.Process`.

## Done when

- [ ] Every primitive has deterministic tests on synthetic signals; no test depends on file-system audio fixtures
- [ ] Thresholds exist only in `DeltaThresholds` and are fed from `AudioConfig` by callers
- [ ] `AcousticDeltaAnalyzer` never throws on mismatched lengths (shorter side is zero-padded only when explicitly allowed; otherwise `Incomparable`)

