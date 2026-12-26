# Step 2 — Native lossless layer

**Depends on:** [01](01-core-model-contracts-config-state.md) · **Unlocks:** 3, 4, 5, 8, 11, 14 · **Master plan:** [../implementation_plan.md](../implementation_plan.md)

## Goal

Byte-faithful native document primitives for the v1 containers — XML (`.als`, `project.xml`), REAPER chunks (`.rpp`), ZIP (`.dawproject`) — plus compression/text codecs and atomic file IO. Unchanged input must round-trip **byte for byte**; edits are validated, non-overlapping text splices.

## Deliverables

- [ ] `LosslessXmlDocument` + parser + writer (spans, attribute order, entities, comments, CDATA, self-closing)
- [ ] `LosslessChunkDocument` + RPP tokenizer (chunks, structs, quoted/backtick params, spans)
- [ ] `ZipProjectDocument` + `DeterministicZipWriter`
- [ ] `GzipCodec`, `ZlibCodec`, `HexLinesCodec`, `Base64LinesCodec`, `Crc32`
- [ ] `AtomicFile`, `TempWorkspace`, `PathSafety`
- [ ] Round-trip and safety tests

## Files

```text
src/ConflictResolutionEngine.Native/
  Text/LosslessXmlDocument.cs XmlElementNode.cs XmlAttributeNode.cs LosslessXmlParser.cs XmlTextWriter.cs
  Text/LosslessChunkDocument.cs RppChunkNode.cs RppStructNode.cs LosslessChunkParser.cs
  Text/ZipProjectDocument.cs DeterministicZipWriter.cs
  Encoding/GzipCodec.cs ZlibCodec.cs HexLinesCodec.cs Base64LinesCodec.cs Crc32.cs
  Io/AtomicFile.cs TempWorkspace.cs PathSafety.cs
```

## Design

### XML (no `XDocument` — it loses spans and attribute order)

- `LosslessXmlParser.Parse(string text, string streamId) → LosslessXmlDocument`: hand-written scanner over UTF-16 indices. Nodes: `XmlElementNode` (`Name`, `Attributes`, `Children`, `Start`, `End` = index past `>`, `ContentStart`, `ContentEnd`, `IsSelfClosing`), `XmlAttributeNode` (`Name`, `Value` decoded, `RawValue`, `ValueStart`, `ValueLength`), plus raw text/CDATA/comment/PI nodes. Exactly one root element.
- Entities: decode `&amp; &lt; &gt; &quot; &apos; &#NN; &#xHH;`; unknown named entities → `FormatException` with offset. **Never resolve DTDs or external entities**; `<!DOCTYPE …>` is skipped as an opaque token and `<!ENTITY` is rejected.
- `FindByIndexPath("0/12/3")` — child-element indices from root (text/comments ignored). `TryGetAttributeSpan(element, name) → (ValueStart, ValueLength)`.
- `Apply(IReadOnlyList<TextSplice>)`: sort by `Start`, reject overlap / out-of-range / wrong stream id, return a new document. `Encode()` → UTF-8 without BOM.
- `XmlTextWriter.SerializeElement(node, indentUnit, baseIndent, newLine)`, `Reindent(rawXml, indentUnit, baseIndent, newLine)` (re-indents a donor subtree relative to its own minimum depth, never alters text nodes), `EscapeAttribute`, `EscapeText`.

### REAPER chunks

- Line grammar (BOM optional, `\n`/`\r\n` preserved through spans): `<TOKEN params…` opens a chunk (a trailing `<` or `+` on the header line belongs to the header and stays in `RawHeader`), `>` closes, `TOKEN params…` is a struct. Params: bare tokens, `"…"` quoted, `` `…` `` backtick-quoted (REAPER's embedded-quote escape), empty strings, numbers.
- `RppChunkNode(Token, HeaderParams, HeaderSpan, Children, Start, End, RawHeader)`; `RppStructNode(Token, Params, ParamSpans, Start, End, RawLine)`; unknown lines become `RppRawLineNode` (kept verbatim, never guessed). Unbalanced `>` or unterminated chunk → `FormatException` with line number.
- Every node keeps `RawLine`/`RawHeader`, so emitting with zero splices is exact. `FindByPath("0/3/1")`, `Apply(splices)`, `Encode()`.

### ZIP (DAWproject)

- `ZipProjectDocument.Decode(byte[] bytes, int maxEntries = 10_000, long maxTotalUncompressed = 2L<<30, long maxEntryUncompressed = 512L<<20)`: reads `ZipArchive`; rejects entry names that are rooted or contain `..`; normalises `\` to `/`; enforces caps (zip-bomb guard → `FormatException`). Entries: `ZipEntryDocument(Name, Text?, Bytes?, LastWriteTime, ExternalAttributes, IsText)`. `project.xml` is a text entry whose `LosslessXmlDocument` uses stream id `"zip:project.xml"`.
- `Apply(splices)` patches text streams and returns a new document. `Encode()` → `DeterministicZipWriter.Write(entries)`: original order, timestamps and external attributes preserved, no extra fields, seekable output (no data descriptors), UTF-8 names, `CompressionLevel.Optimal`; untouched binary entries written from their original uncompressed bytes. `ReplaceEntryBytes(name, bytes)` / `AddEntry(name, bytes)` support DAWproject plugin-state files (step 8).
- Byte identity holds for a no-op text stream; untouched binary entries are decompression-identical (the ZIP container itself is rebuilt by deflate, documented; the orchestrator's no-op fast path returns the original file before any re-encode).

### Codecs and IO

- `GzipCodec.TryReadHeader` → `GzipHeader(Flags, MTime, XFlags, OsByte, Extra?, FileName?, Comment?)`; `Decompress` via `GZipStream`; `Compress(payload, template)`: manual 10-byte header (ID `1F 8B`, CM 8, FLG 0, MTIME = template MTIME or 0, XFL 0, OS = template OS), raw deflate via `DeflateStream(CompressionLevel.Optimal)`, then `Crc32` + `ISIZE` (LE). Deterministic for a given runtime; tests assert run-to-run stability.
- `ZlibCodec.TryDecompress(span, out inflated, maxOut = 1 GiB)` validates CMF/FLG (`(cmf<<8|flg) % 31 == 0`, method 8) then `ZLibStream`; `TryCompress` for completeness.
- `HexLinesCodec.Decode(string)` / `Encode(byte[] data, int wrapChars = 48, string indent = "")` (upper-case hex, Live style); `Base64LinesCodec.Decode(IEnumerable<string>)` / `Encode(data, lineWidth, indent)`; whitespace ignored on decode, invalid characters throw `FormatException`.
- `AtomicFile.WriteAllBytes/WriteAllText` (UTF-8 no BOM): temp file `.<name>.dawmerge.tmp.<guid>` in the target directory → `File.Move(temp, path, overwrite: true)`, temp removed on failure. `TempWorkspace.Create(prefix)` → `IDisposable` directory under `Path.GetTempPath()/dawmerge/<prefix>-<guid>`. `PathSafety.EnsureUnder(root, candidate)` rejects rooted paths, `..`, and symlink escapes (checks `LinkTarget`).

## Tests (`tests/ConflictResolutionEngine.Tests/Native/`)

- `LosslessXmlRoundTripTests.cs` — no-op encode byte-identical for: declarations, single/double-quoted attributes, self-closing tags, comments, CDATA, mixed content, numeric entities, tabs/CRLF, `ProcessorState`-style hex blocks; splice overlap/bounds/wrong-stream throw; DOCTYPE/ENTITY rejected; `Reindent` keeps text.
- `LosslessChunkParserTests.cs` — nested `<TRACK>`/`<FXCHAIN>`/`<VST>`/`<ITEM>`; quoted and backtick params; trailing `<`/`+` headers; `ParamSpans` point at exact tokens; no-op encode byte-identical; unbalanced input errors carry line numbers.
- `ZipProjectDocumentTests.cs` — decode/encode preserves order, timestamps and binary entry bytes; traversal names rejected; caps enforced; `ReplaceEntryBytes`/`AddEntry` round-trip; `project.xml` splices apply.
- `GzipDeterminismTests.cs` — round-trip; double compress identical; template MTIME/OS preserved; FNAME/FEXTRA parsed; CRC mismatch throws.
- `CodecTests.cs` — hex/base64 with mixed whitespace; wrap widths; invalid chars throw; `Crc32` known vectors.
- `AtomicFileTests.cs` — failure cleans temp, overwrite works, no partial target.
- One deterministic pseudo-random round-trip test per parser (fixed seed, ~200 generated documents each).

## Gate

`dotnet build` / `dotnet test` as in step 0.

## Done when

- [ ] Every round-trip test proves byte-identity with zero splices
- [ ] `Native` contains no adapter-specific element names (only the `"zip:project.xml"` stream id constant)
- [ ] Caps and traversal checks are covered by tests

