// The local SQL Server container (local development only). Its password is read from the container when needed, kept in
// memory, and never printed or written to a file.
import { readdirSync } from 'node:fs';
import { join } from 'node:path';
import { artifacts, capture, isWindows, repoRoot, startDetached, stopProcess, wait } from './shared.mjs';

export const container = process.env.TB_LOCAL_SQL_CONTAINER || 'tb-dev-sql';
if (!/^[A-Za-z0-9][\w.-]*$/.test(container)) {
  throw new Error('TB_LOCAL_SQL_CONTAINER is not a container name.');
}

// On Windows, Docker runs inside WSL.
const docker = (...args) => (isWindows ? capture('wsl.exe', ['-e', 'docker', ...args]) : capture('docker', args));

/** running, stopped, or missing. */
export async function databaseState() {
  const { code, stdout } = await docker('inspect', container, '--format', '{{.State.Running}}');
  return code !== 0 ? 'missing' : stdout.trim() === 'true' ? 'running' : 'stopped';
}

const sql = (query) =>
  docker('exec', container, 'sh', '-c',
    `/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "\${MSSQL_SA_PASSWORD:-$SA_PASSWORD}" -C -b -h -1 -W -Q "$0"`, query);

/** Starts the container when it is stopped and waits until every database in it answers. */
export async function startDatabase() {
  const before = await databaseState();
  if (before === 'missing') {
    throw new Error(`No container "${container}" (or Docker is not running). See "The local database" in tools/README.md.`);
  }

  // WSL stops its containers once nothing runs in it, so one process stays there until stop-local.
  const keepAlive = isWindows
    ? { pid: startDetached('wsl.exe', ['-e', 'sh', '-c', `docker start ${container}; exec sleep infinity`], join(artifacts, 'local', 'logs', 'database.log')), marker: `docker start ${container}` }
    : undefined;
  if (!isWindows && before === 'stopped') {
    await docker('start', container);
  }

  const handle = { keepAlive, startedContainer: before !== 'running' };
  for (let attempt = 0; attempt < 60; attempt++) {
    const { code, stdout } = await sql('SET NOCOUNT ON; SELECT COUNT(*) FROM sys.databases WHERE state <> 0');
    if (code === 0 && stdout.trim() === '0') {
      return handle;
    }
    await wait(2000);
  }
  await stopDatabase(handle);
  throw new Error(`The database in "${container}" did not answer within 2 minutes.`);
}

/** Undoes startDatabase: a container that already ran keeps running. Its data always stays. */
export async function stopDatabase(handle) {
  if (handle?.startedContainer) {
    await docker('stop', container);
  }
  return handle?.keepAlive ? stopProcess(handle.keepAlive) : 'stopped';
}

/** The connection string of a database in the container. Pass it in an environment variable; never print it. */
export async function connectionString(database) {
  const environment = await docker('inspect', container, '--format', '{{range .Config.Env}}{{println .}}{{end}}');
  const saPassword = /^(?:MSSQL_)?SA_PASSWORD=(.+)$/m.exec(environment.stdout)?.[1].trim();
  const port = /:(\d+)\s*$/m.exec((await docker('port', container, '1433')).stdout)?.[1];
  if (!saPassword || !port) {
    throw new Error(`The settings of "${container}" could not be read.`);
  }
  const host = isWindows ? (await capture('wsl.exe', ['hostname', '-I'])).stdout.trim().split(/\s+/)[0] : 'localhost';
  return `Server=${host},${port};Database=${database};User Id=sa;Password=${saPassword};TrustServerCertificate=True`;
}

/** The module projects that own migrations, found in the repository. The mock payment provider is not a module. */
export function migrationModules() {
  const modules = join(repoRoot, 'src', 'backend', 'Modules');
  return readdirSync(modules, { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map(({ name }) => ({ name, project: `src/backend/Modules/${name}/Modules.${name}` }))
    .filter(({ project }) => hasMigrations(project));
}

export const migrationsFolder = (project) => `${project}/Infrastructure/Migrations`;

function hasMigrations(project) {
  try {
    return readdirSync(join(repoRoot, migrationsFolder(project))).length > 0;
  } catch {
    return false;
  }
}

/** Applies every migration, the mock payment provider's included: a local database only. Returns an error text, or ''. */
export async function migrateLocalDatabase(connection) {
  const mock = 'src/backend/Integrations/Payments/Integrations.Payments.Mock';
  for (const project of [...migrationModules().map((module) => module.project), mock]) {
    const { code, stdout, stderr } = await capture('dotnet', [
      'ef', 'database', 'update', '--no-build', '--project', project, '--startup-project', project, '--connection', connection,
    ]);
    if (code !== 0) {
      return `${project}: ${`${stdout}\n${stderr}`.replaceAll(connection, '<connection>').trim().split('\n').slice(-3).join(' ')}`;
    }
  }
  return '';
}
