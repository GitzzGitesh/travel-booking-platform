---
name: release-review
description: Full check of a finished branch before its pull request - runs every automated check (changed and forbidden files, secrets, package audit, formats, builds, unit, database and browser tests) with one script, then the production-review checklist, and ends in one pass/fail report. Use before opening a pull request or when asked whether a branch is ready. It reports only and never commits, pushes or merges.
---

# Release review

Extends `production-review`: the script proves what a machine can prove, and that checklist covers the rest.

## 1. Run the checks
Once per pull request, when the change is finished:

```
node tools/release-review.mjs
```

- Run it in the background: it takes about 15 minutes, mostly the backend suite. Do not build, test or start the sites meanwhile.
- During development, run the targeted tests instead. `--quick` leaves out the backend suite and the browser journeys, so it never passes as a whole.
- The table, and a list of areas to look at, are in `artifacts/release-review/report.md`, with one log per check.

## 2. Handle the result
- `FAIL`: read the log, fix the cause, and rerun only that check and its neighbours (efficiency rules in CLAUDE.md). Never skip or weaken a test.
- `NOT RUN` is not a pass. Say which check did not run, and why.
- A failure that the change did not cause is still reported, with the evidence.
- Skipped tests are in the counts: name them (today, those that need sandbox credentials).

## 3. Review by hand
Follow `.claude/skills/production-review/SKILL.md` for the same change, starting with the areas the script listed. For database updates, read the SQL of `node tools/list-database-updates.mjs --since=main`.

## 4. Report
1. The checks that failed or did not run, or one line when all passed. The full table stays in `report.md`.
2. The `production-review` output: verdict, blockers, follow-ups, not verified. The verdict is never "Ready" while a check is `FAIL` or `NOT RUN`.

Stop there. Committing, pushing, opening the pull request and merging each need the user's own go-ahead.
