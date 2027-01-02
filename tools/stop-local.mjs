// Stops what start-local started, and nothing else. The database's data stays. See tools/README.md.
import { existsSync, readFileSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { stopDatabase } from './lib/local-database.mjs';
import { artifacts, stopProcess } from './lib/shared.mjs';

/** What start-local started: process ids only, no settings. */
export const stateFile = join(artifacts, 'local', 'running.json');

export async function stopLocal() {
  if (!existsSync(stateFile)) {
    console.log('Nothing was started by start-local.');
    return;
  }
  const { processes, database } = JSON.parse(readFileSync(stateFile, 'utf8'));
  const unknown = [];
  for (const started of processes.toReversed()) {
    const result = await stopProcess(started);
    console.log(`  ${started.name}: ${result}`);
    if (result === 'unknown') {
      unknown.push(started.pid);
    }
  }
  if (database) {
    if ((await stopDatabase(database)) === 'unknown') {
      unknown.push(database.keepAlive.pid);
    }
    console.log(`  database: ${database.startedContainer ? 'stopped' : 'left running, as it was before'}`);
  }
  if (unknown.length > 0) {
    // The list stays, so that stop-local can be run again.
    console.error(`Could not check or stop process ${unknown.join(', ')}. Run stop-local again, or end them in Task Manager.`);
    process.exitCode = 1;
    return;
  }
  rmSync(stateFile);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  await stopLocal();
}
