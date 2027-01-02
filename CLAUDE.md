# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

Global travel booking platform: customers search, book, and pay for flights and hotels, manage bookings and travellers, receive tickets/vouchers, cancel, and track refunds. An Admin/Operations portal covers customers, bookings, payments, refunds, providers, pricing/markups, promotions, reports, audit, and users/roles/permissions. B2B/agent features may come later.

**Current phase: see `docs/progress.md`.** Phase 3 (first vertical slice, flights) is in progress. The Flights module (search, selection, revalidation, supplier booking port), the Orders module foundation, and a provider-neutral payment port with a deterministic mock (Payments module) exist. Q1 is answered for flights (we are merchant of record), and ADR 0005 is accepted for flights. There is no real supplier (Q6), no accepted payment ADR (0006), and no market or hosting decision (Q2). Check `docs/progress.md` for the current phase and story before starting any work. **Do not scaffold apps, add dependencies, create migrations, or write business code unless the current story explicitly says so.**

## Commands

Backend (.NET 10 SDK pinned in `global.json`; tests run on Microsoft.Testing.Platform, xUnit v3):
- Build: `dotnet build TravelBooking.slnx` (warnings are errors)
- All tests: `dotnet test --solution TravelBooking.slnx`
- One project: `dotnet test --project tests/backend/ArchitectureTests`
- Single test: `dotnet test --project tests/backend/Api.IntegrationTests -- --filter-method "*One_way_search_returns_priced_offers_with_local_times"`
- Format check: `dotnet format TravelBooking.slnx --verify-no-changes`
- Run the Worker (background jobs: outbox, payment reconciliation and capture, order expiry, booking reconciliation, personal-data purge, expired-selection and processed-message cleanup (ADR 0060), customer notices with the travel documents attached (ADR 0053), hold-expiry watch): `dotnet run --project src/backend/Hosts/Worker`, with the same connection strings as the Api. Outside Development both hosts also need `Orders:TripDocuments:Issuer` (legal name, address, email; Q30)
- Run the Api: `dotnet run --project src/backend/Hosts/Api` (Development, http://localhost:5080; OpenAPI at `/openapi/v1.json`, served in Development only). Telemetry (ADR 0031) is exported only when `OTEL_EXPORTER_OTLP_ENDPOINT` (for example, the local Aspire dashboard) or `APPLICATIONINSIGHTS_CONNECTION_STRING` is set; see `docs/architecture/observability.md`
- API contract: `src/backend/Hosts/Api/openapi.v1.json` (customer) and `openapi.admin-v1.json` (staff, ADR 0023) are enforced by `OpenApiContractTests`. After reviewing an intended contract change, regenerate it with `UPDATE_OPENAPI_SNAPSHOT=1 dotnet test --project tests/backend/Api.IntegrationTests` and commit it.
- Database (SQL Server, one schema per module): the Orders module owns schema `orders` (connection string `Orders`; migrations as for Flights with `--project`/`--startup-project src/backend/Modules/Orders/Modules.Orders`). The Access module owns schema `access` (connection string `Access`; likewise with `src/backend/Modules/Access/Modules.Access`; staff tokens: `Authentication:Staff:Authority`/`Audience`/`RequiredScope` from user-secrets or Key Vault only; roles granted by `Access:RoleAssignments`, ADR 0022). The Customers module owns schema `customers` (connection string `Customers`; likewise with `src/backend/Modules/Customers/Modules.Customers`; customer tokens: `Authentication:Customers:Authority`/`Audience`, tenant values from user-secrets or Key Vault only; travel-document key `Customers:DocumentEncryption:ActiveKeyId`/`Keys:{id}` from user-secrets or Key Vault only, retention `Customers:Retention`, ADR 0020). The Notifications module owns schema `notifications` (connection string `Notifications`, Worker only; migrations likewise with `src/backend/Modules/Notifications/Modules.Notifications`; ADR 0024). The Payments module owns schema `payments` (connection string `Payments`; likewise with `src/backend/Modules/Payments/Modules.Payments`). The mock payment provider (Development and Staging only) keeps its payments in schema `paymentsmock` in the Payments database, so the Api and the Worker share them (ADR 0032; migrations likewise with `src/backend/Integrations/Payments/Integrations.Payments.Mock` and `--output-dir Persistence/Migrations`; apply them to Development and Staging databases only; `Integrations:Payments:Mock:State=InProcess` keeps them in one process instead). The Hotels module owns schema `hotels` (connection string `Hotels`; likewise with `src/backend/Modules/Hotels/Modules.Hotels`; ADR 0030). The Pricing module owns schema `pricing` (connection string `Pricing`; migrations likewise with `src/backend/Modules/Pricing/Modules.Pricing`; ADR 0038). The Flights module owns schema `flights` (connection string `Flights`, set with user-secrets locally). Migrations use the local tool (`dotnet tool restore`): `dotnet ef migrations add <Name> --project src/backend/Modules/Flights/Modules.Flights --startup-project src/backend/Modules/Flights/Modules.Flights --output-dir Infrastructure/Migrations`, then review `dotnet ef migrations script`. Migrations are never applied at startup.
- Database-backed tests (`Modules.Flights.IntegrationTests`, and the `SqlApiFactory` classes in `Api.IntegrationTests`: selection, revalidation, supplier booking, order creation, payments and background processing) use Testcontainers and need Docker. If Docker is only reachable inside WSL, run them there with a separate output path: `dotnet test --project tests/backend/<Project> --artifacts-path /tmp/tb-artifacts`.

Frontend (run in `src/frontend`):
- Install: `npm ci`
- Build: `npx ng build customer-web` (SSR + prerender) / `npx ng build admin-web` (SPA), then `npm run check:admin-web-csp` and `npm run check:no-development-sign-in` (the local test sign-in is in neither production build); `npm run check:app-boundaries` (apps never import each other); `npm run check:format` (Prettier, enforced in CI)
- Unit tests (Vitest): `npx ng test customer-web --watch=false` / `npx ng test admin-web --watch=false`
- Dev server: `npx ng serve customer-web` / `npx ng serve admin-web`. Both proxy `/api` to the Api on http://localhost:5080 (each app's `proxy.conf.json`), so run the Api too. Locally, without the Entra tenants, both apps sign in with the Api's Development-only identities (ADR 0023, ADR 0028): run the Api in Development with `Authentication__CustomerSession__DevelopmentSignIn=true` and `Authentication__StaffSession__DevelopmentSignIn=true` (environment variables or user-secrets, never appsettings), and give the local test staff member a role with `Access__RoleAssignments__0__ObjectId=0c0de000-0000-4000-8000-0000000000a1` and `Access__RoleAssignments__0__Roles__0=Operations`. Then the apps' own **Sign in** buttons (dev server builds only) sign in as the local test customer (`0c0de000-0000-4000-8000-00000000c001`) or staff member. For maker-checker steps (refund approval), admin-web's **Sign in as the second local staff member** uses `0c0de000-0000-4000-8000-0000000000a2`: give it `Access__RoleAssignments__1__ObjectId=0c0de000-0000-4000-8000-0000000000a2` and `Access__RoleAssignments__1__Roles__0=Finance`. Production builds and every other environment use the tenants only; see `docs/runbooks/staff-access.md`.
- API clients: `npm run generate:api-client` after a contract snapshot changes (commit the result). It generates `api-client` (customer) and `admin-api-client` (staff, admin-web only). `npm run check:api-client` type-checks both (ADR 0013)

CI (`.github/workflows/ci.yml`, `codeql.yml`) runs these same backend and frontend steps (including the API-client drift check), an oasdiff breaking-change check on PRs, a gitleaks history scan, and CodeQL on every PR and push to `main`.

E2E and accessibility (`tests/e2e`, Playwright + axe-core, against the production builds; Playwright also starts the Api, and with a database the Worker, with `dotnet run` in Development): build both apps first, then in `tests/e2e`: `npm ci`, `npx playwright install chromium` (once), `npx playwright test` (`--project admin-web` for one app).

Database-backed E2E journeys (flight search, offer selection, the customer flight and hotel booking journeys, the admin-web operations journey) need `E2E_FLIGHTS_DB`: a connection string to a local SQL Server with the Flights, Orders, Access, Payments, Customers, Hotels, Pricing and Notifications migrations, and the mock payment provider's (`Integrations.Payments.Mock`), applied (`dotnet ef database update ... --connection "$E2E_FLIGHTS_DB"`, local databases only). Without it they are skipped locally and fail in CI, which provisions its own. The E2E Api listens on 5099, never the dev port 5080. If SQL Server runs in WSL, connect via the WSL address (`wsl hostname -I`), not `localhost`.

Local tools (`tools/README.md`, Node only): `node tools/start-local.mjs` and `node tools/stop-local.mjs` (database, Api, Worker and both sites; `--only=customer-web` for less), `node tools/list-database-updates.mjs --since=<last release>` (SQL to review, applies nothing), `node tools/release-review.mjs` (every check before a pull request), `walk-pages.mjs` and `compare-pictures.mjs` in `tests/e2e/tools`. Their tests: `node --test "tools/tests/*.test.mjs"`.

Not yet available: Aspire AppHost run (deferred; see `docs/progress.md`, chunk 4b).

Also:
- Test the secret-guard hook: `echo '{"tool_name":"Write","tool_input":{"file_path":"x.txt","content":"hello"}}' | node .claude/hooks/guard-secrets.mjs` (exit 0 = allowed, 2 = blocked)

## Target architecture (defined by the ADRs in `docs/adr/`; each ADR states its own status, Proposed or Accepted)

- **Backend**: ASP.NET Core on .NET 10, **modular monolith**. Two hosts from one codebase: `Api` and `Worker` (outbox dispatch, webhooks, reconciliation, expiry jobs). Each module = `Modules.X` (Domain/Application/Infrastructure *folders*) + `Modules.X.Contracts` (the only thing other modules may reference). Boundaries are enforced by architecture tests. See ADR 0002 and 0007.
- **Suppliers**: `IFlightProvider`, `IHotelProvider`, `IPaymentProvider` ports live in the core; each supplier is a separate `Integrations.*` project mapping supplier DTOs to domain types (anti-corruption layer). Deterministic, scenario-driven mock providers come first. See ADR 0004 and `docs/architecture/provider-integration.md`.
- **Booking**: an `Order` aggregate holds `OrderItems` (flight/hotel bookings); payments attach to the Order. Flow is **authorize → book → capture** (void on failure); unknown supplier outcomes go to `PendingConfirmation` and are resolved by reconciliation, never by resubmission. See ADR 0005 and `docs/architecture/booking-lifecycle.md`.
- **Payments**: Stripe (Payment Intents, manual capture, Elements, so card data never reaches our servers) behind `IPaymentProvider`, plus a mock. See ADR 0006 and `docs/architecture/payment-lifecycle.md`.
- **Data**: SQL Server / Azure SQL with EF Core, one schema per module, SQL transactional outbox, and no message broker. HybridCache, with Redis added later as L2.
- **Frontend**: one Angular workspace with `customer-web` (SSR) and `admin-web` (SPA), consuming only the OpenAPI-generated client. See ADR 0009.
- **Identity**: external IdP (Entra External ID for customers, Entra ID for staff). Permission-based authorization lives in the app. See ADR 0008.

## Non-negotiables (details in `.claude/rules/`)

1. Never bypass module boundaries. Cross-module access goes only through `*.Contracts`, and no module touches another module's tables.
2. Supplier/provider DTOs never leave `Integrations.*` projects.
3. Prices are computed and revalidated server-side from persisted offers. Client-sent prices are never trusted.
4. Booking, payment, and refund commands are idempotent (idempotency key + DB unique constraint).
5. Never blindly retry supplier booking/ticketing or payment writes. An unknown outcome means reconcile, not resubmit.
6. State changes go through explicit state machines and append to the booking timeline.
7. Raw card data (PAN/CVV) never touches our servers, logs, or test fixtures.
8. Secrets and provider credentials never go in Git, appsettings, or client code. Use Key Vault / user-secrets.
9. PII is classified, redacted in logs, and document numbers are encrypted at rest.
10. Every endpoint declares an authorization policy (deny by default). Admin actions are audited.
11. The frontend never calls travel suppliers directly.
12. Money = `decimal` + ISO-4217 currency. Instants are stored in UTC; supplier local times keep their IANA zone.

## Working agreement

- Before changing code, read the relevant ADRs in `docs/adr/`, the architecture docs, and `docs/quality/failure-scenarios.md`.
- **Do not silently change major architecture.** Raise concerns in this format and wait for a decision:
  ```
  ARCHITECTURE REVIEW
  Current assumption:
  Concern:
  Recommendation:
  Reason:
  Impact:
  Decision:
  ```
- Prefer the simplest design that is safe. New projects, hosts, infrastructure, libraries, cloud services, agents, or MCP servers require an ADR. The three read-only reviewer agents in `.claude/agents/` belong to the approved foundation and need no ADR unless their tools or authority change. The design-phase specialist agents are covered by ADR 0033.
- Stay within the story's scope. Do not modify unrelated files or reformat untouched code.
- **Verify before claiming.** Run the relevant build/tests and report the actual output. Never say "should work".
- Update `docs/progress.md`, and any affected docs/runbooks/ADRs, in the same change.
- Ask before adding dependencies, committing, or pushing.

## Token and time efficiency rules

1. Run only the tests affected by your change while working (single test file/class, or `--filter`). Before a PR, test the changed code and the functionality near it, never the full suite locally (product owner, 2027-01-02): CI runs everything on the PR. Merge the PR once every CI check is green. Never rerun a suite that already passed unless code changed after it.
2. If one test fails, debug that one test only. Do not rerun the full suite to check a fix; rerun the failing test plus its neighbours.
3. Do not re-read files you already read in this session. Do not re-verify things already verified. No repeated screenshots of unchanged pages.
4. Keep reports short: what changed, test result in one line, PR number, what needs my decision. No long tables unless I ask.
5. Batch small fixes together instead of one PR per tiny change. Ask me only for real decisions; for everything else use the existing pattern in the codebase and move on.
6. Before starting a big task, give a 3-line plan and estimate. If you are stuck on the same failure twice, stop and report instead of trying a third variation silently.
7. Prefer editing existing code over rewriting. No refactoring outside the agreed batch scope.
8. When a command is slow, run it once in background and continue other work; do not poll it repeatedly.

## Where things live

| Path | Purpose |
|---|---|
| `.claude/rules/` | Focused engineering rules. Global rules load always; path-scoped rules load with matching files |
| `.claude/skills/` | `travel-domain` (domain reference), `implement-story` (delivery workflow), `production-review` (change review checklist), `release-review` (every check before a pull request, then that checklist) |
| `.claude/agents/` | Read-only reviewers: `architecture-reviewer`, `security-reviewer`, `booking-flow-reviewer`; design-phase specialists (ADR 0033): `design-director`, `customer-experience-designer`, `admin-operations-designer`, `motion-designer`, `design-system-engineer` (read-only) and `ui-qa-specialist` (browser QA, Bash for agent-browser and frontend builds only) |
| `.claude/hooks/guard-secrets.mjs` | PreToolUse hook that blocks writing secrets or key files |
| `docs/requirements/` | Scope, non-functional requirements, glossary, open business questions |
| `docs/architecture/` | Overview, booking/payment lifecycles, provider integration, security, observability |
| `docs/adr/` | Architecture decisions (MADR-lite). Accepted ADRs are immutable; supersede them instead |
| `docs/quality/` | Testing strategy, failure-scenario catalog, known issues, definition of done |
| `docs/runbooks/` | Operational runbooks, written alongside the features they cover |
| `tools/` | Local scripts: start and stop, database update list, release review (`tools/README.md`) |

## Definition of Done (summary)

The change is within scope, the build is green, the relevant tests (including failure-path tests from the catalog) have been run with output shown, rules are respected, docs and `progress.md` are updated, and a reviewer agent or `production-review` has been run for booking, payment, security, or boundary-affecting changes. Full list: `docs/quality/definition-of-done.md`.

## Git

Trunk-based: short-lived `feat/…`, `fix/…`, `chore/…` branches, PRs into protected `main`, squash merge, Conventional Commits (`feat(orders): …`). See ADR 0012.
