# Step 16 — Perforce: resolve flow and submit trigger

**Depends on:** [10](10-git-integration.md), [15](15-verification-orchestration.md) · **Unlocks:** 17+18 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Bring the same merge, state and verification machinery to Perforce Helix Core without a server-side driver: `dawmerge p4 resolve` merges files scheduled for resolve and marks them resolved with `p4 resolve -ay`, `resolve --apply --p4-accept` completes the loop, and an optional `change-content` trigger rejects submits that fail parse, invariant or verification checks.

## Deliverables

- [ ] `PerforceClient`, `P4ResolveParser`, `P4ResolveService`, `P4TriggerService`
- [ ] CLI: `p4 resolve`, `p4 status`, `p4 trigger change-content <change>`
- [ ] `resolve --apply --p4-accept`
- [ ] `FakeP4Shim` + tests; Perforce section in `docs/VCS_INTEGRATION.md`

## Files

```text
src/ConflictResolutionEngine.Vcs/Perforce/PerforceClient.cs P4ResolveParser.cs P4ResolveService.cs
   P4TriggerService.cs P4OutputModels.cs P4ResolveRequest.cs P4ResolveReport.cs
src/ConflictResolutionEngine.Engine/ResolverService.cs            (--p4-accept branch)
src/ConflictResolutionEngine.Cli/Commands/P4Commands.cs
tests/ConflictResolutionEngine.Tests/Fixtures/FakeP4Shim.cs
tests/ConflictResolutionEngine.Tests/Vcs/P4ResolveTests.cs P4TriggerTests.cs P4ResolveParserTests.cs
```

## Design

### `PerforceClient`

- `P4Executable` from config or `p4` on PATH; on Windows a configured `.cmd`/`.bat` is launched through `cmd.exe /c`; arguments are always passed as an argument list, never a shell string.
- `RunAsync(args, timeout, ct) → P4Result(ExitCode, StdOut, StdErr)`; `-ztag` output parsed into key/value records.
- `PrintAsync(depotSpec) → byte[]` (`p4 print -q <spec>`; `-q` drops the header line).
- `ResolvePreviewAsync(clientFile) → P4ResolvePreview` (`p4 -ztag resolve -n <file>`; parse the `vs` target `//depot/path#rev` and the op).
- `GetBaseAsync(clientFile, preview) → (byte[] Bytes, string DepotRev)`: `p4 resolve -o <file>` → base change → `p4 files <depotFile>@=<change>` → `#N` → `print -q <depotFile>#N`; fallback `p4 have <file>` → `#have` (simple conflicts).
- `GetTheirsAsync(preview)`: `print -q <theirsDepotPath>#<theirsRevision>`; fallback `p4 print -q <depotFile>#head`.
- `ResolveAcceptYoursAsync(clientFile)` (`p4 resolve -ay <file>`), `DescribeAsync(change)` (`p4 -ztag describe -s <change>` → files/actions), `OpenedAsync`, `WhereAsync`, `ClientRootAsync`.
- Connection settings (`P4PORT`, `P4USER`, …) come from the user's environment unchanged. Tests point `P4Executable` at `FakeP4Shim`.

### `P4ResolveParser`

- Parses `p4 resolve -n` / `-ztag resolve -n` output (e.g. `//depot/song.als#3 - vs //depot/song.als#2`) → `P4ResolvePreview(ClientFile, DepotFile, TheirsDepotPath, TheirsRevision, Op)`. Tolerant: unparsable → `null`, and the service falls back to `have` + `head`. Pinned by fixture-output tests.

### `P4ResolveService.ResolveAsync(P4ResolveRequest(FilePatterns, Config, DryRun, Actor)) → P4ResolveReport`

1. Target files: explicit arguments, else every client path parsed from `p4 resolve -n` (no arguments); map each to its client root via `p4 where`.
2. Per file:
   - resolve adapter from workspace bytes + name; none → `Unsupported` entry (left to the user), continue;
   - read `yours` (workspace), `theirs` (`GetTheirsAsync`), `base` (`GetBaseAsync`); any fetch failure → `Error` entry with the p4 stderr, continue;
   - run `MergeOrchestrator.Run(Mode = Driver, StateDirectory = <clientRoot>/.dawmerge/state, Vcs = "p4", VcsFile = <depotPath>, …)`;
   - `Clean` / `AutoResolved` → write merged bytes to the workspace file atomically, then `p4 resolve -ay <file>`; entry `Merged` (state id, merged hash, verification verdict);
   - `Conflicted` → write partial merged bytes to the workspace file (valid project, ours for unresolved), keep Perforce unresolved, save state; entry `Conflicted` (state id, conflict count) with `Next: dawmerge resolve --state <id> …` then `… --apply --p4-accept`;
   - `Unsupported` / `Corrupt` / `SelfCheckFailed` → leave the workspace file untouched, save error state, entry `Failed`.
3. `--dry-run`: merge in memory, print the plan, never call `-ay`, never write state or files.
4. Exit 0 only when every file is `Merged`; 1 when any `Conflicted`/`Unsupported`/`Failed`; 2 for usage errors or missing `p4`.
5. Output: text table and `--json` (`P4ResolveReport`: file, depot path, outcome, state id, conflicts, verdict, message).

### `resolve --apply --p4-accept`

- When `MergeState.Vcs == "p4"`: after writing final bytes to the workspace path, call `PerforceClient.ResolveAcceptYoursAsync(<client file>)` (unless `config.Perforce.AcceptYoursAfterApply == false`) and print `Next: p4 submit`. `--p4-accept` on a non-P4 state → usage error (exit 2).

### `P4TriggerService.RunChangeContentAsync(change, options)`

- Trigger entry: `dawmerge p4 trigger change-content <change>`.
- Flow: `p4 -ztag describe -s <change>` → files (depot path, action); filter to registered adapter extensions (`--include <glob>` repeatable); per file: `p4 print -q <depotFile>@=<change>` → decode + lift → integrity checks (parse success, unique ids, parent symmetry, no dangling `ReferenceFieldValue`, state blob caps). Previous head is printed only for a summary count (absent for new files).
- Optional acoustic gate (`--stems <dir>`): skipped by default on servers; reserved for future server-side stem mirrors.
- Output: `DAWMERGE: <depotPath>: OK` or `DAWMERGE: <depotPath>: FAILED: <code> <message>`; exit 1 on any failure (Perforce rejects the submit); unexpected exception → exit 1 with `DAWMERGE: internal error: <message>`.

### `P4MERGE` spike (time-boxed, before coding any env hook)

- Confirm the documented `P4MERGE` contract (`p4 help environment` on a machine with P4 installed plus current Perforce docs): argument order passed to the tool and which resolve modes use it. If documented and usable, add `dawmerge p4-merge <base> <yours> <theirs> <result>` as a thin wrapper over the same orchestrator behind `config.Perforce.UseMergeTool`. If not, omit the hook; `dawmerge p4 resolve` remains the supported path. Record the finding in `docs/VCS_INTEGRATION.md`.

### `FakeP4Shim`

- Creates a temp directory with `p4.cmd` (Windows: `@echo off` + `pwsh -NoProfile -File fake-p4.ps1 %*`) or `p4` (POSIX shell script), `fake-p4.ps1`/`fake-p4.sh`, and `scenario.json` mapping argv patterns to canned stdout/stderr/exit codes and files to "print" bytes; every call is appended to `invocations.log`.
- `PerforceClient` accepts the shim through `PerforceConfig.P4Executable` (`.cmd`/`.bat` launched via `cmd.exe /c`). Tests assert the exact p4 commands (e.g. `resolve -ay` called once for a clean file, not called for a conflicted file or a `--dry-run`).

## Tests

- `P4ResolveParserTests.cs` — simple conflict, integration, already-resolved, empty output shapes.
- `P4ResolveTests.cs` — clean merge writes workspace + logs `-ay` + exit 0; conflict writes partial, no `-ay`, state exists, exit 1; `--dry-run` changes nothing; unsupported file reported; base falls back to `have`; theirs falls back to `#head`; `resolve --apply --p4-accept` writes final + `-ay`; missing `p4` → exit 2.
- `P4TriggerTests.cs` — valid file → OK; truncated project → FAILED (code); duplicate-id fixture → FAILED; non-project files ignored; exit codes asserted.

## Gate / Done when

- [ ] All P4 tests run without a Perforce installation (fake shim) using only synthetic fixtures
- [ ] `dawmerge p4 resolve`, `resolve --apply --p4-accept` and the trigger have copy-paste examples in `docs/VCS_INTEGRATION.md` (P4 section), including the `p4 triggers` line
- [ ] No code opens a network socket; Perforce is reached only through the `p4` CLI subprocess

