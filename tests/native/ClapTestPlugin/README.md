# ClapTestPlugin (synthetic)

Synthetic stereo effect used by the step 12 CLAP probe tests. It is built from
`clap_test_plugin.c` against the vendored CLAP headers in `third_party/clap` and has no other
dependencies. The build output `build/clap_test_plugin.clap` is git-ignored.

## Build

```powershell
pwsh tests/native/ClapTestPlugin/build.ps1
```

The script skips (exit 0) on machines without CMake or a C compiler. Tests look for the binary at
the default path or at `DAWMERGE_TEST_CLAP_PLUGIN`; they skip with a clear reason when it is absent.

## Plugin

- Plugin id `com.dawmerge.clap-test-plugin`, one plugin per binary, stereo audio effect.
- Parameters: `gain` (id 0, 0..1, default 0.5, display `%.2f`), `tone` (id 1, stepped 0..3,
  default 0, display `Sine|Triangle|Saw|Square`), `hidden` (id 2, 0..1, hidden flag, display
  `off|on`).
- State blob (36 bytes, little-endian): magic `0x4D574144` ("DAWM"), version `1`, gain `f64`,
  tone `f64`, hidden `f64`, opaque `residue` `u32` (default `0x5EED`). The residue is kept only in
  the state blob so tests can exercise residual (non-parameter) changes.
- `process` scales the input by `gain * 2` and applies a tone-dependent one-pole filter.
- Exports `clap_entry` and `dawmerge_abi_layout(uint64_t *out)`, which writes `sizeof`/`offsetof`
  values for every mirrored CLAP struct (version, entry, descriptor, plugin, factory, host, state,
  params, streams, events and param info) in the order asserted by `ClapAbiLayoutTests` and returns
  the number of entries written.
