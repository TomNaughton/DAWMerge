# Specification

`dawmerge` is a local-first, headless .NET 10 CLI that semantically three-way-merges native DAW
project files, introspects plugin state without binary reverse engineering, verifies merges
acoustically, and runs inside Git and Perforce workflows.

## Invariants

1. **No silent loss.** Every base→side difference is explained by lifted fields, plugin-state
   evidence, or an explicit decision. A noise-stripped `NativeDigest` per entity catches un-lifted
   native changes; entities with opaque changes merge only by wholesale side choice.
2. **No guessing inside opaque bytes.** Only documented containers, documented compression
   (zlib/gzip/zip), self-describing payloads (JSON/XML text) and values a plugin reports through
   CLAP are interpreted. Everything else is an opaque conflict with hashes, sizes and audio
   evidence.
3. **No audio claim without audio evidence.** Verification verdicts are `Verified`,
   `VerifiedWithWarnings`, `Failed`, `PendingNoAudio`.
4. **Local-first.** Zero network code in `src/**` (enforced by the zero-network guard test). The
   HTML report is one file with a `Content-Security-Policy` meta tag and data-URI audio.
5. **Permissive licences only.** MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause, ISC. No runtime NuGet
   packages; test-only `xunit.v3`; vendored CLAP headers (MIT) only. No VST3 SDK, JUCE, FFmpeg,
   NAudio, System.CommandLine.
6. **Deterministic + atomic.** Same inputs and tool version produce byte-identical output. No-op
   merges return the untouched side verbatim (no re-encode churn). All writes go through
   `AtomicFile`.
7. **Plugins are code.** Probe off by default, allowlisted, OS plugin directories only (never repo
   paths), always in a killable child process with a timeout.

## Supported inputs

| Format id | Extensions | Container | Mode |
|---|---|---|---|
| `ableton.als` | `.als` | gzip XML | semantic three-way merge |
| `reaper.rpp` | `.rpp` | plain-text chunk format | semantic three-way merge |
| `dawproject` | `.dawproject` | ZIP with `project.xml`, `metadata.xml`, media/state files | semantic three-way merge |
| opaque | `.ptx`, `.cpr`, `.logicx`, `.song`, `.flp`, `.aup3` and extra configured globs | binary | conflict-only: one-sided change auto-resolves verbatim; two-sided change conflicts |

An adapter is resolved by sniffing the input bytes plus the file name (`AdapterRegistry`).

## Merge semantics

- **Fast paths**: identical base/ours/theirs or a one-sided change return the untouched side
  verbatim (no re-encode). `TakeTheirs` writes theirs verbatim.
- **Entity graph**: adapters lift entities (session, tracks, devices, clips, notes, scenes,
  locators, …) with fields and opaque plugin-state blobs. Entities are matched by stable ids or
  content fingerprints; adds, removes, moves, reorders, field changes and sequence changes are
  computed against base.
- **Conflict kinds**: `FieldValue`, `DeleteModify`, `AddAdd`, `Reorder`, `MoveMove`, `ParentChange`,
  `ReferenceIntegrity`, `OpaqueChange`, `PluginOpaqueState`, `PluginResidualState`,
  `PluginNonParametric`, `UnsupportedEntity`, `AcousticVerification`.
- **Policies**: `mergePolicy.rules` map entity/field path globs to a `MergeStrategy`
  (`threeWay`, `preferOurs`, `preferTheirs`, `preferLarger`, `preferSmaller`, `ignore`, `reject`).
  Default `threeWay` takes non-conflicting changes from both sides and conflicts when both sides
  changed the same field differently.
- **Conflicts never choose a value themselves**: unresolved conflicts emit ours (or the partial
  merge) and are recorded. Decisions (`ours`, `theirs`, `base`, …) are appended as `DecisionRecord`s;
  the latest decision per conflict wins and repeated choices are idempotent.
- **Self-check**: after patching, the merged bytes are re-decoded and lifted; the merged graph must
  match the merge result and reference integrity must hold, otherwise the run fails with
  `self-check-failed` and the original side is preserved.
- **One code path**: `Engine.MergeOrchestrator.Run` is used by `dawmerge merge`, the Git merge
  driver, `dawmerge p4 resolve` and `dawmerge resolve --apply`.
## CLI contract

- Verbs: `merge`, `diff`, `textconv`, `merge-driver`, `git`, `p4`, `resolve`, `plugin`, `audio`,
  `hear`, `report`, `verify`, `doctor`, `config`, `state` (plus hidden `plugin-probe`).
- Global options: `--json`, `--repo <dir>`, `--state-dir <dir>`, `--quiet`, `--verbose`,
  `--no-color`, `--version`, `--help`/`-h`.
- Stdout carries only the result; warnings, progress and diagnostics go to stderr. With `--json`
  there is exactly one JSON object per invocation, including errors:
  `{ "schemaVersion": 1, "ok": false, "exitCode": 3, "error": { "code": "unsupported-format", "message": "…" }, "warnings": [] }`
  with `schemaVersion`, `ok`, `exitCode`, payload, `error`, `warnings` in that fixed order.
- Exit codes: `0` success, `1` conflicts/verification failure/self-check failure/doctor fail,
  `2` usage or config error, `3` unsupported or corrupt project input.
- Error codes: `usage`, `config`, `not-a-repository`, `unsupported-format`, `corrupt-project`,
  `state-not-found`, `state-incomplete`, `self-check-failed`, `probe-denied`, `probe-timeout`,
  `probe-crashed`, `p4-unavailable`, `p4-failed`, `git-unavailable`, `io`, `internal`.
- Stack traces only with `--verbose`; drivers never print them.

## Configuration

`<repoRoot>/.dawmerge/config.json` (schema: [config.schema.json](config.schema.json), template:
`dawmerge config init`). Precedence: defaults → repository config → environment
(`DAWMERGE_CONFIG`, `DAWMERGE_STATE_DIR`, `DAWMERGE_PLUGIN_PROBE=1`) → CLI flags. Unknown properties
produce warnings; wrong types or values fail with error code `config`.

## State

Merge state lives in `<gitDir>/dawmerge/state` inside Git, otherwise `<repoRoot>/.dawmerge/state`
(or an explicit `--state-dir` / `DAWMERGE_STATE_DIR`). Layout:
`<stateDir>/<stateId>/state.json`, `inputs/{base,ours,theirs}.bin`, optional `report.html`,
`snippets/`. Stored inputs are copies of the project files, are never committed, and are removed by
`dawmerge state prune`. Timestamps live only in state/reports, never in project output bytes.

## v1 scope

- Native semantic three-way merge for `ableton.als`, `reaper.rpp`, `dawproject`.
- Plugin-state introspection: documented envelopes/containers/codecs + CLAP probe; explicit
  opaque/residual conflicts otherwise.
- Acoustic verification: in-house WAV/RF64 + DSP, stems, preview renderer, CLAP render probe,
  snippets, offline HTML report.
- Git (driver, textconv, installer, resolve flow) and Perforce (`p4 resolve`, `-ay`,
  `change-content` trigger).
- Opaque-format conflict-only mode for `.ptx`, `.cpr`, `.logicx`, `.song`, `.flp`, `.aup3` and the
  DAWproject mirror bridge.
- Hardening: `doctor`, `config init`, state housekeeping, error taxonomy, security review, publish,
  CI and documentation.

## Non-goals

- No native parsing of Pro Tools, Cubase, Logic, Studio One, FL Studio, Audacity projects in v1.
- No VST3 parameter probing (SDK licence); VST3 is handled only via the documented `.vstpreset`
  container and text codecs; an external helper hook is reserved.
- No GUI application; the only UI is the static HTML report opened in the user's browser.
- No automatic DAW rendering, no audio decoding beyond WAV/RF64, no cloud sync, no telemetry, no
  auto-update.
