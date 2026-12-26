# VCS integration

`dawmerge` runs inside the user's existing local version-control tooling. It never talks to a
server, never opens a socket, and never drives a DAW. All work goes through the single merge code
path (`Engine.MergeOrchestrator.Run`) invoked from a Git merge driver or the Perforce resolve flow.

## Git

### Install

Run once per repository (local `.gitattributes` + repository config):

```powershell
dawmerge git install
# or from another directory
dawmerge git install --repo C:\work\song
# opaque binary projects: one-sided changes auto-resolve, two-sided changes conflict
dawmerge git install --repo C:\work\song --opaque *.ptx --opaque *.cpr
# global attributes file + global config (driver has no fixed --repo)
dawmerge git install --global
dawmerge git status --repo C:\work\song [--json]
dawmerge git uninstall --repo C:\work\song
```

`install` writes the managed block to `.gitattributes` (idempotent, replaced in place, bytes outside
the markers untouched):

```gitattributes
# >>> dawmerge >>>
*.als merge=dawmerge diff=dawmerge
*.rpp merge=dawmerge diff=dawmerge
*.dawproject merge=dawmerge diff=dawmerge
# <<< dawmerge <<<
```

and configures three Git keys:

```text
merge.dawmerge.name      dawmerge semantic three-way merge
merge.dawmerge.driver    "<dawmerge>" merge-driver --repo "<repoRoot>" %O %A %B %L %P
diff.dawmerge.textconv   "<dawmerge>" textconv
```

Paths are absolute with forward slashes on Windows. Existing user patterns for the same extensions
produce a warning and are never edited. `uninstall` removes the block (restoring the file verbatim)
and unsets the three keys. `--global` resolves `core.attributesFile` (default
`~/.config/git/attributes`) and writes the global Git config instead.

Commit `.gitattributes` with the integration so teammates share the attribute rules.

### Merge driver (`dawmerge merge-driver %O %A %B %L %P`)

Git invokes the driver with base (`%O`), ours (`%A`, the worktree file the driver writes), theirs
(`%B`), marker size (`%L`, ignored) and the repository-relative path (`%P`).

1. Byte fast paths: identical or `TakeOurs` → exit 0 without touching `%A`; `TakeTheirs` → atomically
   write theirs to `%A`, exit 0.
2. Otherwise `MergeOrchestrator.Run(Mode = Driver)` runs with `Vcs = "git"`, `VcsFile = %P`,
   plugin probing only when `driver.allowPluginProbe` is configured, and verification only when
   `driver.runVerification` is enabled.
3. `Unsupported` → keeps `%A`, saves `unsupported-format` error state, prints
   `dawmerge: <path>: binary format not supported; use 'git checkout --ours|--theirs -- <path>' or commit a DAWproject mirror`,
   exits 1.
4. `Corrupt` / `SelfCheckFailed` → keeps `%A` untouched, saves error state, prints the error code,
   exits 1.
5. `Conflicted` → writes the **partial merged project** (non-conflicting changes applied, unresolved
   entities = ours) to `%A` atomically, saves state + inputs, prints
   `dawmerge: <path>: N conflict(s). State <id>. Next: dawmerge resolve --state <id> --list`, exits 1.
   Git marks the path unmerged regardless of `%A` content, and the file remains a valid project the
   user can open right away.
6. `Clean` / `AutoResolved` → writes the merged project to `%A` atomically, marks the state
   `Applied = true` with `FinalMergedHash`, prints a one-line stderr summary, exits 0.

The driver writes only `%A` and `<gitDir>/dawmerge/state` and never runs `git add`.

### State location

`StateLocationResolver.Resolve(repoRoot, explicitDir)` picks:

1. explicit `--state-dir` / `DAWMERGE_STATE_DIR` / `driver.stateDir`;
2. `<gitDir>/dawmerge/state` where `<gitDir>` is `git rev-parse --absolute-git-dir` (worktree and
   submodule safe), with a structural `.git` directory/`gitdir:` fallback;
3. `<repoRoot>/.dawmerge/state` outside Git.

State layout: `<stateDir>/<stateId>/state.json`, `inputs/{base,ours,theirs}.bin`, optional
`report.html` and `snippets/`. Git merges record `Vcs = "git"` and `VcsFile = <repo-relative path>`.

### Textconv (`dawmerge textconv <path>`)

Git converts each side of a diff to the line-stable semantic projection (`one field per line`, native
order, no timestamps) and line-diffs the results, so `git diff` and `git show` read like a field
listing instead of gzip/ZIP/XML noise. Unsupported or corrupt input prints
`dawmerge: unsupported format (<name>)` and still exits 0 so `git diff` never breaks.

### Resolve loop

```powershell
dawmerge resolve --path projects/song.als --list
dawmerge resolve --state s-10cadb2419ce --list --json
dawmerge resolve --state s-10cadb2419ce --choose C-dcf459ed04=theirs --apply
dawmerge resolve --state s-10cadb2419ce --choose-all theirs --apply
dawmerge resolve --latest --accept-auto --list        # audit auto-resolutions
git add projects/song.als
git commit -m "resolved conflict"
```

- `--state <id>` | `--latest` | `--path <rel>` selects the merge state (default: latest).
- `--choose <conflictId>=<optionId>` appends a user `DecisionRecord`; the latest decision per
  conflict wins and repeating the same choice is idempotent.
- `--choose-all ours|theirs` records that option wherever it exists and lists anything still undecided.
- `--accept-auto` records audit-only decisions (`optionId = "auto"`, `Source = Auto`) for every
  auto-resolution.
- `--apply` requires a decision for every conflict (otherwise exit 1 listing the undecided ids),
  re-runs `MergeOrchestrator.Run(Mode = Apply, Decisions = …)` over the stored inputs, writes the
  final bytes atomically to `<repoRoot>/<VcsFile>` (Git) or `ProjectPath` (non-Git), updates the
  state (`FinalMergedHash`, `Applied = true`) and prints `Next: git add <path>`. Exit 0 on success;
  1 if conflicts remain undecided or verification failed while enabled.

### Acoustic verification in the driver

`driver.runVerification = true` attaches `VerificationService` to `MergeOrchestrator` as the
`IVerificationHook`: acoustic pre-decisions run before the merge is emitted and the emitted result
is verified afterwards.

```json
{
  "driver": { "runVerification": true },
  "audio": { "mode": "stems", "autoResolveAudioEquivalent": true, "maxScopes": 32 }
}
```

1. **Pre-decisions** (`audio.autoResolveAudioEquivalent` only): a conflict whose base/ours/theirs
   audio all come from *trusted* sources — stems (`audio add-stem`) or opt-in CLAP renders
   (`audio.pluginRender`), never a preview — is resolved by `AudioEquivalencePolicy`:
   both sides inaudible against base → `ours` (`audio.equivalent`); one side inaudible → the audible
   side (`audio.inaudible-other-side`); ours vs theirs bit-identical → `ours`
   (`audio.identical-render`). The decision is recorded as an `AutoResolution` with origin
   `AcousticEquivalence` and the acoustic scope ids as `evidenceRefs`.
2. **Verification** builds one scope per conflict / audible auto-resolution, resolves the four
   sides (stem → preview when `audio.mode = "stems+preview"` → CLAP render → missing), runs the
   delta analyzer, checks the preview invariants (`audio.enablePreviewInvariants`), compares the
   merged stem (`--revision merged`) against the chosen side and checks that nothing outside the
   scope windows changed (`collateral-change`). Snippets (`<stateDir>/<id>/snippets`) and
   `report.html` with the acoustic section are regenerated; the verdict is stored on the state.
   Verdicts: `Verified`, `VerifiedWithWarnings`, `Failed`, `PendingNoAudio`.
3. **`Failed`** (merged render contradicts the chosen side, dropout in the merged render or a
   collateral change) adds a blocking `AcousticVerification` conflict with the options
   `accept-merged`, `ours`, `theirs`; the driver exits 1 with a resolvable state.
   `dawmerge resolve --state <id> --choose <conflictId>=accept-merged --apply` keeps the merged
   bytes, downgrades the verdict to `VerifiedWithWarnings` and exits 0.

`dawmerge verify [--state <id> | --latest | --path <rel>] [--json] [--strict] [--report]` re-runs
the merge for a stored state and verifies it — this is the post-bounce entry point after
`audio add-stem --revision merged --state <id>`; `--strict` turns a `Failed` verdict into exit 1.

### Manual smoke (scratch repository, synthetic REAPER `.rpp`)

Recorded on Windows with Git 2.56.1 and a synthetic two-track `.rpp` (no real client projects or
audio):

```text
$ git init -b main; git config user.email smoke@test.local; git config user.name "dawmerge smoke"
$ # commit projects/song.rpp (Drums/Bass)
$ dawmerge git install --repo $repo
installed: true
attributes: <repo>\.gitattributes
block-added: true
config: merge.dawmerge.name, merge.dawmerge.driver, diff.dawmerge.textconv
$ git config --local --get merge.dawmerge.driver
"<...>/dawmerge.exe" merge-driver --repo "<...>/dawmerge-smoke-..." %O %A %B %L %P
$ git config --local --get diff.dawmerge.textconv
"<...>/dawmerge.exe" textconv

$ git checkout -b ours; # Drums VOLPAN 0.75 -> 0.5; commit
$ git checkout main; git checkout -b theirs; # Drums VOLPAN 0.75 -> 0.9, Bass NAME -> "Bass Edited"; commit
$ git checkout ours; git merge --no-edit theirs
Auto-merging projects/song.rpp
CONFLICT (content): Merge conflict in projects/song.rpp
Automatic merge failed; fix conflicts and then commit the result.
dawmerge: projects/song.rpp: 1 conflict(s). State s-10cadb2419ce. Next: dawmerge resolve --state s-10cadb2419ce --list
merge-exit=1
$ git status --porcelain
UU projects/song.rpp
?? .gitattributes

$ dawmerge resolve --repo $repo --path projects/song.rpp --list
state: s-10cadb2419ce
project: projects/song.rpp
format: reaper.rpp
status: Conflicted
vcs: git
vcs-file: projects/song.rpp
applied: false
conflicts: 1
undecided: 1
auto-resolutions: 0
report: (none)
ID            KIND        PATH                                                                        FIELD   OPTIONS           RESOLVED
C-dcf459ed04  FieldValue  Session:rpp:project/Track:rpp:track:{11111111-1111-1111-1111-111111111111}  volume  ours,theirs,base  -
next: dawmerge resolve --state s-10cadb2419ce --choose <id>=<option> --apply

$ dawmerge resolve --repo $repo --state s-10cadb2419ce --choose C-dcf459ed04=theirs --apply
status: Applied
state: s-10cadb2419ce
path: <repo>\projects\song.rpp
final-merged: 02e8d23a488d2e200eb1a6820a8ab724d82983d4f554ea98e102e2a4c023d083
verdict: -
next: git add projects/song.rpp

$ git add projects/song.rpp
$ git commit -m "resolved conflict"
[ours e450a79] resolved conflict
# final project: Drums VOLPAN 0.9 (chosen theirs), Bass NAME "Bass Edited" (their non-conflicting change), Bass VOLPAN 0.75
```

State and inputs live under `<repo>/.git/dawmerge/state/s-10cadb2419ce/` after the merge driver;
`git add` + `git commit` complete the merge.

### End-to-end automated coverage

`tests/ConflictResolutionEngine.Tests/Vcs/GitEndToEndTests.cs` runs the same loop against the system
`git` (skipping with a clear message only when `git --version` fails) for synthetic `.als`, `.rpp`
and `.dawproject` fixtures:

- clean disjoint edits → `git merge` exits 0, the merged file re-lifts with both edits, commit succeeds;
- conflicting edits → non-zero exit, `git status --porcelain` shows `UU <path>`, the worktree file is a
  valid partial project, `resolve --path … --list --json` lists conflicts, `resolve --state … --choose … --apply`
  writes the final file, `git add` + `git commit` succeed, and the final file re-lifts;
- `git diff main ours -- <path>` prints semantic projection lines via textconv, not binary/XML noise.


## Perforce Helix Core

Perforce is reached only through the `p4` CLI subprocess (argument list, never a shell string);
connection settings (`P4PORT`, `P4USER`, …) come from the user environment unchanged and no network
code exists in `src/**`. There is no server-side driver: `dawmerge p4 resolve` merges files
scheduled for resolve locally and accepts them with `p4 resolve -ay`.

Configure the executable (default `p4` on `PATH`; on Windows a `.cmd`/`.bat` wrapper is launched
through `cmd.exe /c`):

```json
{
  "perforce": {
    "p4Executable": "p4",
    "timeoutSeconds": 30,
    "acceptYoursAfterApply": true
  }
}
```

### Resolve loop

```powershell
# list files Perforce currently reports as needing a resolve
dawmerge p4 status
dawmerge p4 status --json

# merge pending resolves (no file arguments = every path from `p4 resolve -n`)
dawmerge p4 resolve
dawmerge p4 resolve --repo C:\work\song path\to\song.als --dry-run

# clean merges are written to the workspace and accepted with `p4 resolve -ay`; exit 0
dawmerge p4 resolve --repo C:\work\song path\to\song.als

# a conflict keeps Perforce unresolved and stores a state under <clientRoot>/.dawmerge/state
dawmerge resolve --repo C:\work\song --state s-10cadb2419ce --list
dawmerge resolve --repo C:\work\song --state s-10cadb2419ce --choose-all theirs --apply --p4-accept
p4 submit
```

- For each file: adapter resolved from the workspace bytes + file name (none → `Unsupported`, left
  to the user); `yours` = workspace file, `theirs` = `p4 print -q <theirs>#<rev>` (fallback
  `<depotFile>#head`), `base` = `p4 resolve -o` → change → `p4 files <depotFile>@=<change>` → `#N`
  → `p4 print -q <depotFile>#N` (fallback `p4 have <file>`).
- The merge runs through `MergeOrchestrator.Run(Mode = Driver)` with `Vcs = "p4"` and
  `VcsFile = <depotPath>`; state lives in `<clientRoot>/.dawmerge/state`.
- `Clean`/`AutoResolved` → merged bytes written atomically, then `p4 resolve -ay <file>`; outcome
  `Merged`. `Conflicted` → partial project written, no `-ay`, outcome `Conflicted` with
  `Next: dawmerge resolve --state <id> --list`; `Unsupported`/`Corrupt`/`SelfCheckFailed` → workspace
  untouched, outcome `Failed`. Exit 0 only when every file is `Merged`; 1 otherwise; 2 for usage
  errors or a missing `p4`.
- `--dry-run` merges in memory: no files, no state, no `-ay`.
- `resolve --apply --p4-accept` writes the final bytes to the workspace file and then runs
  `p4 resolve -ay <file>` (unless `perforce.acceptYoursAfterApply` is `false`), printing
  `next: p4 submit`. `--p4-accept` on a non-Perforce state is a usage error (exit 2).

### Submit trigger (`change-content`)

```powershell
dawmerge p4 trigger change-content 12345
dawmerge p4 trigger change-content 12345 --include "*.als" --json
```

```text
# p4 triggers entry (change-content runs before the change is committed; non-zero exit rejects it)
dawmerge change-content //depot/... "dawmerge p4 trigger change-content %changelist%"
```

For every file of the pending change whose extension is a registered adapter extension (`--include
<glob>` repeatable narrows further), the trigger prints `p4 print -q <depotFile>@=<change>`, decodes
and lifts it, and checks parse success, structural integrity (unique ids, parent symmetry, no
dangling references) and the plugin state blob cap (`pluginProbe.maxStateBytes`). It prints
`DAWMERGE: <depotPath>: OK` or `DAWMERGE: <depotPath>: FAILED: <code> <message>`, then exits 1 on any
failure (Perforce rejects the submit) or 0. Non-project files are ignored. `--stems` is reserved for
future server-side stem mirrors.

### P4MERGE spike

The documented `P4MERGE` environment contract could not be verified against a machine with Perforce
installed in this environment (no `p4` here), so no `p4-merge` environment hook is enabled in v1
(`perforce.useMergeTool` is reserved). `dawmerge p4 resolve` remains the supported path; the
`change-content` trigger covers submit-time validation.

### Automated coverage

`tests/ConflictResolutionEngine.Tests/Vcs/P4ResolveTests.cs` and `P4TriggerTests.cs` run without a
Perforce installation through `Fixtures/FakeP4Shim.cs`: a temp directory with `p4.cmd` (Windows) or
`p4` (POSIX) invoking a PowerShell shim that maps argv patterns to canned stdout/stderr/exit codes
and printed bytes from `scenario.json` and logs every call to `invocations.log`. Tests assert, for
example, that `resolve -ay` is called once for a clean file and never for a conflicted file or a
`--dry-run`.

## State housekeeping

Merge states and their stored input copies live under `<gitDir>/dawmerge/state` (Git) or
`<clientRoot>/.dawmerge/state` (Perforce) unless `--state-dir`/`DAWMERGE_STATE_DIR` overrides them.
They are never committed and can be inspected or removed with:

```powershell
dawmerge state list [--repo <dir>] [--json]
dawmerge state show <id> [--json]
dawmerge state prune [--older-than 30d] [--applied-only] [--dry-run] [--repo <dir>] [--json]
```

`state prune` deletes matching state directories (including stored inputs) and prints the freed
bytes; `--dry-run` lists them without deleting. `dawmerge doctor` reports state counts, stored
bytes and the oldest state.

Stored inputs are copies of the project files and inherit user-profile permissions. Remove them
with `state prune` when a repository or workspace is archived.

