# Local tools

Scripts for a development computer. They need Node 24 and the .NET SDK, and use no packages. Run them from anywhere in the repository. What they write goes to `artifacts/`, which Git ignores.

| Command | What it does |
|---|---|
| `node tools/start-local.mjs` | Starts the database, the Api, the Worker and both sites, in order, then returns |
| `node tools/stop-local.mjs` | Stops what `start-local` started, and nothing else. The data stays |
| `node tools/list-database-updates.mjs --since=<last release>` | Writes the SQL of the new database updates, one file per module, for review |
| `node tools/release-review.mjs` | Every check before a pull request, ending in one table |
| `node tools/walk-pages.mjs` (in `tests/e2e`) | Pictures and accessibility of pages at several widths |
| `node tools/compare-pictures.mjs before after` (in `tests/e2e`) | Where two walks differ |

Their own tests: `node --test "tools/tests/*.test.mjs"` (also in CI).

## start-local and stop-local

- Customer site http://localhost:4200, admin site http://localhost:4201, Api http://localhost:5080. Both sites' **Sign in** buttons use the local test people (CLAUDE.md).
- `--only=customer-web` starts that and what it needs (database, Api). The names are `db`, `api`, `worker`, `customer-web` and `admin-web`. Without the Worker, bookings are not charged and no notices are sent.
- `--migrate` applies the repository's database updates to the local database first.
- Everything together needs about 5 GB of free memory. It starts nothing when too little is free; `--force` starts anyway. It starts nothing either when a port is in use, and never stops the program that uses it.
- If one part does not start, the parts already started are stopped. Logs are in `artifacts/local/logs`.

### The local database

A SQL Server container named `tb-dev-sql`, in WSL on Windows, with the database `TravelBookingDev`. Set `TB_LOCAL_SQL_CONTAINER` and `TB_LOCAL_DATABASE` to use others. Its password is read from the container when needed; it is never printed or written to a file. To create one, in WSL:

```
docker run -d --name tb-dev-sql -p 14334:1433 -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=$(openssl rand -hex 16)Aa1!" mcr.microsoft.com/mssql/server:2022-latest
```

Then run `start-local` with `--migrate`, which also creates the database.

## list-database-updates

It connects to no database and applies nothing. Without `--since` it writes everything a new database needs. It points out statements that remove data, and stops when a released update is missing or a new one is dated before a released one. The mock payment provider's updates are left out. Applying them: `docs/runbooks/database-go-live.md`.

## release-review

Changed and forbidden files, secrets in the change, package audits, formats, builds, unit tests, the full backend suite (in WSL on Windows) and the browser journeys, against `main` or `--base=<branch>`. `NOT RUN` counts as not passed. It never commits, pushes or merges. The browser journeys use the database `TravelBookingE2E` in the same container, or `E2E_FLIGHTS_DB` when set. Claude runs it through the `release-review` skill.

## walk-pages

For looking at a design change on the running sites; it replaces no test.

```
node tools/walk-pages.mjs --out=before
node tools/walk-pages.mjs --site=admin --signed-in --widths=1440 home
```

Name pages without the first slash (`trips`, `legal/terms`), and the first page `home`. Pictures are in `tests/e2e/test-results/walk`, which every `playwright test` run empties.
