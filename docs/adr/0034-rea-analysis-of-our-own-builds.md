# 0034. REA for analysing our own builds, and how competitor research is done

- **Status:** Accepted (2026-10-18). The product owner approved the scope below, including the rule against analysing third-party applications.
- **Date:** 2026-10-18
- **Deciders:** Product owner; engineering lead
- **Related:** `.claude/rules/architecture.md` (new MCP servers need an ADR), `.claude/rules/security.md` (no production access from tooling), ADR 0009 (frontend), ADR 0033 (design agents), `docs/architecture/design-system.md`, [`product/competitive-gap-flights-hotels.md`](../product/competitive-gap-flights-hotels.md)

## Context
- **The tool:** REA (`rea-agents`, an npm CLI and MCP server) is installed on the developer machine and registered with Claude Code. It is a reverse-engineering toolkit: binaries, mobile apps, firmware and debuggers, plus tools for web bundles, pages, network captures and screenshots.
- **The ask:** the product owner wants the flights and hotels journeys to feel as familiar as a large online travel agency such as MakeMyTrip, and a list of the features where we fall behind.
- **The first proposal was to point REA at MakeMyTrip.** That means extracting another company's code, bundles and traffic. Travel sites' terms of use usually prohibit reverse engineering and automated scraping, so we would be building our process on a likely breach. It would also give us their implementation, which we cannot use, instead of the feature list we need.
- **The design brief already settles the look:** `design-system.md` says we borrow nobody's brand, logo or trade dress, and that references are for interaction patterns, not looks.

## Decision
**1. REA is a local developer tool for our own builds only.**

| Allowed targets | Never |
|---|---|
| `customer-web` and `admin-web` on the dev server, their production builds served locally, and Staging | Any third-party website, app, API or bundle, competitors and suppliers included |
| The Api and Worker running locally in Development | Production, or any environment holding real customer data |

**2. The uses we adopt** are the web tools, against those targets:
- **Bundle checks:** `analyze_web_bundle`, `compare_source_to_bundle`, `export_web_scripts`. They confirm that no secrets, internal hosts or admin-only code reach a browser bundle (rules 8 and 11), next to `check:admin-web-csp` and `check:app-boundaries`.
- **Journey capture:** `capture_browser_scenario`, `inspect_web_network_capture`, `observe_web_session`. They confirm that the browser calls only our `/api` (and Stripe.js, when it is used), and that no PII appears in URLs, query strings or console output.
- **Visual regression during the UI work:** `capture_web_screenshot`, `compare_web_screenshots`. Before-and-after screenshots per batch, so a restyle cannot silently drop a control or a state.

The binary, mobile, firmware, debugger and Frida tools are out of scope.

**3. Data handling.**
- **Captures stay local.** They go to the session scratch directory and are never committed. Screenshots may be attached to a PR only if they show synthetic data.
- **Test data only:** the synthetic travellers and test payment methods of the mock providers, never real people or cards.

**4. Not a project dependency.**
- **Nothing in the repository:** no entry in `package.json`, no CI step and no script that needs REA.
- **Optional:** each developer installs it themselves. A finding that should be enforced becomes an ordinary test or check in the repository, with no REA dependency.

**5. Competitor research is done by browsing.**
- **By hand:** a person uses the competitor's public site as an ordinary customer and notes features, steps and states, or Claude drafts from public knowledge for that person to confirm.
- **No automated tools:** no REA, scrapers or automated browsing against the competitor.
- **The output is a feature list,** kept in [`product/competitive-gap-flights-hotels.md`](../product/competitive-gap-flights-hotels.md). It holds no copied code, assets, text or styles.
- **We adopt interaction patterns,** within our own design system. Brand, colours, logo and visual identity are never copied.

## Consequences
**Positive**
- **Three checks our tests do not cover today:** bundle contents, the browser's network footprint, and visual diffs across a restyle.
- **No legal exposure:** our competitive research does not depend on breaching a competitor's terms.
- **Nothing to maintain in CI:** it adds no dependency or pipeline step.

**Negative / trade-offs**
- **Manual and per developer:** results are not reproducible in CI until a finding is turned into a repository check.
- **A powerful tool on the machine:** it could still be pointed at a forbidden target. This ADR and the Claude session rules are the control, not a technical restriction.
- **The competitor list costs time:** it needs a manual walkthrough to confirm it.

**Follow-ups**
- After the first bundle check, decide whether a "no secrets in the bundle" check belongs in `npm run` scripts without REA.
- Run before-and-after screenshots on each UI batch in the competitive-gap plan.

## Alternatives considered
| Option | Why not chosen |
|---|---|
| REA against MakeMyTrip | Likely breach of its terms of use (reverse engineering, scraping); yields their code rather than a feature list; risks copying their trade dress |
| Clone MakeMyTrip's look | Trade-dress and passing-off risk; conflicts with `design-system.md`; we would lose our own identity |
| Add REA to the repository and CI | A large reverse-engineering toolkit as a build dependency for three checks; repository-native checks are simpler once a need is proven |
| Do not use REA at all | Loses cheap bundle, network and visual checks while the UI changes substantially |
