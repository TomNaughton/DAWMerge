# ADR 0006 — Git merge driver partial-merge contract

- Status: Accepted
- Date: 2026-12-26
- Related: [implementation_plan.md](../../implementation_plan.md), [plans/10-git-integration.md](../../plans/10-git-integration.md), [docs/VCS_INTEGRATION.md](../VCS_INTEGRATION.md)

## Context

Git invokes a custom merge driver as `merge.<name>.driver %O %A %B %L %P`. Git decides whether the
path is unmerged from the driver's **exit code**, not from the content of `%A`. Users still want
to open the project in their DAW while a conflict is pending, and they must never receive a
project with a half-written file or re-encoded noise.

## Decision

The driver (`dawmerge merge-driver --repo <repoRoot> %O %A %B %L %P`) has a strict contract:

1. **Byte fast paths first**: identical or take-ours → exit 0, `%A` untouched; take-theirs →
   atomically write theirs to `%A`, exit 0. A no-op merge returns the untouched side verbatim.
2. Otherwise run the single merge code path (`Engine.MergeOrchestrator.Run`, `Mode = Driver`,
   `Vcs = "git"`, `VcsFile = %P`).
3. **`Clean` / `AutoResolved`** → atomically write the merged project to `%A`, mark the state
   `Applied = true` with `FinalMergedHash`, print a one-line stderr summary, exit 0.
4. **`Conflicted`** → atomically write the **partial merged project** to `%A` (all non-conflicting
   changes applied; unresolved entities fall back to ours), save the state and its stored inputs
   under `<gitDir>/dawmerge/state/<id>/`, print
   `dawmerge: <path>: N conflict(s). State <id>. Next: dawmerge resolve --state <id> --list`, and
   exit 1. Git marks the path unmerged (`UU`) regardless of `%A` content.
5. **`Unsupported`** → keep `%A` untouched, save an `unsupported-format` error state, print the
   documented binary-format hint, exit 1.
6. **`Corrupt` / `SelfCheckFailed`** → keep `%A` untouched, save an error state, print the error
   code without a stack trace, exit 1.
7. The driver writes **only** `%A` and the state directory, never runs `git add`, and uses
   `AtomicFile` for every write. `dawmerge resolve --apply` writes the final file and prints
   `Next: git add <path>`; the user completes the merge with `git add` + `git commit`.

The same contract shape is used for Perforce (`Vcs = "p4"`, state under
`<clientRoot>/.dawmerge/state`, `p4 resolve -ay` only after a clean write or an explicit
`--p4-accept`).

## Consequences

- On a conflict the worktree file is always a valid project the user can open immediately.
- Git's unmerged state, not file content, is the source of truth for "conflict pending".
- Stored inputs are copies of the three input files, live inside the Git directory (never
  committed), inherit user-profile permissions, and are removed by `dawmerge state prune`.
- No output is re-encoded on a no-op or one-sided change, keeping diffs and bytes stable.
- The driver never prints stack traces unless `--verbose` is passed, so Git output stays readable.
