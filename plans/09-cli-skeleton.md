# Step 9 — CLI skeleton and output contracts

**Depends on:** [08](08-patchers-and-self-check.md) · **Unlocks:** 10, 14, 15, 16 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Turn the library-level orchestrator into the real `dawmerge` executable: argument parsing, verb dispatch, exit codes, text/JSON output contracts, and the first user-facing verbs (`merge`, `diff`, `textconv`). Later steps register more verbs without touching the host.

## Deliverables

- [ ] `ArgReader`, `CliHost`, `ExitCodes`, `TextOutput`, `JsonOutput`, `ConsoleTable`
- [ ] `merge`, `diff`, `textconv` verbs plus `--version` / `--help`
- [ ] `CliContractTests` and `CliHarness`

## Files

```text
src/ConflictResolutionEngine.Cli/Program.cs CliHost.cs ArgReader.cs ExitCodes.cs CliUsageException.cs
   Output/TextOutput.cs Output/JsonOutput.cs Output/ConsoleTable.cs
   Commands/MergeCommand.cs DiffCommand.cs TextConvCommand.cs
   ConflictResolutionEngine.Cli.csproj  (AssemblyName=dawmerge, RootNamespace=ConflictResolutionEngine.Cli)
tests/ConflictResolutionEngine.Tests/Cli/CliContractTests.cs CliHarness.cs
```

## Design

### Host and grammar

- `Program.Main(args)` builds `CliHost(stdout, stderr, stdin)` and returns `CliHost.RunAsync(args, ct)`'s exit code. Tests call `CliHost.RunAsync` in-process with captured writers; two smoke tests spawn the built executable.
- `ArgReader`: first non-option token is the verb; options `--name value`, `--name=value`, boolean flags, repeated options, `--` terminator; unknown option or missing value → `CliUsageException` (exit 2). `--help` on a verb prints usage and exits 0. Commands declare their options declaratively (`OptionSpec(Name, TakesValue, Required, Repeatable, Help)`), so help text and validation share one table.
- Global options: `--json`, `--repo <dir>` (default cwd), `--state-dir <dir>`, `--quiet`, `--verbose`, `--no-color`, `--version`.
- `ExitCodes`: `Success = 0`, `ConflictsOrFailed = 1`, `UsageError = 2`, `UnsupportedOrCorrupt = 3`.
- Stdout carries only the result (human text or one JSON document); progress, warnings and diagnostics go to stderr. With `--json` there is always exactly one JSON object, including errors: `{ "schemaVersion": 1, "ok": false, "exitCode": 3, "error": { "code": "unsupported-format", "message": "…" }, "warnings": [] }`.

### Verbs in this step

- `dawmerge merge --base <f> --ours <f> --theirs <f> --out <f> [--name <rel>] [--decisions <json>] [--json] [--no-state] [--allow-plugin-probe] [--repo <dir>]` — runs `MergeOrchestrator.Run`; state in `<repo>/.dawmerge/state` unless `--no-state`; prints status, auto-resolution count, conflicts table, state id. Exit 0 clean/auto-resolved, 1 conflicts, 3 unsupported/corrupt, 2 usage.
- `dawmerge diff <left> <right> [--json] [--summary] [--params]` — decodes and lifts both; formats must match, otherwise `diff-format-mismatch` (exit 2). Human output groups by entity with `+`/`-`/`~`/`>` markers; `--json` emits `SemanticDiff`.
- `dawmerge textconv <path>` — prints `SemanticTextProjection.Format(graph)`; Git passes a temp file path. Unsupported or corrupt input prints `dawmerge: unsupported format (<name>)` and exits 0 so `git diff` keeps working.
- `--version` prints `dawmerge <InformationalVersion> (ConflictResolutionEngine)`.

### Output helpers

- `TextOutput`: `WriteKeyValues`, `WriteTable(headers, rows)`, `WriteConflicts(conflicts)`; ANSI colour only when stdout is a console and `--no-color` is absent.
- `JsonOutput`: `Serialize<T>(T value)` via `DawmergeJsonContext`; `WriteEnvelope(data, exitCode, warnings)`; deterministic property order so tests can snapshot whole documents.

## Tests

- `CliContractTests.cs` — per verb: help exits 0 and lists every option; missing required option exits 2; unknown option exits 2; `--json` prints exactly one JSON object with `schemaVersion/ok/exitCode/…` on success and error; `merge` returns 0/1/3 for clean/conflicted/unsupported fixture inputs; `diff` text and JSON are consistent; `textconv` output equals `SemanticTextProjection` and returns 0 on unsupported input.
- `CliHarness.cs` — temp fixture files, captured writers, JSON parsing helpers, a `RunExe` helper for the two process-level smoke tests.

## Gate

`dotnet build` / `dotnet test`; `dotnet run --project src/ConflictResolutionEngine.Cli -- --help` and `--version` work from a clean build.

## Done when

- [ ] Exit codes, JSON envelope and stream discipline are covered by tests
- [ ] Later verbs only add a `CommandSpec` + handler and one line in the dispatch table
- [ ] Guard test allowlist unchanged in this step
