# Security review

Scope: the `dawmerge` CLI and its libraries (`src/**`) as shipped in v1. The tool is local-first:
zero network code, no telemetry, no auto-update, no DAW automation. This review was executed before
the v1 release and every item below is ticked with the mechanism that backs it.

## Threat model

`dawmerge` ingests untrusted project files, plugin-state blobs, ZIP containers and configuration
from a repository, and (opt-in) loads allowlisted CLAP plugins. Attackers may control:

- project files / ZIP entries / plugin-state payloads committed by a collaborator;
- `.dawmerge/config.json` and `.gitattributes` in a repository;
- the local machine's Git/Perforce environment (the user already trusts it);
- plugin binaries under OS plugin roots (only loaded when explicitly allowlisted and enabled).

## Checklist

### ZIP containers (`src/ConflictResolutionEngine.Native/Text/ZipProjectDocument.cs`)

- [x] Entry count cap (`DefaultMaxEntries = 10_000`).
- [x] Per-entry and total uncompressed size caps (`DefaultMaxEntryUncompressed = 512 MiB`,
      `DefaultMaxTotalUncompressed = 2 GiB`) enforced both from declared length and while reading
      (streaming overwrite guard).
- [x] Decompression-ratio guard (`DefaultMaxCompressionRatio = 250` above 64 KiB uncompressed)
      rejects zip bombs before full expansion.
- [x] Traversal names rejected: rooted names, drive letters, `.`/`..` segments, empty segments and
      duplicate entry names throw `FormatException` (`NormalizeEntryName`).
- [x] Deterministic re-encode (`DeterministicZipWriter`) preserves untouched entries.

### State payloads (`src/ConflictResolutionEngine.PluginState/**`, `src/ConflictResolutionEngine.Native/Encoding/**`)

- [x] Hex/base64/zlib/gzip decoding is bounded by configuration: `PluginProbeConfig.MaxStateBytes`
      (default 64 MiB) and per-layer caps in the sniffer; every codec has explicit size limits.
- [x] Envelope sniffer depth cap (`EnvelopeSniffer.MaxDepth = 8`) leaves deeper compressed layers
      unopened and records a warning instead of looping.
- [x] VST3 `.vstpreset` offsets and sizes validated against the blob size, chunk count capped
      (`Vst3PresetContainer.MaxChunks`), malformed input returns a parse error, never allocates
      attacker-chosen lengths.
- [x] No guessing inside opaque bytes: unrecognised payloads stay opaque and become explicit
      conflicts with hashes and sizes.

### Media and filesystem paths

- [x] `PathSafety.EnsureUnder` is used for every resolved media/stem/preview/DAWproject entry path:
      rejects `..` segments and reparse points (symlinks/junctions) that escape the root.
- [x] DAWproject ZIP entry names are validated by `ZipProjectDocument` before any lookup; the
      `zip:` media resolver resolves only inside the archive.
- [x] External-state references in DAWproject are resolved under the repository/project root via
      `PathSafety` (never arbitrary absolute paths from the file).
- [x] All writes go through `AtomicFile` (temp file + flush + rename); temp files are removed on
      failure.
- [x] Generated audio outside `TestResults/` is never committed (`.gitignore`); stored merge inputs
      live under `.git/dawmerge/state` (Git) or `.dawmerge/state` (Perforce), inherit user-profile
      permissions, are never committed, and are removed by `dawmerge state prune`.

### Plugins are code (invariant 7)

- [x] Probe off by default (`PluginProbeMode.Off`).
- [x] Allowlist required (`allowedPlugins` matches plugin id or binary path) and the probe refuses
      any identity that is not allowlisted (`ClapProbePolicy`).
- [x] OS plugin directories only; repository paths and any path inside a Git work tree are rejected
      (`ClapPluginCatalog.TryResolveAllowedPath`, `ClapProbePolicy.IsInsideGitWorkTree`); symlinks
      that escape their root are rejected.
- [x] The allowlisted root is re-checked in the probe worker process.
- [x] The worker is always a separate, killable child process with a timeout
      (`ProcessClapProbeClient` / `ClapProbeSession`), minimal environment, working directory inside
      a temporary workspace, and writes only inside its workspace.
- [x] `DAWMERGE_PLUGIN_PROBE=1` only flips the mode; it never widens the allowlist.
- [x] The probe protocol is JSON files with size caps; no network, no shell.
### HTML report (`src/ConflictResolutionEngine.Audio/Report/HtmlReportWriter.cs`)

- [x] `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; media-src data:">`.
- [x] No executable scripts; the model is embedded as a non-executable
      `<script id="dawmerge-report" type="application/json">` block with `</` escaped.
- [x] Audio snippets are `data:audio/wav;base64,…` URIs (or relative links after the embed budget);
      no external URLs (covered by `Audio/SnippetAndReportTests` and `Guards/ZeroNetworkGuardTests`).
- [x] All dynamic text is HTML-escaped.

### Processes

- [x] Every `System.Diagnostics.Process` launch is confined to the allowlisted files
      (`Vcs/Git/GitProcess.cs`, `Vcs/Perforce/PerforceClient.cs`,
      `PluginState/Clap/ClapProbeSession.cs`, `PluginState/Clap/ProcessClapProbeClient.cs`,
      `Engine/PluginRenderProbe.cs`, `Cli/Commands/HearCommand.cs`, `Cli/Commands/ReportCommand.cs`),
      enforced by `Guards/NoForbiddenBinariesTests`.
- [x] Arguments are passed as argument lists, never shell strings; the single documented exception
      is launching a `.cmd`/`.bat` `p4` wrapper through `cmd.exe /c` in `PerforceClient`.
- [x] Git and Perforce subprocesses have timeouts and kill the process tree on timeout; plugin
      probes kill the child process tree on timeout.
- [x] Child processes do not receive secrets; connection settings for `p4` come from the user's
      environment unchanged.

### Logging and diagnostics

- [x] Error taxonomy `DawmergeErrorCodes` (`usage`, `config`, `not-a-repository`,
      `unsupported-format`, `corrupt-project`, `state-not-found`, `state-incomplete`,
      `self-check-failed`, `probe-denied`, `probe-timeout`, `probe-crashed`, `p4-unavailable`,
      `p4-failed`, `git-unavailable`, `io`, `internal`) with `DawmergeException` carrying exit code.
- [x] `CliHost` maps exceptions to the JSON error envelope and exit code; stack traces are printed
      only with `--verbose`, drivers never print them.
- [x] `IProgressSink` writes to stderr only (`TextProgressSink`) and is silent unless `--verbose`;
      messages never contain project contents, state blob bytes or environment dumps.
- [x] `dawmerge doctor` reports paths and counts, never file contents.

### Supply chain

- [x] No runtime NuGet packages; the only package is test-only `xunit.v3` 4.0.4 (Apache-2.0)
      (`Guards/PermissiveDependencyGuardTests`).
- [x] No third-party DLL references; no forbidden binaries/SDKs (`Guards/NoForbiddenBinariesTests`).
- [x] `dotnet list tests/ConflictResolutionEngine.Tests/ConflictResolutionEngine.Tests.csproj package --vulnerable`
      run on 2026-12-26: *"has no vulnerable packages given the current sources"*.
- [x] `THIRD_PARTY_NOTICES.md` lists xunit.v3 (test-only) and the vendored MIT CLAP headers.
- [x] Lock files (`packages.lock.json`) committed; CI restores with `--locked-mode`.

## Residual risks and notes

- CLAP plugins are arbitrary native code by definition; running one is always explicit opt-in via
  `pluginProbe.mode = "allowlist"` plus an allowlist entry plus `audio.pluginRender` /
  `driver.allowPluginProbe`. The probe's process isolation limits, but does not eliminate, the blast
  radius of a malicious plugin (run it with the privileges you are willing to grant a DAW plugin).
- The HTML report is opened from the user's file system; the CSP and no-script rule keep it inert
  even if a project field contains hostile markup.
- `--repo` paths and `--state-dir` are user-controlled local paths; `dawmerge` writes only inside
  the repository, the resolved state directory, and system temp workspaces it creates.
- No network code exists in `src/**` today; `Guards/ZeroNetworkGuardTests` fails the build if
  network API tokens or `#if NETWORK` blocks appear.
