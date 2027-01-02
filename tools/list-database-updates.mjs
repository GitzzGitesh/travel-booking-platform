// Writes the SQL of a release's database updates, one file per module, for review. It connects to no database and applies
// nothing. See tools/README.md and docs/runbooks/database-go-live.md.
import { mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { migrationModules, migrationsFolder } from './lib/local-database.mjs';
import { migrationIds, newMigrations, riskyStatements } from './lib/migrations.mjs';
import { artifacts, capture, repoRoot } from './lib/shared.mjs';

const since = process.argv.find((argument) => argument.startsWith('--since='))?.slice('--since='.length);
const unknown = process.argv.slice(2).filter((argument) => !argument.startsWith('--since='));
const output = join(artifacts, 'database-updates');

async function releasedIds(project) {
  if (!since) {
    return [];
  }
  const { stdout } = await capture('git', ['ls-tree', '--name-only', `${since}^{commit}`, `${migrationsFolder(project)}/`]);
  return migrationIds(stdout.split('\n').map((path) => path.split('/').at(-1)));
}

async function main() {
  if (unknown.length > 0 || since === '' || since?.startsWith('-')) {
    throw new Error('Usage: node tools/list-database-updates.mjs [--since=<tag or commit of the last release>]');
  }
  if (since && (await capture('git', ['rev-parse', '--verify', '--quiet', `${since}^{commit}`])).code !== 0) {
    throw new Error(`"${since}" is not a commit, tag or branch here.`);
  }

  const releases = await Promise.all(migrationModules().map(async ({ name, project }) => ({
    name,
    project,
    ...newMigrations(await releasedIds(project), migrationIds(readdirSync(join(repoRoot, migrationsFolder(project))))),
  })));
  const problems = releases.flatMap(({ name, problems }) => problems.map((problem) => `${name}: ${problem}`));
  if (problems.length > 0) {
    throw new Error(`Stopped, as a script would be incomplete:\n  ${problems.join('\n  ')}`);
  }

  console.log(since ? `New since ${since}:` : 'Everything a new database needs:');
  rmSync(output, { recursive: true, force: true }); // this tool's own folder: never leave an older release's SQL
  mkdirSync(output, { recursive: true });
  const changed = releases.filter(({ added }) => added.length > 0);
  if (changed.length === 0) {
    console.log('  no database update');
    return;
  }

  const built = await capture('dotnet', ['build', 'TravelBooking.slnx', '-v', 'q', '--nologo']);
  if (built.code !== 0) {
    throw new Error(`The solution does not build:\n${built.stdout.slice(-2000)}`);
  }
  for (const { name, project, added, from } of changed) {
    const file = join(output, `${name}.sql`);
    const { code, stdout, stderr } = await capture('dotnet', [
      'ef', 'migrations', 'script', from, '--idempotent', '--no-build', '--project', project, '--startup-project', project, '--output', file,
    ]);
    if (code !== 0) {
      throw new Error(`${name}: ${(stderr || stdout).trim().slice(-2000)}`);
    }
    const sql = readFileSync(file, 'utf8');
    const missing = added.filter((id) => !sql.includes(id));
    if (missing.length > 0) {
      throw new Error(`${name}: the SQL lacks ${missing.join(', ')}`);
    }
    console.log(`\n  ${name}: ${added.length} update(s)`);
    added.forEach((id) => console.log(`    ${id}`));
    riskyStatements(sql).forEach((line) => console.log(`    ! review: ${line.slice(0, 140)}`));
  }
  writeFileSync(join(output, 'updates.json'), JSON.stringify(Object.fromEntries(changed.map(({ name, added }) => [name, added])), null, 2));
  console.log(`\nSQL to review: ${output}\nNothing was applied. The mock payment provider's updates are left out: they never go to production.`);
}

main().catch((error) => {
  console.error(error.message);
  process.exitCode = 1;
});
