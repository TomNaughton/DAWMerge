# Step 0 — Repo bootstrap and guardrails

**Depends on:** nothing · **Unlocks:** every later step · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Turn the empty folder into a green .NET 10 solution that already enforces the project's non-negotiables (zero network, permissive dependencies, no forbidden binaries, synthetic tests only) before any feature code exists.

## Deliverables

- [ ] Git repo initialised on `main` with root build files, solution, 8 source projects, 1 test project
- [ ] `AGENTS.md`, `README.md`, `THIRD_PARTY_NOTICES.md`, ADRs 0001 and 0002
- [ ] Guard tests green
- [ ] This plan (`implementation_plan.md` + `plans/*.md`) committed

## Files to create

| Path | Purpose |
|---|---|
| `global.json` | SDK `10.0.100`, `rollForward: latestFeature`, `"test": { "runner": "Microsoft.Testing.Platform" }` |
| `Directory.Build.props` | `net10.0`, `Nullable enable`, `ImplicitUsings enable`, `LangVersion latest`, `TreatWarningsAsErrors true`, `Deterministic true`, `ContinuousIntegrationBuild` when `CI=true`, `AnalysisLevel latest-recommended`, `RestorePackagesWithLockFile true`, `Version 0.1.0` |
| `Directory.Packages.props` | Central Package Management; only `PackageVersion Include="xunit.v3" Version="4.0.4"` |
| `ConflictResolutionEngine.slnx` | `/src/` folder with the 8 projects, `/tests/` folder with the test project (XML solution format, same as CodeAlias) |
| `.gitignore` | `bin/ obj/ artifacts/ TestResults/ .vs/ .idea/ *.user *.suo`, `.dawmerge/audio/blobs/`, `.dawmerge/state/`, `.dawmerge-state/`, `tests/native/**/build/` |
| `.editorconfig` | UTF-8, 4 spaces C#, file-scoped namespaces, accessibility modifiers required, sorted usings, final newline |
| `AGENTS.md` | The seven invariants, gates, branch/commit protocol, licence allowlist, synthetic fixtures only, doc map |
| `README.md` | One-paragraph placeholder pointing at `implementation_plan.md` |
| `THIRD_PARTY_NOTICES.md` | Placeholder (CLAP entry added in step 12) |
| `docs/adr/0001-dotnet10-cli-zero-runtime-deps.md` | Why .NET 10 CLI, no runtime NuGet packages |
| `docs/adr/0002-lossless-text-splice-patching.md` | Why lossless native text + span splices instead of re-serialising from a DOM |

## Projects and references

Create each with `dotnet new classlib -n <Name>` (CLI: `dotnet new console`), strip the template class, add to `ConflictResolutionEngine.slnx`:

| Project (`src/…`) | References | Notes |
|---|---|---|
| `ConflictResolutionEngine.Core` | — | Pure model/diff/merge/conflicts/config/state/abstractions; no I/O packages |
| `ConflictResolutionEngine.Native` | Core | Lossless XML/chunk/ZIP docs, gzip/zlib/hex/base64 codecs, `AtomicFile`, `TempWorkspace` |
| `ConflictResolutionEngine.PluginState` | Core, Native | Envelopes, VST3 `.vstpreset` container, JSON/XML codecs, CLAP probe, state differ/merger |
| `ConflictResolutionEngine.Formats` | Core, Native | `ableton.als`, `reaper.rpp`, `dawproject` adapters + registry |
| `ConflictResolutionEngine.Audio` | Core, Native | WAV/RF64, DSP, stems, preview renderer, tone synth, snippets, HTML report |
| `ConflictResolutionEngine.Engine` | Core, Native, Formats, PluginState, Audio | Orchestration, resolver, verification, stems/report services, doctor |
| `ConflictResolutionEngine.Vcs` | Core, Engine | Git driver/installer/textconv, Perforce client/resolve/trigger |
| `ConflictResolutionEngine.Cli` | all `src` projects | `AssemblyName dawmerge`, `RootNamespace ConflictResolutionEngine.Cli`, `OutputType Exe`; `InternalsVisibleTo` tests not needed (commands are public) |

`tests/ConflictResolutionEngine.Tests`: `OutputType Exe`, `PackageReference xunit.v3`, `FrameworkReference` not needed, `ProjectReference` to all 8 projects, `Using Include="Xunit"`, `NoWarn $(NoWarn);CA1707`.

## Guard tests (write now, never weaken)

- `Guards/ZeroNetworkGuardTests.cs` — scans every `src/**/*.cs` and `*.csproj` for `System.Net`, `HttpClient`, `HttpMessageHandler`, `WebRequest`, `WebClient`, `Socket`, `TcpClient`, `UdpClient`, `Dns.`, `SmtpClient`, `System.Net.WebSockets`. Assert zero hits. Also assert `src/**` never contains `#if` guarded network code (`NETWORK`).
- `Guards/PermissiveDependencyGuardTests.cs` — parses all `*.csproj`; asserts the only `PackageReference` is `xunit.v3` in the test project; asserts no `Reference Include` to third-party DLLs; asserts `Directory.Packages.props` contains only `xunit.v3`.
- `Guards/NoForbiddenBinariesTests.cs` — asserts no `ffmpeg`, `ffprobe`, `vst3sdk`, `JUCE` strings in `src/**`; asserts every use of `System.Diagnostics.Process` in `src/**` lives in an allowlisted file (`Vcs/Git/GitProcess.cs`, `Vcs/Perforce/PerforceClient.cs`, `PluginState/Clap/ClapProbeSession.cs`, `Engine/PluginRenderProbe.cs`, `Cli/Commands/HearCommand.cs`, `Cli/Commands/ReportCommand.cs`) — allowlist entries are added by the step that creates the file.
- `Guards/AdrAndDocsTests.cs` — asserts `AGENTS.md` mentions each invariant keyword and every `plans/*.md` referenced from `implementation_plan.md` exists.

## Commit protocol (also written into `AGENTS.md`)

- Bootstrap commit directly on `main`: `chore: bootstrap solution, build props and guard tests`.
- Every later step: branch `feat/step-NN-<short-name>` from `main`, Conventional Commits per unit (`feat(core): …`, `test(audio): …`, `docs: …`), merge back to `main` only after the step gate passes.
- Never commit `bin/`, `obj/`, `.dawmerge/state/`, plugin binaries, or generated WAVs outside `TestResults`.

## Gate

```powershell
dotnet build ConflictResolutionEngine.slnx -c Release
dotnet test  --solution ConflictResolutionEngine.slnx -c Release --no-build
```

## Done when

- [ ] Both commands pass on a clean clone (only `xunit.v3` restored)
- [ ] `git log --oneline` shows the bootstrap commit on `main`
- [ ] All four guard tests exist and fail if a forbidden string is temporarily added (verified once by hand)
