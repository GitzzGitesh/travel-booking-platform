// The rules of the release review. Pure: tested in tools/tests.

/** Files no pull request may hold (CLAUDE.md, .claude/rules/security.md). */
const forbidden = [
  { pattern: /(^|\/)angular\.json$/, why: 'kept local' },
  { pattern: /^\.claude\/settings(\.local)?\.json$/, why: 'kept local' },
  { pattern: /^ref\//, why: 'design pictures, kept local' },
  { pattern: /(^|\/)\.env(\.(?!example$).*)?$/, why: 'may hold secrets' },
  { pattern: /\.(pfx|p12|pem|key)$/i, why: 'key file' },
  { pattern: /(^|\/)secrets\.json$/, why: 'secrets' },
];

export const forbiddenFiles = (files) =>
  files.flatMap((file) => forbidden.filter(({ pattern }) => pattern.test(file)).slice(0, 1).map(({ why }) => `${file} (${why})`));

/** What the reviewer must look at by hand, from the changed paths. */
export function attention(files) {
  const areas = [
    ['Database updates (review the SQL: node tools/list-database-updates.mjs --since=main)', /\/Migrations\/\d{14}_\w+(?<!\.Designer)\.cs$/],
    ['API contract', /openapi\.[\w-]+\.json$/],
    ['Bookings, payments, prices', /\/(Orders|Payments|Pricing|Flights|Hotels)\/|\/Integrations\//],
    ['Sign-in, access, personal data', /\/(Access|Customers)\/|Auth|RateLimit|Security/],
    ['Settings', /appsettings[\w.]*\.json$/],
    ['Packages', /(Directory\.Packages\.props|package(-lock)?\.json|\.csproj)$/],
    ['CI', /^\.github\//],
  ];
  return areas
    .map(([title, pattern]) => ({ title, files: files.filter((file) => pattern.test(file) && !file.startsWith('tests/')) }))
    .filter((area) => area.files.length > 0);
}

/** The added lines of a unified diff, by file. */
export function addedLines(diff) {
  const added = new Map();
  let file;
  for (const line of diff.split('\n')) {
    if (line.startsWith('+++ ')) {
      file = line.startsWith('+++ b/') ? line.slice('+++ b/'.length).trimEnd() : undefined;
    } else if (file && line.startsWith('+')) {
      added.set(file, `${added.get(file) ?? ''}${line.slice(1)}\n`);
    }
  }
  return added;
}

/** The test counts a runner printed, as one short text, or ''. Colours are ignored; `dotnet test` may speak French. */
export function testCounts(output) {
  const text = output.replace(/\u001b\[[0-9;]*m/g, '');
  const last = (pattern) => [...text.matchAll(pattern)].at(-1)?.[1];
  const counts = [
    ['passed', last(/^\s*(?:succeeded|réussi\S*|opération réussie)\s*:\s*(\d+)/gim) ?? last(/^\s*Tests\s.*?(\d+) passed/gm) ?? last(/^\s*(\d+) passed/gm)],
    ['failed', last(/^\s*(?:failed|échec|échoué\S*|a échoué)\s*:\s*(\d+)/gim) ?? last(/^\s*Tests\s.*?(\d+) failed/gm) ?? last(/^\s*(\d+) failed/gm)],
    ['skipped', last(/^\s*(?:skipped|ignoré\S*)\s*:\s*(\d+)/gim) ?? last(/^\s*Tests\s.*?(\d+) skipped/gm) ?? last(/^\s*(\d+) skipped/gm)],
  ];
  return counts.filter(([name, count]) => count && (name === 'passed' || count !== '0')).map(([name, count]) => `${count} ${name}`).join(', ');
}

/** The result table. A check that did not run counts as not passed. */
export function report(results) {
  const rows = results.map(({ name, status, seconds, note }) => `| ${name} | ${status} | ${seconds === undefined ? '' : `${seconds} s`} | ${note ?? ''} |`);
  const open = results.filter(({ status }) => status !== 'PASS').length;
  return [
    '| Check | Result | Time | Note |', '|---|---|---|---|', ...rows, '',
    open === 0 ? 'All checks passed.' : `NOT READY: ${open} check(s) failed or did not run.`,
  ].join('\n');
}
