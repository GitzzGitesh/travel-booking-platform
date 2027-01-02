// Every check before a pull request, ending in one table. It reports only: it never commits, pushes or merges.
// See tools/README.md and .claude/skills/release-review/SKILL.md.
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { spawn } from 'node:child_process';
import { freemem } from 'node:os';
import { join } from 'node:path';
import { connectionString, migrateLocalDatabase, startDatabase, stopDatabase } from './lib/local-database.mjs';
import { addedLines, attention, forbiddenFiles, report, testCounts } from './lib/review.mjs';
import { artifacts, busyPorts, capture, isWindows, repoRoot, runToLog } from './lib/shared.mjs';

const args = process.argv.slice(2);
const quick = args.includes('--quick'); // no database, browser or backend test suite: not enough for a pull request
const base = args.find((argument) => argument.startsWith('--base='))?.slice('--base='.length) || 'main';
const wrong = args.filter((argument) => argument !== '--quick' && !argument.startsWith('--base='));

const logs = join(artifacts, 'release-review');
const frontend = join(repoRoot, 'src', 'frontend');
const e2e = join(repoRoot, 'tests', 'e2e');
const ng = join(frontend, 'node_modules', '@angular', 'cli', 'bin', 'ng.js');
const ngEnv = { ...process.env, NG_CLI_ANALYTICS: 'false' };
const results = [];

function record(name, status, started, note) {
  const seconds = Math.round((Date.now() - started) / 1000);
  results.push({ name, status, seconds, note });
  console.log(`  ${status.padEnd(7)} ${name} (${seconds} s)${note ? `: ${note}` : ''}`);
  return status === 'PASS';
}

async function check(name, command, commandArgs, options = {}) {
  const started = Date.now();
  const log = join(logs, `${name.toLowerCase().replace(/[^a-z0-9]+/g, '-')}.log`);
  const { code, output } = await runToLog(command, commandArgs, log, options);
  const counts = testCounts(output);
  return record(name, code === 0 ? 'PASS' : 'FAIL', started, code === 0 ? counts : [counts, `see ${log}`].filter(Boolean).join(', '));
}

const npm = (name, script, cwd = frontend) =>
  // npm is a .cmd file on Windows, which needs a shell; the arguments are fixed texts.
  check(name, isWindows ? 'cmd.exe' : 'npm', isWindows ? ['/d', '/c', 'npm', ...script] : script, { cwd });

/** The repository's own secret guard, on what the change adds. Other files are left to CI's scan of the history. */
function guard(file, content) {
  return new Promise((resolve) => {
    const child = spawn(process.execPath, [join(repoRoot, '.claude', 'hooks', 'guard-secrets.mjs')], { windowsHide: true, stdio: ['pipe', 'ignore', 'pipe'] });
    let problem = '';
    child.stderr.on('data', (chunk) => (problem += chunk));
    child.once('error', () => resolve(`${file}: the guard did not run`));
    child.once('close', (code) => resolve(code === 0 ? undefined : `${problem.split('\n')[1]?.replace(/^\s*-\s*/, '')} in ${file}`));
    child.stdin.end(JSON.stringify({ tool_name: 'Write', tool_input: { file_path: file, content } }));
  });
}

async function reviewChanges() {
  const started = Date.now();
  const git = async (...gitArgs) => {
    const { code, stdout, stderr } = await capture('git', ['-c', 'core.quotePath=false', ...gitArgs]);
    if (code !== 0) {
      throw new Error(`git ${gitArgs[0]}: ${stderr.trim()}`);
    }
    return stdout;
  };
  const point = (await git('merge-base', base, 'HEAD')).trim();
  const lines = (text) => text.split('\n').map((line) => line.trim()).filter(Boolean);
  const untracked = lines(await git('ls-files', '--others', '--exclude-standard'));
  const present = [...lines(await git('diff', '--name-only', '--diff-filter=d', point)), ...untracked];
  const files = [...new Set([...lines(await git('diff', '--name-only', point)), ...untracked])];

  const bad = forbiddenFiles(present);
  record('Forbidden files', bad.length === 0 ? 'PASS' : 'FAIL', started, bad.join(', ') || `${files.length} changed files`);

  const added = addedLines(await git('diff', '--no-ext-diff', '--no-color', '--unified=0', point));
  // A forbidden file is named above and never opened.
  const readable = untracked.filter((file) => forbiddenFiles([file]).length === 0);
  readable.forEach((file) => added.set(file, readFileSync(join(repoRoot, file), 'utf8')));
  const secrets = [];
  for (const [file, content] of added) {
    const problem = await guard(file, content);
    if (problem) {
      secrets.push(problem);
    }
  }
  record('Secrets in the change', secrets.length === 0 ? 'PASS' : 'FAIL', started, secrets.join('; '));
  return files;
}

async function quickChecks() {
  await Promise.all([
    npm('npm audit, sites', ['audit', '--audit-level=high']),
    npm('npm audit, browser tests', ['audit', '--audit-level=high'], e2e),
    npm('Frontend format', ['run', 'check:format']),
    npm('App boundaries', ['run', 'check:app-boundaries']),
    npm('Browser tests type check', ['run', 'typecheck'], e2e),
    check('Tools tests', process.execPath, ['--test', 'tools/tests/*.test.mjs']),
  ]);
  const before = await clientFiles();
  if (await npm('API client generated', ['run', 'generate:api-client'])) {
    const started = Date.now();
    const same = before === (await clientFiles());
    record('API client up to date', same ? 'PASS' : 'FAIL', started, same ? '' : 'it was regenerated: review and commit it');
  }
  await npm('API client type check', ['run', 'check:api-client']);
}

/** What differs from the last commit in the generated clients, in content: the generator writes Windows line endings. */
async function clientFiles() {
  const clients = ['--', 'src/frontend/projects/api-client', 'src/frontend/projects/admin-api-client'];
  const modified = (await capture('git', ['ls-files', '--modified', ...clients])).stdout.split('\n').filter(Boolean);
  for (const file of modified.map((name) => join(repoRoot, name)).filter(existsSync)) {
    const text = readFileSync(file, 'utf8');
    if (text.includes('\r\n')) {
      writeFileSync(file, text.replaceAll('\r\n', '\n')); // as .gitattributes stores them, so they do not show as changed
    }
  }
  const untracked = await capture('git', ['ls-files', '--others', '--exclude-standard', ...clients]);
  return untracked.stdout + (await capture('git', ['diff', ...clients])).stdout;
}

async function sites() {
  let built = true;
  for (const site of ['customer-web', 'admin-web']) {
    built = (await check(`Build ${site}`, process.execPath, [ng, 'build', site], { cwd: frontend, env: ngEnv })) && built;
  }
  if (built) {
    await npm('customer-web error page CSP', ['run', 'check:customer-web-error-page-csp']);
    await npm('admin-web CSP', ['run', 'check:admin-web-csp']);
    await npm('No test sign-in in production', ['run', 'check:no-development-sign-in']);
  }
  for (const site of ['customer-web', 'admin-web']) {
    await check(`Unit tests ${site}`, process.execPath, [ng, 'test', site, '--watch=false'], { cwd: frontend, env: ngEnv });
  }
  return built;
}

async function backendBuild() {
  // Advisories on NuGet packages fail the restore (warnings are errors).
  const built = await check('Backend build', 'dotnet', ['build', 'TravelBooking.slnx', '--nologo', '--disable-build-servers']);
  await check('Backend format', 'dotnet', ['format', 'TravelBooking.slnx', '--verify-no-changes', '--no-restore']);
  return built;
}

/** On Windows the database tests need Docker, which runs in WSL, with its own build folder. */
function backendTests() {
  if (!isWindows) {
    return check('Backend tests', 'dotnet', ['test', '--solution', 'TravelBooking.slnx']);
  }
  const script = 'dotnet=~/.dotnet/dotnet; [ -x "$dotnet" ] || dotnet=dotnet; "$dotnet" test --solution TravelBooking.slnx --artifacts-path /tmp/tb-artifacts';
  return check('Backend tests', 'wsl.exe', ['-e', 'bash', '-lc', script]); // WSL starts in the same folder
}

async function browserTests() {
  const name = 'Browser journeys';
  const started = Date.now();
  // Playwright would silently test whatever already answers there.
  const busy = await busyPorts([4000, 4300, 5099]);
  if (busy.length > 0) {
    return record(name, 'NOT RUN', started, `port ${busy.join(', ')} is in use`);
  }
  let database;
  try {
    let connection = process.env.E2E_FLIGHTS_DB;
    if (!connection) {
      database = await startDatabase();
      connection = await connectionString('TravelBookingE2E');
      const problem = await migrateLocalDatabase(connection);
      if (problem) {
        return record(name, 'NOT RUN', started, `database updates: ${problem}`);
      }
    }
    return await check(name, process.execPath, [join(e2e, 'node_modules', '@playwright', 'test', 'cli.js'), 'test'], {
      cwd: e2e,
      env: { ...process.env, E2E_FLIGHTS_DB: connection },
    });
  } catch (error) {
    return record(name, 'NOT RUN', started, error.message);
  } finally {
    await stopDatabase(database);
  }
}

async function main() {
  if (wrong.length > 0 || base.startsWith('-')) {
    throw new Error('Usage: node tools/release-review.mjs [--base=main] [--quick]');
  }
  if (!existsSync(ng) || !existsSync(join(e2e, 'node_modules'))) {
    throw new Error('Run "npm ci" in src/frontend and in tests/e2e first.');
  }
  mkdirSync(logs, { recursive: true });
  console.log(`Reviewing the change against ${base}…`);

  const files = await reviewChanges();
  await quickChecks();

  // The site builds and the backend suite share nothing, so they run together when the memory allows it.
  const roomy = freemem() > 6 * 1024 ** 3;
  let sitesBuilt;
  const backendBuilt = await backendBuild();
  if (quick) {
    await sites();
  } else if (roomy) {
    [sitesBuilt] = await Promise.all([sites(), backendTests()]);
  } else {
    console.log('  Little free memory: one part after the other.');
    sitesBuilt = await sites();
    await backendTests();
  }
  // Last and alone: the journeys need both builds, and a busy computer makes them time out.
  if (!quick) {
    if (sitesBuilt && backendBuilt) {
      await browserTests();
    } else {
      record('Browser journeys', 'NOT RUN', Date.now(), 'a build failed');
    }
  } else {
    record('Backend tests', 'NOT RUN', Date.now(), '--quick');
    record('Browser journeys', 'NOT RUN', Date.now(), '--quick');
  }

  const areas = attention(files).map(({ title, files }) => `- ${title}: ${files.length} file(s), for example ${files[0]}`);
  const text = `${report(results)}\n\n${areas.length > 0 ? `To review by hand:\n${areas.join('\n')}\n` : ''}`;
  writeFileSync(join(logs, 'report.md'), text);
  console.log(`\n${text}\nReport and logs: ${logs}`);
  process.exitCode = results.every(({ status }) => status === 'PASS') ? 0 : 1;
}

main().catch((error) => {
  console.error(error.message);
  process.exitCode = 1;
});
