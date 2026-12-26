# CLAP headers (vendored, MIT)

Pinned subset of the [CLAP](https://github.com/free-audio/clap) 1.2.6 C headers (MIT, see `LICENSE`).
Only the ABI surface dawmerge mirrors and uses is vendored: entry, plugin factory, plugin, host,
state, params, events, streams, process and audio buffers. The transport event layout is
forward-declared (reserved for the render probe), and the non-mirrored extension headers are
included with the upstream ABI shapes.

`dawmerge` never links a CLAP SDK; plugins are only ever loaded by the isolated probe worker
through the C ABI. Recorded in `THIRD_PARTY_NOTICES.md`.
