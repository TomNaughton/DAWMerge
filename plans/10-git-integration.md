# Step 10 — Git integration: merge driver, installer, textconv, resolve flow

**Depends on:** [09](09-cli-skeleton.md) · **Unlocks:** 15, 16 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Make `dawmerge` a real Git merge driver and textconv, with persistent conflict state under the git directory and a complete headless review → hear → choose → apply loop.

## Deliverables

- [ ] `GitProcess`, `GitDriverCommand`, `GitInstaller` + `GitAttributesBlock`, `GitTextConvCommand`, `ResolverService`
- [ ] CLI verbs: `merge-driver`, `git install|uninstall|status`, `resolve`
- [ ] Git-dir state location; `MergeState.Vcs = "git"`, `VcsFile` = repo-relative path
- [ ] End-to-end tests in temporary Git repositories

## Files

```text
src/ConflictResolutionEngine.Vcs/Git/GitProcess.cs GitDriverArgs.cs GitDriverCommand.cs GitInstaller.cs
   GitInstallOptions.cs GitInstallReport.cs GitAttributesBlock.cs GitTextConvCommand.cs
src/ConflictResolutionEngine.Engine/ResolverService.cs ResolveModels.cs
src/ConflictResolutionEngine.Core/State/StateLocationResolver.cs   (add git-dir resolution)
src/ConflictResolutionEngine.Cli/Commands/MergeDriverCommand.cs GitCommands.cs ResolveCommand.cs
tests/ConflictResolutionEngine.Tests/Fixtures/TempGitRepo.cs
tests/ConflictResolutionEngine.Tests/Vcs/GitDriverTests.cs GitInstallerTests.cs GitEndToEndTests.cs ResolveFlowTests.cs
```

## Design

### State location

- `StateLocationResolver.Resolve(repoRoot, explicitDir)`: explicit dir → else `GitProcess.TryGetAbsoluteGitDir(repoRoot)` → `<gitDir>/dawmerge/state` → else `<repoRoot>/.dawmerge/state`.
- Layout: `<stateDir>/<stateId>/state.json`, `inputs/{base,ours,theirs}.bin`, `report.html`, `snippets/`.
- Git merges write `Vcs = "git"`, `VcsFile = %P`. Use `git rev-parse --absolute-git-dir` (worktree/submodule safe) with `WorkingDirectory = repoRoot`.

### Merge driver invocation

- Installer configures: `merge.dawmerge.driver = "\"<dawmerge>\" merge-driver --repo \"<repoRoot>\" %O %A %B %L %P"`, `merge.dawmerge.name = "dawmerge semantic three-way merge"`, `diff.dawmerge.textconv = "\"<dawmerge>\" textconv"`.
- `GitDriverArgs`: base (%O), ours (%A — the worktree file we write), theirs (%B), marker size (%L, ignored), repo-relative path (%P).
- Driver algorithm:
  1. Parse args; load config for the repo root.
  2. Read the three inputs.
  3. `FastPathDecider`: `Identical` / `TakeOurs` → exit 0 without touching `%A`; `TakeTheirs` → `AtomicFile.WriteAllBytes(%A, theirs)`; exit 0.
  4. Adapter lookup on ours bytes + `%P`. None → opaque handling: both sides changed (fast path did not fire) → keep `%A`, save error state (`ErrorCode = "unsupported-format"`), print `dawmerge: <path>: binary format not supported; use 'git checkout --ours|--theirs -- <path>' or commit a DAWproject mirror`, exit 1.
  5. `MergeOrchestrator.Run` in `Driver` mode: state dir from git dir; probe only if `config.Driver.AllowPluginProbe`; verification only if `config.Driver.RunVerification`.
  6. `SelfCheckFailed` / `Corrupt` → leave `%A` untouched, save error state, stderr with the error code, exit 1.
  7. `Conflicted` → write **partial merged bytes** (non-conflicting changes applied, unresolved entities = ours) to `%A` atomically; save state + inputs; write report if configured; print `dawmerge: <path>: N conflict(s). State <id>. Next: dawmerge resolve --state <id> --list`; exit 1.
  8. `Clean` / `AutoResolved` → write merged bytes atomically to `%A`; save state (`Applied = true`, `FinalMergedHash`); one-line stderr summary; exit 0.
- The driver never runs `git add`. Git marks the path unmerged on exit 1 regardless of `%A` content; the partial file stays a valid project the user can open immediately.

### Installer (`GitInstaller`)

- `Install(GitInstallOptions(RepoRoot?, Global, DawmergeExecutablePath, OpaqueGlobs)) → GitInstallReport(AttributesPath, BlockAdded, ConfigKeysSet, Warnings)`.
- `.gitattributes` managed block (idempotent):

  ```text
  # >>> dawmerge >>>
  *.als merge=dawmerge diff=dawmerge
  *.rpp merge=dawmerge diff=dawmerge
  *.dawproject merge=dawmerge diff=dawmerge
  # <<< dawmerge <<<
  ```

  `--opaque <glob>` appends `<glob> merge=dawmerge -diff`. `GitAttributesBlock.Upsert(existing, …)` replaces the block in place or appends it; bytes outside the markers are untouched. Existing user patterns for the same extensions → warning only, never edited.
- `git config --local merge.dawmerge.name "dawmerge semantic three-way merge"`, `--replace-all merge.dawmerge.driver <value>`, `--replace-all diff.dawmerge.textconv <value>`; each value is passed as one argument including its embedded quotes.
- `--global` targets `core.attributesFile` (default `~/.config/git/attributes`, created if missing) and `--global` config.
- `Uninstall` removes the block and the three keys. `git status [--json]` prints installed state (paths, driver string, recognised adapters).
- Executable path = `Environment.ProcessPath` of the running `dawmerge`, absolute, forward slashes on Windows.

### Textconv (`GitTextConvCommand`)

- `Run(path)`: read bytes → adapter → decode + lift → `SemanticTextProjection.Format` → stdout, exit 0. Unsupported or corrupt → print `dawmerge: unsupported format (<name>)` and exit 0 (never break `git diff`).
- Git converts each side through the textconv and line-diffs the results: the projection must be line-stable (one field per line, native order, no timestamps).

### Resolver (`ResolverService`)

- `List(stateId | latest, path?) → ResolveListModel`: state, conflicts with options and current resolutions, auto-resolutions, verification summary, report path.
- `Choose(stateId, conflictId, optionId, actor)`: validates conflict and option, appends a `DecisionRecord` (User); latest decision per conflict wins; idempotent. `ChooseAll(stateId, "ours"|"theirs")` applies where the option exists and lists the rest.
- `AcceptAuto(stateId, actor)`: records `DecisionRecord`s with optionId `"auto"` for every auto-resolution (audit only).
- `Apply(stateId)`: load state + stored inputs; every conflict needs a decision (else exit 1 listing the undecided ids); re-run `MergeOrchestrator.Run(Mode = Apply, Decisions, …)`; write final bytes to `repoRoot/<VcsFile>` (git) or `ProjectPath` (non-git) atomically; update state (`FinalMergedHash`, `Applied = true`); print verdict and `Next: git add <path>`; exit 0 (1 if verification failed while enabled).
- CLI `resolve`: `--state <id>` | `--latest` | `--path <rel>`, `--list`, `--json`, `--choose <cid>=<opt>` (repeatable), `--choose-all ours|theirs`, `--accept-auto`, `--apply`, `--actor <name>` (default `USERNAME`/`USER`), `--report`, `--open`.

## Tests

- `TempGitRepo` helper: temp dir, `git init -b main`, `git config user.email/user.name`, `Write`, `Commit`, `Checkout`, `Merge(expectExit)` (with `GIT_MERGE_AUTOEDIT=no`), `Status`, `Show`, cleanup (best effort).
- `GitInstallerTests` — block added once; rerun updates exe path only; uninstall restores the exact original file; `--opaque` patterns; global mode against a temp attributes file.
- `GitDriverTests` — driver called directly with temp files: fast paths exit 0 and leave files untouched; clean merge writes merged bytes; conflict writes partial (ours for the conflict, theirs for non-conflicting edits) + state + exit 1; unsupported two-sided keeps ours + `unsupported-format` state; corrupt input keeps ours; self-check failure simulated with a faulty test adapter.
- `GitEndToEndTests` — real `git merge` on a repo holding `.als`, `.rpp` and `.dawproject` fixtures:
  - clean disjoint edits → `git merge` exits 0, merged file re-lifts with both edits, commit succeeds;
  - conflicting edits → non-zero exit, `git status --porcelain` shows `UU <path>`, worktree file is a valid partial, `dawmerge resolve --list --json` lists conflicts, `--choose … --apply` writes final, `git add` + `git commit` succeed, final file passes self-check;
  - `git diff main ours -- <path>` shows projection lines (textconv), not gzip/XML garbage.
- `ResolveFlowTests` — decision idempotence; `--apply` without full decisions exits 1; `--choose-all theirs`; missing stored inputs → clear error with the state id.

## Gate / Done when

- [ ] End-to-end tests pass against the system `git` (skip with a clear message only if `git --version` fails)
- [ ] Driver touches only `%A` and the state directory
- [ ] Manual smoke in a scratch repo (install → branch edits → merge → resolve → commit) recorded in `docs/VCS_INTEGRATION.md` (Git section)

