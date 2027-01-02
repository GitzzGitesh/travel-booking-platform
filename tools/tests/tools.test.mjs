import assert from 'node:assert/strict';
import { test } from 'node:test';
import { memoryProblem, parseArguments, parts, withNeeds } from '../lib/local-parts.mjs';
import { migrationIds, newMigrations, riskyStatements } from '../lib/migrations.mjs';
import { addedLines, attention, forbiddenFiles, report, testCounts } from '../lib/review.mjs';
import { stopProcess } from '../lib/shared.mjs';

test('a part brings what it needs, in starting order', () => {
  assert.deepEqual(withNeeds(['customer-web']), ['db', 'api', 'customer-web']);
  assert.deepEqual(parseArguments([]).only, Object.keys(parts));
  assert.throws(() => withNeeds(['toString']), /Unknown part/);
  assert.throws(() => parseArguments(['--only=']), /names no part/);
  assert.throws(() => parseArguments(['--forse']), /Unknown option/);
});

test('too little free memory is refused, with both numbers', () => {
  assert.equal(memoryProblem(['db'], 1900), '');
  assert.match(memoryProblem(['db'], 1899), /1899 MB of memory is free and about 1900 MB/);
});

test('a process that does not carry our marker is never stopped', async () => {
  assert.equal(await stopProcess({ pid: process.pid, marker: 'some other program' }), 'not running');
});

test('new migrations follow the last released one; designer and snapshot files are not migrations', () => {
  const now = migrationIds(['20270102091337_B.cs', '20270102091337_B.Designer.cs', '20260101000000_A.cs', 'FlightsDbContextModelSnapshot.cs']);
  assert.deepEqual(now, ['20260101000000_A', '20270102091337_B']);
  assert.deepEqual(newMigrations(['20260101000000_A'], now), { added: ['20270102091337_B'], from: '20260101000000_A', problems: [] });
  assert.equal(newMigrations([], now).from, '0');
});

test('a migration the script would leave out is a problem', () => {
  assert.match(newMigrations(['20270102091337_B'], ['20260101000000_A', '20270102091337_B']).problems[0], /new but older/);
  assert.match(newMigrations(['20260101000000_A'], []).problems[0], /is gone/);
});

test('statements that remove data are pointed out', () => {
  assert.deepEqual(riskyStatements('CREATE TABLE x;\r\n  ALTER TABLE x DROP COLUMN y;'), ['ALTER TABLE x DROP COLUMN y;']);
});

test('local and secret files are forbidden, and look-alikes are not', () => {
  const bad = ['src/frontend/angular.json', '.claude/settings.json', 'ref/a.png', 'src/.env', '.env.local', 'a/key.pem'];
  assert.equal(forbiddenFiles(bad).length, bad.length);
  assert.deepEqual(forbiddenFiles(['.env.example', 'src/backend/Hosts/Api/appsettings.json', 'docs/ref/a.md', 'environment.ts']), []);
});

test('only added lines are scanned, under their file', () => {
  const diff = '--- a/x.cs\n+++ b/x.cs\n@@ -1 +1 @@\n-old\n+new\n--- a/gone.cs\n+++ /dev/null\n@@ -1 +0,0 @@\n-gone\n';
  assert.deepEqual([...addedLines(diff)], [['x.cs', 'new\n']]);
});

test('migrations and contracts ask for a look by hand', () => {
  const titles = attention(['src/backend/Modules/Flights/Modules.Flights/Infrastructure/Migrations/20270102091337_B.cs', 'docs/a.md']).map(({ title }) => title);
  assert.match(titles[0], /^Database updates/);
  assert.deepEqual(attention(['docs/a.md']), []);
});

test('counts are read from each runner', () => {
  assert.equal(testCounts('  total: 5\n  failed: 1\n  succeeded: 3\n  skipped: 1\n'), '3 passed, 1 failed, 1 skipped');
  assert.equal(testCounts('\u001b[2m      Tests \u001b[22m 340 passed (340)\n'), '340 passed');
  assert.equal(testCounts('\n  94 passed (3.3m)\n'), '94 passed');
  assert.equal(testCounts('no tests here'), '');
});

test('a check that did not run is not a pass', () => {
  assert.match(report([{ name: 'a', status: 'PASS' }, { name: 'b', status: 'NOT RUN' }]), /NOT READY: 1 check/);
  assert.match(report([{ name: 'a', status: 'PASS' }]), /All checks passed/);
});
