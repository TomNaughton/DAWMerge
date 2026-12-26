# AGENTS.md — dawmerge (`DAWMerge`)

`dawmerge` is a local-first, headless .NET 10 CLI that semantically three-way-merges native DAW project files (Ableton `.als`, REAPER `.rpp`, DAWproject `.dawproject`), introspects plugin state without binary reverse engineering, verifies merges acoustically, and runs inside Git and Perforce workflows. The master index is [implementation_plan.md](implementation_plan.md).

## The seven invariants (non-negotiable)

1. **No silent loss.** Every base→side difference is explained by lifted fields, plugin-state evidence, or an explicit decision. A noise-stripped `NativeDigest` per entity catches un-lifted native changes; entities with opaque changes merge only by wholesale side choice.
2. **No guessing inside opaque bytes.** Only documented containers, documented compression (zlib/gzip/zip), self-describing payloads (JSON/XML text) and values a plugin reports through CLAP are interpreted. Everything else is an opaque conflict with hashes, sizes and audio evidence.
3. **No audio claim without audio evidence.** Verification verdicts are `Verified`, `VerifiedWithWarnings`, `Failed`, `PendingNoAudio`.
4. **Local-first.** Zero network code in `src/**` (enforced by the zero-network guard test). The HTML report is one file with `Content-Security-Policy default-src 'none'` and data-URI audio.
5. **Permissive licences only.** Allowed: MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause, ISC. No runtime NuGet packages; test-only `xunit.v3`; vendored CLAP headers (MIT) only. No VST3 SDK, JUCE, FFmpeg, NAudio, System.CommandLine.
6. **Deterministic + atomic.** Same inputs and tool version produce byte-identical output. No-op merges return the untouched side verbatim (no re-encode churn). All writes go through `AtomicFile`.
7. **Plugins are code.** Probe off by default, allowlisted, OS plugin directories only (never repo paths), always in a killable child process with a timeout.

## Stack and conventions

- .NET 10 (`net10.0`), solution `DAWMerge.slnx`, Central Package Management (`Directory.Packages.props`), `Nullable=enable`, `ImplicitUsings=enable`, `LangVersion=latest`, `TreatWarningsAsErrors=true`, `Deterministic=true`, `AnalysisLevel=latest-recommended`, `RestorePackagesWithLockFile=true` (commit `packages.lock.json`), `global.json` pins SDK `10.0.100` (`rollForward: latestFeature`) and the `Microsoft.Testing.Platform` test runner.
- `sealed` by default, records for immutable DTOs, file-scoped namespaces, required accessibility modifiers, sorted usings (System first), final newline, UTF-8.
- Pass `CancellationToken` through async APIs.
- Layering (no upward references): `Core` (no deps) ← `Native` ← `Formats`, `PluginState`, `Audio`; `Engine` sits on Core/Native/Formats/PluginState/Audio; `Vcs` on Core/Engine; `Cli` on everything. `Core` never references `Native`, formats, plugin state, audio, `System.IO.Compression` or `System.Xml`.
- One merge code path: `Engine.MergeOrchestrator.Run` is used by `dawmerge merge`, the Git merge driver, `dawmerge p4 resolve`, and `dawmerge resolve --apply`.

## Guard tests (never weaken)

- `Guards/ZeroNetworkGuardTests.cs` — no network API tokens in `src/**` (`*.cs`, `*.csproj`), no `#if NETWORK` conditional code.
- `Guards/PermissiveDependencyGuardTests.cs` — the only `PackageReference` is `xunit.v3` in the test project, no third-party `Reference Include` to DLLs, `Directory.Packages.props` contains only `xunit.v3`.
- `Guards/NoForbiddenBinariesTests.cs` — no `ffmpeg`, `ffprobe`, `vst3sdk`, `JUCE` in `src/**`; every `System.Diagnostics.Process` use lives in an allowlisted file (`Vcs/Git/GitProcess.cs`, `Vcs/Perforce/PerforceClient.cs`, `PluginState/Clap/ClapProbeSession.cs`, `Engine/PluginRenderProbe.cs`, `Cli/Commands/HearCommand.cs`, `Cli/Commands/ReportCommand.cs`).
- `Guards/AdrAndDocsTests.cs` — `AGENTS.md` states every invariant and protocol; every plan file referenced from `implementation_plan.md` exists.
- `Guards/LicenceGuardTests.cs` — the root `LICENSE` is Apache-2.0 and carries no copyleft or source-available marker; `NOTICE`, `CONTRIBUTING.md` (DCO sign-off), `.github/FUNDING.yml` and `docs/adr/0007-project-licence-apache-2-0.md` exist and the README links them.

Note: this file names forbidden dependencies in documentation only; the guard test scans `src/**`, which must never mention them.

## Licence allowlist

Permitted: MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause, ISC. Forbidden: GPL, LGPL, AGPL, SSPL, and any runtime NuGet package. Test-only dependency: `xunit.v3` 4.0.4 (Apache-2.0). Vendored source: CLAP headers (MIT), added in step 12 and recorded in `THIRD_PARTY_NOTICES.md`.

The project itself is licensed **Apache-2.0** (`LICENSE`, `NOTICE`): open source, no CLA, contributions accepted under Apache-2.0 section 5 with DCO 1.1 sign-off (`git commit -s`, enforced by the `dco` CI job) — see ADR 0007 and `CONTRIBUTING.md`. Commercial value is paid integration/support work and sponsorship, never a licence key or a closed merge path. Every commit on a branch that will be offered upstream must carry `Signed-off-by:`.

## Synthetic fixtures only

Never commit real client DAW projects, real audio, or third-party plugin binaries. All fixtures must be synthetic and generated by tests (synthetic `.als`, `.rpp`, `.dawproject`, synthetic WAVs, fake `p4` shim). Generated audio outside `TestResults/` must not be committed.

## Verification gate (run before every commit)

```powershell
dotnet build DAWMerge.slnx -c Release
dotnet test --solution DAWMerge.slnx -c Release --no-build
```

Optional, only when changing the native test plugin: `pwsh tests/native/ClapTestPlugin/build.ps1` (skipped on machines without CMake/MSVC).

## Branch and commit protocol

- Bootstrap (step 0) is committed directly on `main`: `chore: bootstrap solution, build props and guard tests`.
- Every later step: branch `feat/step-NN-<short-name>` from `main`, use Conventional Commits per unit (`feat(core): …`, `test(audio): …`, `docs: …`, `fix(...): …`), and merge back to `main` only after the step gate passes.
- Never commit `bin/`, `obj/`, `.dawmerge/state/`, plugin binaries, or generated WAVs outside `TestResults`.

## Doc map

- [implementation_plan.md](implementation_plan.md) — master index, invariants, step order, global gates.
- [plans/](plans/) — one execution plan per step (`00-bootstrap.md` … `17-18-hardening-packaging-backlog.md`); execute in order.
- [docs/adr/0001-dotnet10-cli-zero-runtime-deps.md](docs/adr/0001-dotnet10-cli-zero-runtime-deps.md) — .NET 10 CLI with zero runtime NuGet dependencies.
- [docs/adr/0002-lossless-text-splice-patching.md](docs/adr/0002-lossless-text-splice-patching.md) — lossless native text with span splices.
- [docs/adr/0007-project-licence-apache-2-0.md](docs/adr/0007-project-licence-apache-2-0.md) — Apache-2.0 project licence, no CLA, DCO sign-off, support/sponsorship funding.
- [LICENSE](LICENSE) / [NOTICE](NOTICE) — Apache License 2.0 and project attribution.
- [CONTRIBUTING.md](CONTRIBUTING.md) — ground rules, verification gate, DCO sign-off, security reporting.
- [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) — third-party licences.
