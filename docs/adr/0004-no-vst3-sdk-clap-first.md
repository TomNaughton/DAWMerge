# ADR 0004 — No VST3 SDK; documented containers and a CLAP-first probe

- Status: Accepted
- Date: 2026-12-26
- Related: [implementation_plan.md](../../implementation_plan.md), [plans/11-plugin-state-foundation.md](../../plans/11-plugin-state-foundation.md), [plans/12-clap-probe.md](../../plans/12-clap-probe.md)

## Context

The VST3 SDK is dual-licensed (GPLv3 / proprietary Steinberg licence). Neither branch satisfies the
project's permissive-licence invariant (MIT, Apache-2.0, BSD-2/3-Clause, ISC only). CLAP, by
contrast, is MIT with a plain C ABI: a host can load a plugin with `NativeLibrary` and call through
unmanaged function pointers without linking any SDK.

Plugin state is also mostly opaque in practice. Ableton stores VST3 state as hex text that often
decodes to a zlib stream; REAPER stores base64 text lines inside `<VST>`/`<CLAP>` chunks; DAWproject
references state files whose payloads are plugin-defined. The only format the project may interpret
without a plugin is what is publicly documented or self-describing.

## Decision

- **Never reference, vendor or link the VST3 SDK.** The guard test forbids SDK tokens in `src/**`.
- Interpret plugin state only through:
  1. documented envelopes and compression (hex/base64 lines, gzip, zlib, zip);
  2. the publicly documented `.vstpreset` container (`VST3` header, chunk list with `Comp`, `Cont`,
     `Prog`, `Info` chunks, offsets validated against the blob size);
  3. self-describing text payloads (JSON, XML);
  4. values a plugin reports through CLAP.
- VST3 parameter introspection is not attempted. A VST3 payload that stays opaque, or whose
  parameter map is not self-describing, is an explicit `PluginOpaqueState` /
  `PluginResidualState` conflict with hashes, sizes and audio evidence.
- Parameter reading uses the **CLAP probe** only: vendor-side plugin factory, `clap.state`
  save/load, `clap.params` count/get_info/get_value/value_to_text/flush. The probe is off by
  default, allowlisted, restricted to OS plugin roots, and always runs in a killable child process
  with a timeout (invariant 7).
- `IPluginStateMergeHook` isolates interpretation from the format adapters. An external helper
  protocol (same JSON request/response shape as the probe) is reserved as a future extension behind
  the same hook.

## Consequences

- No forbidden licence enters the build; the only vendored source is the MIT CLAP headers under
  `third_party/clap`, recorded in `THIRD_PARTY_NOTICES.md`.
- VST3 state that is opaque stays opaque by design and is resolved by explicit user choice (or
  acoustic equivalence when trusted evidence exists), never by guessing inside bytes.
- CLAP plugins can expose their real parameters and be re-synthesised in tests through the
  synthetic MIT-licensed test plugin under `tests/native/ClapTestPlugin`.
- A future VST3 helper would be an out-of-process program, not a linked SDK.
