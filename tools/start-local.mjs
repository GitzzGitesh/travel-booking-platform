// Starts the database, the Api, the Worker and both sites for local development, in order, and returns. See tools/README.md.
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { freemem } from 'node:os';
import { join } from 'node:path';
import { connectionString, migrateLocalDatabase, migrationModules, startDatabase } from './lib/local-database.mjs';
import { memoryProblem, parseArguments, parts } from './lib/local-parts.mjs';
import { artifacts, busyPorts, commandLineOf, repoRoot, runToLog, startDetached, wait } from './lib/shared.mjs';
import { stateFile, stopLocal } from './stop-local.mjs';

const logs = join(artifacts, 'local', 'logs');
const builds = join(artifacts, 'local', 'build'); // apart from bin/, so a running host never blocks a build or test
const state = { processes: [], database: undefined };

const save = () => writeFileSync(stateFile, JSON.stringify(state, null, 2));

function developmentSettings(connection) {
  const settings = {
    ASPNETCORE_ENVIRONMENT: 'Development',
    DOTNET_ENVIRONMENT: 'Development', // the Worker: without it, it runs as Production
    ASPNETCORE_URLS: parts.api.url,
    Authentication__CustomerSession__DevelopmentSignIn: 'true',
    Authentication__StaffSession__DevelopmentSignIn: 'true',
    // The local test staff members (ADR 0023): the second one approves what the first proposes.
    Access__RoleAssignments__0__ObjectId: '0c0de000-0000-4000-8000-0000000000a1',
    Access__RoleAssignments__0__Roles__0: 'Administrator',
    Access__RoleAssignments__1__ObjectId: '0c0de000-0000-4000-8000-0000000000a2',
    Access__RoleAssignments__1__Roles__0: 'Finance',
    // One local customer makes every test booking.
    Payments__AttemptLimits__MaxAttemptsPerCustomerPerDay: '1000',
  };
  for (const { name } of migrationModules()) {
    settings[`ConnectionStrings__${name}`] = connection;
  }
  return { ...process.env, ...settings };
}

async function startHost(name, project, env) {
  const built = await runToLog('dotnet', ['build', `src/backend/Hosts/${project}`, '--artifacts-path', builds, '-v', 'q', '--nologo', '--disable-build-servers'], join(logs, `${name}-build.log`));
  if (built.code !== 0) {
    throw new Error(`${project} did not build. See ${join(logs, `${name}-build.log`)}`);
  }
  const dll = join(builds, 'bin', project, 'debug', `${project}.dll`);
  start(name, 'dotnet', [dll], { cwd: join(repoRoot, 'src', 'backend', 'Hosts', project), env }, `${project}.dll`);
}

function startSite(name) {
  const cli = join(repoRoot, 'src', 'frontend', 'node_modules', '@angular', 'cli', 'bin', 'ng.js');
  if (!existsSync(cli)) {
    throw new Error('The frontend packages are not installed: run "npm ci" in src/frontend.');
  }
  start(name, process.execPath, [cli, 'serve', name, '--port', String(parts[name].port)],
    { cwd: join(repoRoot, 'src', 'frontend'), env: { ...process.env, NG_CLI_ANALYTICS: 'false' } }, `serve ${name}`);
}

function start(name, command, args, options, marker) {
  state.processes.push({ name, pid: startDetached(command, args, join(logs, `${name}.log`), options), marker });
  save();
}

/** Waits until the part answers, and fails at once when its program has ended. */
async function ready(name, answers, seconds) {
  const { pid, marker } = state.processes.find((process) => process.name === name);
  for (let second = 0; second < seconds; second += 2) {
    if (await answers()) {
      console.log(`  ${parts[name].title} is ready${parts[name].url ? `: ${parts[name].url}` : ''}`);
      return;
    }
    if (second % 10 === 8 && (await commandLineOf(pid))?.includes(marker) === false) {
      break;
    }
    await wait(2000);
  }
  throw new Error(`${parts[name].title} did not start. See ${join(logs, `${name}.log`)}`);
}

const ok = (url) => async () => {
  try {
    return (await fetch(url, { signal: AbortSignal.timeout(5000) })).ok;
  } catch {
    return false;
  }
};

// The Worker has no address: its log says when it runs.
const workerStarted = async () => readFileSync(join(logs, 'worker.log'), 'utf8').includes('Application started');

async function migrate(connection) {
  const log = join(logs, 'migrate-build.log');
  const built = await runToLog('dotnet', ['build', 'TravelBooking.slnx', '-v', 'q', '--nologo', '--disable-build-servers'], log);
  const problem = built.code === 0 ? await migrateLocalDatabase(connection) : `see ${log}`;
  if (problem) {
    throw new Error(`The database updates were not applied: ${problem}`);
  }
  console.log('  Database updates are applied');
}

async function main() {
  const options = parseArguments(process.argv.slice(2));
  if (existsSync(stateFile)) {
    throw new Error('Already started, or not stopped cleanly. Run: node tools/stop-local.mjs');
  }

  const memory = memoryProblem(options.only, freemem() / 1024 / 1024);
  if (memory && !options.force) {
    throw new Error(`${memory}\nClose some programs, start less (--only=customer-web), or start anyway with --force.`);
  }

  const busy = await busyPorts(options.only.map((name) => parts[name].port).filter(Boolean));
  if (busy.length > 0) {
    throw new Error(`Something already uses port ${busy.join(', ')}. It was left running: close it yourself if it is not needed.`);
  }

  mkdirSync(logs, { recursive: true });
  try {
    console.log('Starting…');
    save(); // from here on, stop-local can clean up
    state.database = await startDatabase();
    save();
    console.log('  Database is ready');

    const hosts = ['api', 'worker'].filter((name) => options.only.includes(name));
    if (hosts.length > 0 || options.migrate) {
      const connection = await connectionString(process.env.TB_LOCAL_DATABASE || 'TravelBookingDev');
      if (options.migrate) {
        await migrate(connection);
      }
      const env = developmentSettings(connection);
      for (const name of hosts) {
        await startHost(name, name === 'api' ? 'Api' : 'Worker', env);
        await ready(name, name === 'api' ? ok(`${parts.api.url}/health/ready`) : workerStarted, 90);
      }
    }

    // One after the other: two first builds at once need the most memory.
    for (const site of ['customer-web', 'admin-web'].filter((name) => options.only.includes(name))) {
      startSite(site);
      await ready(site, ok(parts[site].url), 180);
    }
  } catch (error) {
    console.error('Stopping what was started…');
    await stopLocal();
    throw error;
  }

  console.log(`\nLogs: ${logs}\nStop everything with: node tools/stop-local.mjs`);
}

// No process.exit: on Windows it can crash Node while a finished request is still closing.
main().catch((error) => {
  console.error(error.message);
  process.exitCode = 1;
});
