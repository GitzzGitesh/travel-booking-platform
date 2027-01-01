/**
 * One flight search before the tests (Playwright has started the servers by now). A fresh Api compiles, builds its
 * models and opens its first database connection on the first search, which can take longer than a test waits for
 * results; customers meet a running Api. No assertion here: a search that fails is reported by the tests that need it.
 */
export default async function warmUp(): Promise<void> {
  if (!process.env['E2E_FLIGHTS_DB']) {
    return;
  }
  const departure = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
  await fetch('http://localhost:5099/api/v1/flights/searches', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ origin: 'LHR', destination: 'JFK', departureDate: departure }),
    signal: AbortSignal.timeout(30_000),
  }).catch(() => undefined);
}
