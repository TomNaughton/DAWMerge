# dawmerge (`DAWMerge`)

`dawmerge` is a local-first, headless .NET 10 CLI that semantically three-way-merges native DAW
project files (Ableton `.als`, REAPER `.rpp`, DAWproject `.dawproject`), introspects plugin state
without binary reverse engineering, verifies merges acoustically, and runs inside Git and Perforce
workflows. Zero network code, zero runtime NuGet dependencies, synthetic fixtures only.

The [standalone desktop app](docs/DESKTOP.md) provides Guided and Professional merge review, synchronized audio inspection, graphical project settings and Git, Git LFS and Perforce workflows. Open DAWMerge on Windows, macOS or Linux without a terminal, browser extension or separate .NET installation.

See [Desktop release checks](docs/DESKTOP_RELEASE.md) for installer builds, native platform tests and signing requirements.

- Master plan: [implementation_plan.md](implementation_plan.md)
- Specification: [docs/SPEC.md](docs/SPEC.md) · Architecture: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- Formats: [docs/FORMATS.md](docs/FORMATS.md) · Plugin state: [docs/PLUGIN_STATE.md](docs/PLUGIN_STATE.md)
- Acoustic verification: [docs/ACOUSTIC_VERIFICATION.md](docs/ACOUSTIC_VERIFICATION.md)
- Git/Perforce: [docs/VCS_INTEGRATION.md](docs/VCS_INTEGRATION.md) · Security: [docs/SECURITY.md](docs/SECURITY.md)
- Roadmap: [docs/ROADMAP.md](docs/ROADMAP.md) · Config schema: [docs/config.schema.json](docs/config.schema.json)
- ADRs: [docs/adr/](docs/adr/) · Third-party notices: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
- Licence: [LICENSE](LICENSE) · Contributing: [CONTRIBUTING.md](CONTRIBUTING.md)

## Build, test, publish

```powershell
dotnet build DAWMerge.slnx -c Release
dotnet test  --solution DAWMerge.slnx -c Release --no-build

# self-contained single-file Windows build (framework-dependent: drop -r/--self-contained)
dotnet publish src/DAWMerge.Cli -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:PublishReadyToRun=true -o artifacts/win-x64
artifacts/win-x64/dawmerge.exe --version
```

Requires the .NET 10 SDK (`global.json` pins 10.0.100, `rollForward: latestFeature`). Optional
native test plugin: `pwsh tests/native/ClapTestPlugin/build.ps1` (skipped when CMake/MSVC are
absent; native tests skip automatically without the binary).

## Quick start — Git

```powershell
cd C:\work\song
dawmerge config init                 # optional: writes .dawmerge/config.json with defaults
dawmerge git install                 # .gitattributes block + merge.dawmerge.driver + textconv
dawmerge doctor --json               # expect "ok": true, exit 0

# work on two branches; git merge runs the dawmerge driver
git merge --no-edit theirs           # clean: exit 0; conflict: exit 1 and "State <id>"
dawmerge resolve --path projects/song.als --list
dawmerge resolve --state <id> --choose C-xxxx=theirs --apply
git add projects/song.als
git commit -m "resolved conflict"
```

With acoustic verification: register stems with `dawmerge audio add-stem ...`, set
`"driver": { "runVerification": true }` and `"audio": { "autoResolveAudioEquivalent": true }`, bounce
the merged stem and run `dawmerge verify --state <id> --strict`.
`dawmerge report --state <id> --open` opens the offline HTML report.

## Quick start — Perforce Helix Core

```powershell
dawmerge p4 status
dawmerge p4 resolve path\to\song.als          # clean: writes + `p4 resolve -ay`, exit 0
dawmerge resolve --state <id> --choose-all theirs --apply --p4-accept
p4 submit
# submit-time validation:
dawmerge p4 trigger change-content <change> --json
```
## Command reference

Global options (all verbs): `--json`, `--repo <dir>`, `--state-dir <dir>`, `--quiet`, `--verbose`,
`--no-color`, `--version`, `--help`/`-h`. Stdout is the result; diagnostics go to stderr; with
`--json` exactly one JSON envelope is printed. Exit codes: `0` success, `1` conflicts/failed, `2`
usage/config, `3` unsupported/corrupt input.

| Verb | Purpose | Options |
|---|---|---|
| `merge` | three-way merge of base/ours/theirs project files | `--base <f>` `--ours <f>` `--theirs <f>` `--out <f>` `--name <rel>` `--decisions <json>` `--no-state` `--allow-plugin-probe` |
| `diff <left> <right>` | semantic diff of two project files | `--summary` `--params` |
| `textconv <path>` | Git textconv semantic projection (always exits 0) | — |
| `merge-driver` | Git merge driver entry point | positional `%O %A %B %L %P` |
| `git install\|uninstall\|status` | manage `.gitattributes`, driver and textconv config | `--global` `--opaque <glob>` (repeatable) |
| `p4 resolve\|status\|trigger` | Perforce resolve loop and `change-content` trigger | `--dry-run` `--actor <name>` `--include <glob>` (repeatable) `--stems <dir>` |
| `resolve` | list conflicts, record decisions, apply final bytes | `--state <id>` `--latest` `--path <rel>` `--list` `--choose <cid>=<opt>` (repeatable) `--choose-all <ours\|theirs>` `--accept-auto` `--apply` `--p4-accept` `--actor <name>` `--report` `--open` |
| `verify` | re-run merge and verify acoustically | `--state <id>` `--latest` `--path <rel>` `--strict` `--report` |
| `audio add-stem\|list-stems\|render-plan\|gc` | stem store, render plan, blob GC | `--project <p>` `--file <wav>` `--scope <track\|bus\|master\|region>` `--track <t>` `--revision <rev>` `--state <id>` `--renderer <n>` `--start <s>` `--duration <s>` `--allow-mismatch` `--dry-run` `--out <f>` |
| `report` | write/print/open the offline HTML report | `--state <id>` `--latest` `--open` |
| `hear` | play a stored snippet through the OS handler | see `dawmerge hear --help` |
| `plugin list` | list CLAP plugin files in OS plugin roots | — |
| `doctor` | diagnostics (runtime, git, p4, adapters, config, stems, plugins, states) | `--strict` |
| `config init` | write default `.dawmerge/config.json` | `--force` |
| `state list\|show\|prune` | inspect/prune stored merge states and inputs | `--older-than <n>[s\|m\|h\|d]` `--applied-only` `--dry-run` |

`dawmerge <verb> --help` prints the option table for any verb.

## Configuration and state

`.dawmerge/config.json` — see [docs/config.schema.json](docs/config.schema.json) and
`dawmerge config init`. Precedence: defaults → config file → environment (`DAWMERGE_CONFIG`,
`DAWMERGE_STATE_DIR`, `DAWMERGE_PLUGIN_PROBE=1`) → CLI flags. The plugin probe is off by default;
when enabled it is allowlist-only and runs in a killable child process using OS plugin directories.

Merge state lives in `<gitDir>/dawmerge/state` (Git) or `<repoRoot>/.dawmerge/state` (Perforce), or
`--state-dir`/`DAWMERGE_STATE_DIR`. **Stored inputs are copies of the project files.** They are
never committed, inherit user-profile permissions, and are removed by `dawmerge state prune`.
Layout: `<stateDir>/<id>/{state.json,inputs/{base,ours,theirs}.bin,report.html,snippets/}`.

## Limitations (v1)

- Native parsing only for `.als`, `.rpp`, `.dawproject`. `.ptx`, `.cpr`, `.logicx`, `.song`, `.flp`,
  `.aup3` (and configured globs) use opaque conflict-only mode: one-sided change auto-resolves,
  two-sided change conflicts.
- No VST3 parameter probing (SDK licence): VST3 state is interpreted only via documented containers
  and text codecs; opaque payloads become explicit conflicts. CLAP is the only probed plugin format.
- No GUI; the only UI is the static HTML report opened in the browser.
- No automatic DAW rendering; acoustic verification relies on bounced stems, preview renders of the
  linear audio-clip subset, and opt-in CLAP renders. WAV/RF64 only; no warp/stretch/resampling.
- No cloud sync, telemetry, auto-update, or network code anywhere in `src/**`.

## Licence and support

`dawmerge` is open source under the [Apache License 2.0](LICENSE). There is no commercial edition,
no per-seat fee and no licence key: use it, embed it in a pipeline, or ship it internally or
commercially as the licence allows. `NOTICE` carries the project attribution and
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) lists the third-party components.

- **Contributing** — [CONTRIBUTING.md](CONTRIBUTING.md): DCO sign-off (`git commit -s`), Conventional
  Commits, the verification gate, and the invariants the guard tests enforce.
- **Support** — paid integration help is available on request: Git merge-driver rollout, Perforce
  `change-content` trigger setup, pipeline and stem-store wiring, and DAW-format adapter work.
- **Sponsorship** — format churn (`.als`, `.rpp`, `.dawproject` change with every DAW release) is
  the main maintenance cost; the sponsor link lives in the repository sidebar
  (`.github/FUNDING.yml`).
- **Why this licence** — [docs/adr/0007-project-licence-apache-2-0.md](docs/adr/0007-project-licence-apache-2-0.md).

Permissive licences only: MIT, Apache-2.0, BSD-2/3-Clause, ISC. Runtime dependencies: none. Test
dependency: `xunit.v3` 4.0.4 (Apache-2.0). Vendored source: CLAP headers (MIT).
