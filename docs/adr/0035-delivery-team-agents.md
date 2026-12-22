# 0035. Delivery team agents: solution architect and QA engineer

- **Status:** Accepted (2026-12-22). The product owner asked for the work to run like a professional delivery team (architecture, solution design, development, code review, testing).
- **Date:** 2026-12-22
- **Deciders:** Product owner; engineering lead
- **Related:** `.claude/rules/architecture.md` (new agents need an ADR), ADR 0033, memory rule on one full validation per PR

## Context
The repository has three read-only reviewers (`architecture-reviewer`, `booking-flow-reviewer`, `security-reviewer`) and the design-phase agents (ADR 0033). Two roles had no agent:
- **Solution design** before coding: the batch's design, acceptance criteria and test list were left to the main session each time.
- **Testing:** coverage against the failure-scenario catalog and the final validation were done ad hoc, which led to repeated test runs.

## Decision
We add two agents in `.claude/agents/`:

| Agent | When | Tools |
|---|---|---|
| `solution-architect` | Once at the start of each functional batch: design, acceptance criteria, test list | Read, Grep, Glob |
| `qa-engineer` | Once at the end of each batch: coverage check, then the single final validation | Read, Grep, Glob, Bash |

The delivery loop per batch is: design (`solution-architect`), implementation and targeted tests (main session), review (only the reviewers the diff needs, once each), fixes, final validation (`qa-engineer`), one PR.

- **Development stays in the main session.** A separate developer agent would start without the session's context, cost more and still need integration.
- **Code review** stays with the three existing reviewers and the built-in code review; no new reviewer.
- **Advice and validation only:** neither agent edits source files, commits or merges. `qa-engineer` uses Bash only for the build and test commands it is given.

## Consequences
**Positive**
- A written design before code, and one authoritative validation per PR.
- Fewer repeated test runs and reviews.

**Negative / trade-offs**
- Two more agent definitions to maintain.
- One more agent with Bash, limited by its instructions only.

## Alternatives considered
| Option | Why not chosen |
|---|---|
| A developer agent per batch | Loses session context; the main session must integrate and verify anyway |
| A fourth code reviewer | Overlaps the existing reviewers and the built-in code review |
