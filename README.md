# dawmerge (`ConflictResolutionEngine`)

`dawmerge` is a local-first, headless .NET 10 CLI that semantically three-way-merges native DAW project files (Ableton `.als`, REAPER `.rpp`, DAWproject `.dawproject`), introspects plugin state, verifies merges acoustically, and runs inside Git and Perforce workflows. This repository is being built step by step; see [implementation_plan.md](implementation_plan.md) for the master index, the seven invariants, and the execution plans under [`plans/`](plans/).
