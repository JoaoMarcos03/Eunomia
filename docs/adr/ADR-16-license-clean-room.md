# ADR-16: License and clean room

- **Status:** Decided (16 Dec 2026), closing question 1 of section 20.3
- **Origin:** section 29 of the specification (`docs/spec/specification.md`). This file transcribes the table row, so that every decision has its own ADR (section 22)
- **Review when:** A closed Enterprise edition is about to ship, or a dependency changes to a license that is not compatible with GPL-3.0

## Options

Proprietary clean room, GPL with reuse, open core

## Decision

**Open core, with the core under GPL-3.0** (SPDX `GPL-3.0-only`; text in `LICENSE`). Copyright is held by the author, João Marcos.

- **Clean room kept.** No code is copied from HeidiSQL (GPL-2.0-only, which cannot be combined with GPL-3.0 code anyway) and the Icons8 icons are not used. Behaviour comes from the specification, as before.
- **Contributions under a CLA.** External contributions are accepted only with a Contributor License Agreement that grants the author the right to relicense them. This keeps a closed-source Enterprise edition possible next to the GPL core.
- **`-only`, not `-or-later`.** With the copyright held by the author (through the CLA), relicensing stays possible without the "or any later version" clause; `-only` avoids accepting in advance the terms of a future GPL version nobody has read yet.
- **Dependencies.** Every NuGet package that ships with the application has a license compatible with GPL-3.0 (MIT, BSD, Apache-2.0 or similar permissive terms, checked on 16 Dec 2026). New packages must be too (`CONTRIBUTING.md`, section 10).

## Reason

GPL-3.0 makes the source openly usable (and the repository publishable, roadmap 1.7) while stopping closed forks of the core; the CLA keeps the author's option of a paid Enterprise edition, which the spec's revenue goal (section 3, question 1) asks for. The clean room keeps the codebase free of HeidiSQL's copyright, which open core with a closed edition needs.

## Trade-offs

A clean room costs process. A CLA discourages some contributors. A closed edition can only include code the author holds the rights to.

## Risk

Contamination by copying (HeidiSQL code, or contributions without a CLA). A future dependency under a GPL-incompatible license (for example GPL-2.0-only or a proprietary SDK).

## Affected requirements

To be linked to the REQ/FAM/TR IDs (section 22 convention) when the roadmap phase that implements this decision starts. Section 29 does not provide that mapping.
