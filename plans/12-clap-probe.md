# Step 12 — CLAP probe: parameter-level introspection and state resynthesis

**Depends on:** [11](11-plugin-state-foundation.md) · **Unlocks:** 15 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Add the only sanctioned way to look inside opaque CLAP plugin state: load the plugin headlessly through the MIT-licensed C ABI in a killable worker process, restore a state blob, read every declared parameter via the plugin's own `get_value`/`value_to_text`, apply parameter edits through the plugin, save the state back, and verify the round trip. "Both sides changed the blob" becomes a parameter-level three-way merge wherever the plugin itself exposes the truth.

## Deliverables

- [ ] `ClapAbi` struct mirrors + `ClapAbiLayoutTests`, `ClapEntry`, `ClapLibrary`, `ClapPluginFactory`, `ClapHost`, `ClapStreams`
- [ ] `ClapProbeSession` (load state, read params, apply edits, save state), `ClapProbeProtocol`
- [ ] `ClapProbeWorker`, hidden `dawmerge plugin-probe` verb, `IClapProbeClient` / `ProcessClapProbeClient` / `IClapProbeSession`
- [ ] `ClapPluginCatalog`, allowlist policy, timeout + process kill, `ClapProbeIntrospector`, `PluginProbeResynthesizer`
- [ ] Vendored CLAP headers (MIT) + `tests/native/ClapTestPlugin` + skippable native tests

## Files

```text
third_party/clap/LICENSE third_party/clap/include/clap/**      (pinned CLAP release; THIRD_PARTY_NOTICES.md entry)
src/ConflictResolutionEngine.PluginState/Clap/ClapAbi.cs ClapEntry.cs ClapLibrary.cs ClapPluginFactory.cs
   ClapHost.cs ClapStreams.cs ClapProbeSession.cs ClapProbeIntrospector.cs ClapProbeProtocol.cs ClapProbeWorker.cs
   ClapPluginCatalog.cs ClapProbePolicy.cs IClapProbeClient.cs ProcessClapProbeClient.cs IClapProbeSession.cs
src/ConflictResolutionEngine.PluginState/Merge/PluginProbeResynthesizer.cs
src/ConflictResolutionEngine.Engine/PluginRenderProbe.cs        (client reused for render mode in step 15)
tests/native/ClapTestPlugin/CMakeLists.txt clap_test_plugin.c build.ps1 README.md
tests/ConflictResolutionEngine.Tests/PluginState/ClapAbiLayoutTests.cs ClapProbeProtocolTests.cs ClapProbeTests.cs
   ClapProbePolicyTests.cs PluginProbeResynthesizerTests.cs FakeClapProbeSession.cs
tests/ConflictResolutionEngine.Tests/Fixtures/SyntheticClapPluginLocator.cs
```

## Design

### ABI mirror (`ClapAbi`)

- Mirror the vendored headers exactly: `[StructLayout(LayoutKind.Sequential)]` structs + unmanaged function pointers (`delegate* unmanaged[Cdecl]<…>`). Types: `clap_version_t`; `clap_entry` (`init(plugin_path)`, `deinit()`, `get_factory(id)`); `clap_plugin_descriptor_t`; `clap_plugin_t` (`desc`, `plugin_data`, `init`, `destroy`, `activate`, `deactivate`, `start_processing`, `stop_processing`, `reset`, `process`, `get_extension`, `on_main_thread`); `clap_plugin_factory_t` (`get_plugin_count`, `get_plugin_descriptor`, `create_plugin`); `clap_host_t` (`clap_version`, `host_data`, `name`, `vendor`, `url`, `version`, `get_extension`, `request_restart`, `request_process`, `request_callback`); `clap_plugin_state_t` (`save`, `load`); `clap_istream_t` / `clap_ostream_t`; `clap_plugin_params_t` (`count`, `get_info`, `get_value`, `value_to_text`, `text_to_value`, `flush`); `clap_param_info_t`; `clap_input_events_t` / `clap_output_events_t`; `clap_event_header_t` + param-value event; constants (`CLAP_PLUGIN_FACTORY_ID`, `CLAP_EXT_STATE`, `CLAP_EXT_PARAMS`, `CLAP_EXT_AUDIO_PORTS`, `CLAP_EXT_NOTE_PORTS`, `CLAP_CORE_EVENT_SPACE_ID`).
- `ClapAbiLayoutTests`: the test plugin exports `dawmerge_abi_layout(uint64_t* out)` with `sizeof`/`offsetof` values; the test compares them to `Marshal.SizeOf`/`Marshal.OffsetOf` for every mirrored struct/field. Skipped with a clear reason when the plugin binary is absent.

### Library, factory, host, streams

- `ClapLibrary.Load(path)`: `NativeLibrary.Load`, resolve the `clap_entry` export per the vendored header, call `init(UTF-8 pluginPath)`, `get_factory("clap.plugin-factory")`; `Dispose` → `deinit` + free. Re-checks that `path` is under an allowed root (defence in depth).
- `ClapPluginFactory`: `GetPluginCount`, `GetDescriptor(i)`, `Create(host, pluginId)` — picks the descriptor whose `id` matches; if none matches and exactly one plugin exists, uses it; otherwise fails with a message.
- `ClapHost`: pinned instance per session (`name = "dawmerge"`, vendor, version, empty URL); `get_extension` returns `clap_host_params_t` (`rescan` records flags, `clear` records, `request_flush` sets a flag) and `clap_host_state_t` (`mark_dirty` no-op), null otherwise; `request_restart/process/callback` only set flags. All callbacks are `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` static methods dispatching through a `GCHandle` stored in `host_data`.
- `ClapStreams`: `ClapOStream` over a growing `MemoryStream` (`write` returns bytes written), `ClapIStream` over a pinned `byte[]` with position (`read` returns bytes read, 0 at EOF, −1 on error), both with `GCHandle` contexts; `clap_ostream_t`/`clap_istream_t` structs live while the call is in progress.

### Probe session (`ClapProbeSession`)

- Fresh plugin instance per state blob, never reused across sides or operations:
  1. `Create(host, pluginId)` → `init()` → `get_extension("clap.state")`, `get_extension("clap.params")`; missing state extension → `unsupported`; missing params → zero parameters.
  2. `LoadState(bytes)` → `state.load(istream)`; false → `load-failed`.
  3. `ReadParameters()` → `count`; per index `get_info` (`id`, `flags`, `cookie`, `name`, `module`, `min`, `max`, `default`), `get_value`, `value_to_text` (fallback: invariant number) → `PluginParameterValue(Id = id as invariant string, Module, Name, Normalized = raw value, Plain = raw value, Display, Flags mapped from STEPPED/PERIODIC/HIDDEN/READONLY/BYPASS/MODULATABLE/PER_NOTE)`.
  4. `ApplyParameterEdits(edits)` → `clap_event_param_value` events (`header.size/type = PARAM_VALUE/time = 0/space_id = CLAP_CORE_EVENT_SPACE_ID/flags = 0`, `param_id`, `cookie`, `note_id = -1`, `port_index = -1`, `channel = -1`, `key = -1`, `value`), wrapped in `clap_input_events_t` + sink `clap_output_events_t` → `params.flush(in, out)` (plugin inactive → main thread). Re-read values; edited ids must match, else `apply-failed`.
  5. `SaveState()` → `state.save(ostream)` → bytes.
  6. `Dispose` → `destroy()` (+ `deinit`/free when the session owns the library).
- All plugin calls run on one thread; managed callbacks never let exceptions cross the ABI boundary (catch, record, return the documented failure value).

### Worker protocol and process isolation

- `ClapProbeProtocol` v1 request: `{ "schemaVersion": 1, "pluginPath", "allowedRoot", "pluginId"?, "timeoutMs", "operations": [ { "op": "inspect", "statePath" }, { "op": "resynthesize", "baseStatePath", "edits": [ { "id", "value" } ], "outputStatePath" }, { "op": "render", … } ] }`; response: `{ "ok", "results": [ { "op": "inspect", "params": [ { "id", "module", "name", "value", "display", "flags" } ] } | { "op": "resynthesize", "reloadParams": […] } ], "error": { "code", "message" }? }`; codes `probe-denied`, `unsupported`, `load-failed`, `apply-failed`, `plugin-crashed`.
- `ProcessClapProbeClient.Invoke(request)`: writes request + state files into a `TempWorkspace`, starts `Environment.ProcessPath` with hidden args `plugin-probe --request <f> --response <f>`, waits with `timeoutMs` + cancellation, kills the process tree on timeout, reads the response; missing/invalid response → `plugin-crashed` (with exit code). Minimal environment (`PATH`, `SystemRoot`, `TEMP`), working directory = workspace.
- `ClapProbeWorker.Run(requestPath, responsePath)`: validates `PathSafety.EnsureUnder(allowedRoot, pluginPath)` and rejects plugin paths inside a directory containing `.git`; executes operations; writes the response atomically. Test hook: `DAWMERGE_TEST_PROBE_SLEEP_MS` delays the worker to exercise parent timeout + kill.

### Catalog, policy, bindings

- `ClapPluginCatalog`: OS roots (`%CommonProgramFiles%\CLAP`, `/usr/lib/clap`, `~/.clap`, `~/Library/Audio/Plug-Ins/CLAP`); `Enumerate()` → files with size/mtime; `IsInAllowedRoot(path)` resolves symlinks first. `dawmerge plugin list` lists files only (descriptors require the probe).
- `ClapProbePolicy.IsAllowed(identity, config)`: `config.Mode == "allowlist"`, `identity.Format == Clap`, and an `AllowedPlugins` entry matches plugin id or binary path. `DAWMERGE_PLUGIN_PROBE=1` never widens the allowlist.
- Bindings: `PluginProbeConfig.Bindings: [{ "deviceMatch": "<glob on display path>", "pluginId", "binaryPath" }]` maps devices whose identity lacks a binary path (e.g. a DAWproject `ClapPlugin`); `binaryPath` must pass `IsInAllowedRoot`.

### Resynthesis (`PluginProbeResynthesizer.Resynthesize`)

1. `inspect` base, ours, theirs in three fresh sessions; any `load-failed` → `opaque.uninspectable` (never a crash).
2. Three-way merge parameters by id (tolerance `max(1e-9, 1e-7*max(|a|,|b|))`); conflicts are returned as parameter ids; auto-merged values become `ParameterDecision`s.
3. Residual per side: `params(side) == params(base)` while `blob(side) != blob(base)`; donor chosen by the step 11 rules (`NonParameterDonor`).
4. Edits = merged values differing from the donor's values → `resynthesize` on the donor blob → saved bytes + `reloadParams`.
5. Verify `reloadParams` equals the merged map (tolerance) → `ReloadVerified = true`; mismatch → `apply-failed` / `residual.would-be-lost`.
6. Evidence: method `clap.probe`, donor, decisions, reload flag. `MergedByProbe` only when `ReloadVerified`.
- Shortcut: if merged parameters equal one side's parameters (no edits needed), that side's blob is returned directly with `NonParameterDonor` set — no plugin round trip, no resynthesis risk.

### Native test plugin (`tests/native/ClapTestPlugin`)

- `clap_test_plugin.c`, `CMakeLists.txt`, `build.ps1`, `README.md`: stereo effect; params `gain` (0..1, default 0.5), `tone` (stepped 0..3), `hidden` (hidden flag); one non-parameter `uint32 residue` kept only in state; state blob = `{ magic, version, gain, tone, hidden, residue }`; `process` scales input by `gain*2` with a tone-dependent one-pole filter; exports `dawmerge_abi_layout(uint64_t*)` with sizes/offsets of every mirrored struct. Output `clap_test_plugin.clap` under the git-ignored build folder.
- `SyntheticClapPluginLocator`: binary via `DAWMERGE_TEST_CLAP_PLUGIN` or the default build path; tests calling real binaries skip with a clear reason when absent. Tests copy the binary into a temp "plugin root" and pass it as `allowedRoot`.

## Tests

- `ClapProbeProtocolTests.cs` — request/response round-trip; unknown op rejected; error mapping; fake `IClapProbeClient` reused by merger tests.
- `ClapProbePolicyTests.cs` — mode off; allowlist by id/path; plugin inside the repo or a `.git` directory rejected; symlink escape rejected; env never widens.
- `PluginProbeResynthesizerTests.cs` (fake session) — param merge, conflict ids, residual donor rules, reload mismatch → failure, `load-failed` → opaque, no-edit shortcut.
- `ClapProbeTests.cs` (real plugin, skippable) — inspect returns 3 params with display strings; edit `gain`, save/reload reads back; residual change detected as `NonParameterChanged`; worker timeout kills the process (`DAWMERGE_TEST_PROBE_SLEEP_MS`).
- `ClapAbiLayoutTests.cs` — compare with `dawmerge_abi_layout` (skippable); managed field-count assertions always run.

## Gate / Done when

- [ ] `PluginStateMergerTests` prove: probe allowed + CLAP state → `MergedByProbe` with `ReloadVerified`; probe not allowed → `PluginOpaqueState` conflict; residual on both sides → `PluginResidualState` with the documented options
- [ ] No plugin binary is ever loaded in-process by the CLI or driver; only the worker loads plugins
- [ ] Guard allowlist updated only for `ClapProbeSession.cs` and `ProcessClapProbeClient.cs`


