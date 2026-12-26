# ADR 0007 — Project licence: Apache-2.0, open source with DCO sign-off

- Status: Accepted
- Date: 2026-12-26
- Related: [implementation_plan.md](../../implementation_plan.md), [AGENTS.md](../../AGENTS.md), [CONTRIBUTING.md](../../CONTRIBUTING.md), [docs/SECURITY.md](../SECURITY.md)

## Context

`dawmerge` asks a studio to run a binary inside a repository that holds unreleased masters. The tool
copies the project files it compares into a state directory and, when explicitly enabled, loads
allowlisted CLAP plugins in a child process. Every decision so far has been made to make that trust
auditable: zero network code (guard-tested), no runtime NuGet packages, permissive licences only,
synthetic fixtures only, an offline report with `default-src 'none'`, and a recorded security review.

A closed or paid binary contradicts that posture. An IT reviewer can only approve "nothing leaves
this machine" by reading the source, and a licence key plus an EULA adds procurement friction to a
tool whose buyer is one engineer with a merge conflict. The maintenance cost also sits in the
formats, not in the code: `.als`, `.rpp` and `.dawproject` change with every DAW release, and a paid
product turns each of those changes into a promise to a paying customer.

The alternatives were considered and rejected:

- **Proprietary / per-seat licence** — no distribution, no external contributions, format churn
  stays on one person, and the trust argument has to be taken on faith.
- **Source-available with restrictions (BSL, Elastic License, PolyForm)** — not OSI-approved and in
  conflict with the project's own "permissive licences only" invariant. A merge driver has to be
  unambiguously usable inside commercial pipelines.
- **Copyleft** — unusable by studios whose pipeline is not GPL-compatible, and incompatible with the
  permissive-only rule.
- **Dual licence (Apache-2.0 + commercial)** — only works with a CLA, which deters the drive-by
  contributions this project depends on, and there is no evidence yet of buyers for a licence key.

## Decision

- The repository is licensed under the **Apache License, Version 2.0** (`LICENSE`), including the
  documentation and plans. `NOTICE` carries the project attribution; third-party components stay in
  `THIRD_PARTY_NOTICES.md`.
- Contributions are accepted under the same licence with **Developer Certificate of Origin 1.1
  sign-off** (`git commit -s`), documented in `CONTRIBUTING.md` and enforced by a CI job. There is no
  CLA, so no single party can relicense the project away from Apache-2.0.
- Commercial value comes from **paid integration and support work plus sponsorship**, not from a
  licence key, a seat count, or a closed "pro" edition of the merge path.
- The licence is guarded: `Guards/LicenceGuardTests.cs` fails if `LICENSE` is missing, stops being
  Apache-2.0, or gains a copyleft/source-available marker, and if `NOTICE`, `CONTRIBUTING.md`,
  `.github/FUNDING.yml` or this ADR disappear.
- The Apache-2.0 patent grant is deliberate: it removes the "did a contributor patent this?" question
  for teams that embed the tool in a pipeline.

## Consequences

- Anyone may fork, embed or resell the tool, including a DAW vendor. The Apache-2.0 choice is
  effectively irreversible, so the "sell the codebase or an exclusive licence later" option is closed
  by design.
- Supporters are funded through sponsorship and consulting: no licence administration, no code
  signing procurement and no invoicing in the critical path.
- Format breakage is a community-maintained asset rather than a liability: a studio that needs a
  Live 13 fix can send a patch, and the conformance suite makes that patch reviewable.
- Apache-2.0 section 5 is the whole contribution agreement, so no CLA signature stands between a
  first-time contributor and a merged pull request.
