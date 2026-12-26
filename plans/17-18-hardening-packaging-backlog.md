# Steps 17+18 — Hardening, packaging, documentation and post-v1 backlog

**Depends on:** [16](16-perforce.md) · **Unlocks:** release · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Step 17 closes the gap between "the features work" and "a team can rely on it": diagnostics, config bootstrapping, state housekeeping, error taxonomy, security review, single-file publish and complete documentation. Step 18 records the post-v1 roadmap so deferred adapters and extensions are specified rather than forgotten.

## Deliverables (step 17)

- [ ] `DoctorService` + `dawmerge doctor`
- [ ] `dawmerge config init` + `docs/config.schema.json`
- [ ] `dawmerge state list|show|prune` (state + stored-input housekeeping)
- [ ] Error taxonomy (`DawmergeErrorCodes`, `DawmergeException`) and logging rules
- [ ] Security review executed and recorded in `docs/SECURITY.md`
- [ ] Publish profile, CI workflow, version stamping
- [ ] README and all docs finalised (SPEC, ARCHITECTURE, FORMATS, PLUGIN_STATE, ACOUSTIC_VERIFICATION, VCS_INTEGRATION, SECURITY, ROADMAP)
- [ ] Final gate run including perf tests and the optional native tests

## Files

```text
src/ConflictResolutionEngine.Engine/DoctorService.cs DoctorReport.cs
src/ConflictResolutionEngine.Core/Config/DawmergeErrorCodes.cs
src/ConflictResolutionEngine.Cli/Commands/DoctorCommand.cs ConfigCommand.cs StateCommands.cs
docs/SPEC.md docs/ARCHITECTURE.md docs/FORMATS.md docs/PLUGIN_STATE.md docs/ACOUSTIC_VERIFICATION.md
docs/VCS_INTEGRATION.md docs/SECURITY.md docs/ROADMAP.md docs/config.schema.json
docs/adr/0003-coverage-invariant-native-digest.md 0004-no-vst3-sdk-clap-first.md
docs/adr/0005-verification-levels.md 0006-git-driver-partial-merge-contract.md
.github/workflows/ci.yml            (windows-latest + ubuntu-latest: build, test, guards; runtime stays network-free)
README.md                           (replaces the step 0 placeholder)
```

## Design (step 17)

### Doctor (`DoctorService.Run(repoRoot, config) → DoctorReport(Checks[])`)

Each check: `Name`, `Status { Ok, Warn, Fail }`, `Detail`.

- runtime — .NET version, OS, tool version;
- git — `git --version`, `rev-parse --is-inside-work-tree`, `.gitattributes` block present, `merge.dawmerge.driver` points at the current executable (warn otherwise);
- p4 — `p4 -V` when configured/present (informational, never a failure);
- adapters — registry list; state directory writable; `.dawmerge/` ignore rules present in `.gitignore` (warn if missing);
- config — loaded, warnings, probe mode, audio mode;
- stems — manifest parses, orphan entries (missing blobs), unreferenced blobs;
- plugins — CLAP roots exist, allowlist entries resolve to files under allowed roots;
- states — count, total input size, oldest state.

`dawmerge doctor [--repo <dir>] [--json] [--strict]`: exit 0 when no `Fail` (and no `Warn` with `--strict`), otherwise 1.

### Config init and schema

- `dawmerge config init [--force]` writes `.dawmerge/config.json` with defaults and `"$schema": "../docs/config.schema.json"`; never overwrites without `--force`.
- `docs/config.schema.json` documents every property, default and enum. `ConfigLoader` validation stays hand-written; a test asserts a one-to-one correspondence between `DawmergeConfig` properties and schema properties.

### Error taxonomy and logging

- `DawmergeErrorCodes`: `usage`, `config`, `not-a-repository`, `unsupported-format`, `corrupt-project`, `state-not-found`, `state-incomplete`, `self-check-failed`, `probe-denied`, `probe-timeout`, `probe-crashed`, `p4-unavailable`, `p4-failed`, `git-unavailable`, `io`, `internal`.
- `DawmergeException(Code, Message, ExitCode)`; `CliHost` maps exceptions to the JSON error envelope and exit code; drivers catch everything and never print stack traces unless `--verbose`.
- `IProgressSink` (`TextProgressSink` → stderr, `NullProgressSink`); messages never include project contents, state blob bytes or environment dumps.

### State housekeeping

- `dawmerge state list [--repo <dir>] [--json]`, `state show <id>`, `state prune [--older-than 30d] [--applied-only] [--dry-run]` — removes matching state directories (including stored inputs) and prints freed bytes.
- Docs state plainly: stored inputs are copies of the project files, live under `.git/dawmerge/state` (git) or `.dawmerge/state` (p4), are never committed, and are removed by `state prune`.

### Security review checklist (results recorded in `docs/SECURITY.md`)

- **ZIP**: entry count/size caps, traversal names rejected, decompression-ratio guard in `ZipProjectDocument`.
- **State payloads**: hex/base64/zlib/gzip output caps (`PluginProbeConfig.MaxStateBytes`), sniffer depth cap, VST3 offsets validated.
- **Media**: `PathSafety` on every resolved path (preview media, stems, DAWproject zip entries, `zip:` resolver, external-state references).
- **Plugins**: allowlist; allowed-root re-check in the worker; repo/`.git` paths rejected; minimal environment; working dir = temp workspace; timeout + process-tree kill; worker writes only inside its workspace.
- **Report**: CSP meta, no scripts, escaped JSON block, zero external URLs (grep test).
- **Files**: atomic writes; temp files removed on failure; state inherits user-profile permissions; no project bytes in logs.
- **Processes**: launching only from allowlisted files, argument lists (no shell strings) except the documented `.cmd` shim handling in `PerforceClient`.
- **Supply chain**: only `xunit.v3`; `dotnet list package --vulnerable` run once and noted; `THIRD_PARTY_NOTICES.md` lists CLAP (MIT) and xunit.

### Packaging, CI, docs

- Publish: `dotnet publish src/ConflictResolutionEngine.Cli -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishReadyToRun=true -o artifacts/win-x64` → `dawmerge.exe`; optional `linux-x64` and framework-dependent builds; version from `Directory.Build.props` (`InformationalVersion`).
- `.github/workflows/ci.yml`: matrix `windows-latest`, `ubuntu-latest`: setup-dotnet `10.0.x` → `dotnet restore --locked-mode` → build → test (native CLAP plugin skipped automatically unless its binary exists; an optional Linux job builds it with cmake + gcc) → guard tests always.
- Docs: `README.md` quick start (install driver → merge → resolve → hear → verify → commit; the Perforce equivalent), command reference derived from the `OptionSpec` tables, limitations copied from the master plan's non-goals; `FORMATS.md` lists lifted fields and noise lists per adapter; `ACOUSTIC_VERIFICATION.md` states exactly what can and cannot be verified; `VCS_INTEGRATION.md` includes the recorded `P4MERGE` spike result.

## Step 18 — Backlog (post-v1 roadmap)

Recorded in `docs/ROADMAP.md`. Entry criteria for every item: a public format/spec reference, no forbidden licence, synthetic fixtures, and the shared conformance suite passing before the adapter is enabled by default.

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

## Release checklist (end of step 17)

- [ ] Full gate green on Windows and Linux CI; perf tests within ceilings
- [ ] `pwsh tests/native/ClapTestPlugin/build.ps1` + native CLAP tests run once on a machine with MSVC and recorded
- [ ] Manual smoke: the Git and Perforce workflows from `docs/VCS_INTEGRATION.md` executed verbatim on synthetic projects
- [ ] `dawmerge doctor --strict` clean in a fresh repo after `git install` + `config init`
- [ ] Security checklist ticked in `docs/SECURITY.md`; `THIRD_PARTY_NOTICES.md` complete
- [ ] `artifacts/win-x64/dawmerge.exe --version` and `--help` run on a machine without .NET installed (self-contained)
- [ ] Master plan `Progress` checklist all ticked; `docs/ROADMAP.md` published

## Gate

`dotnet build` / `dotnet test` plus `dotnet run --project src/ConflictResolutionEngine.Cli -- doctor --json` on a bootstrapped temp repo (expect `ok: true`, exit 0).

