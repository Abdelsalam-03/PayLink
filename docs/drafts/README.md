# Draft workspace — read before contributing

This folder is **not the final submission**. Each member works in their named draft files, then opens a PR. This separates concurrent edits and reduces merge conflicts.

- `user-stories/`: exactly four source drafts, seven stories per member, covering **FR-1 to FR-28**. Complete each story, its original priority, and Given/When/Then acceptance criteria. Member 2 consolidates all approved stories into `../requirements.md`.
- `prompt-log/`: one file per member for genuine AI interactions. Member 1 consolidates these into `../prompt-log.md`; Phase 1 needs at least five entries and two documented corrections.
- `shared/`: separate optional member-specific notes for ambiguities, proposed decisions, stakeholder/NFR input, and design review comments. Decisions must be agreed and reflected in final deliverables.

**Handoff:** Draft author -> PR -> teammate review -> merge -> final-document owner checks the merged draft -> consolidates -> PR for the final document. Do not treat a draft file as completed requirements, and do not copy unchecked AI output into final documentation.

**Final design ownership:** Member 3 owns use-case/domain-class/database-ER diagrams. Member 4 owns payment-state/pay-bill/refund sequence diagrams. Final diagram source files belong in `../design/`, not in the draft folder.
