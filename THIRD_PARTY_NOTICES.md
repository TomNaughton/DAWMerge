# Third-Party Notices

`dawmerge` has no runtime third-party dependencies. This file records the test-only and vendored components.

## Test-only dependencies

- **xunit.v3** 4.0.4 — Apache License 2.0. Used only by `tests/ConflictResolutionEngine.Tests`.

## Vendored source

- **CLAP headers** 1.2.6 (subset) — MIT License, Copyright (c) 2022 Alexandre Bique. Vendored under
  `third_party/clap` (LICENSE, include/clap/**); only the C ABI surface dawmerge mirrors and uses
  (entry, plugin factory, plugin, host, state, params, events, streams, process, audio buffers).
  No CLAP SDK code is linked; plugins are loaded only by the isolated probe worker in tests.
