# ADR 0001 — .NET 10 CLI with zero runtime NuGet dependencies

- Status: Accepted
- Date: 2026-12-26
- Related: [implementation_plan.md](../../implementation_plan.md), [plans/00-bootstrap.md](../../plans/00-bootstrap.md)

## Context

`dawmerge` is a local-first, headless CLI that merges native DAW project files, runs inside Git merge drivers and Perforce triggers, and must be deterministic, offline, and easy to audit. The build machine already has the .NET 10 SDK, and the .NET base class library covers everything the tool needs: `System.IO.Compression` (gzip, zlib, zip), `System.Xml`, `System.Text.Json`, `System.Security.Cryptography`, `System.Text.RegularExpressions`, and `NativeLibrary` for the CLAP C ABI.

Adding runtime NuGet packages would widen the supply-chain and licence surface (the project allows permissive licences only), risk network restore requirements, and make byte-for-byte reproducibility harder. Several tempting packages are explicitly ruled out: System.CommandLine (pre-release churn), NAudio (audio is a small WAV/RF64 + in-house DSP subset), FFmpeg (native binary, licence risk).

## Decision

- Target `net10.0` with the SDK pinned in `global.json` (`10.0.100`, `rollForward: latestFeature`) and `Microsoft.Testing.Platform` as the test runner.
- Ship a single console assembly named `dawmerge`, layered into eight projects: `Core`, `Native`, `PluginState`, `Formats`, `Audio`, `Engine`, `Vcs`, `Cli`.
- Use Central Package Management (`Directory.Packages.props`) with exactly one package: test-only `xunit.v3` 4.0.4.
- Enable `TreatWarningsAsErrors`, `Deterministic`, `Nullable`, and `RestorePackagesWithLockFile` in `Directory.Build.props`, so lock files are committed and CI can restore with `--locked-mode`.
- Enforce the policy mechanically: `ZeroNetworkGuardTests` and `PermissiveDependencyGuardTests` fail the build if network APIs or extra NuGet/assembly references appear in `src/**`.

## Consequences

- We write and own small, testable implementations of argument parsing, WAV/RF64 reading, FFT/DSP, loudness metering, and HTML rendering instead of pulling libraries.
- Zero runtime restore surface: build output contains only first-party assemblies and the .NET runtime.
- Security and licence review is limited to the .NET runtime, the test framework, and the vendored MIT CLAP headers.
- Framework upgrades are deliberate SDK changes rather than transitive NuGet version bumps.
