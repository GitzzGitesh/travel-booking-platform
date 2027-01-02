// What start-local starts, in order, and what it needs. Pure: tested in tools/tests.

/** `memory` is what the part was measured to use on a development computer, in MB, rounded up. */
export const parts = {
  db: { title: 'Database', memory: 1400 },
  api: { title: 'Api', port: 5080, url: 'http://localhost:5080', needs: ['db'], memory: 200 },
  worker: { title: 'Worker', needs: ['db'], memory: 200 },
  'customer-web': { title: 'Customer site', port: 4200, url: 'http://localhost:4200', needs: ['api'], memory: 1300 },
  'admin-web': { title: 'Admin site', port: 4201, url: 'http://localhost:4201', needs: ['api'], memory: 1300 },
};

/** Left free for everything else on the computer. */
export const reserveMemory = 500;

export function parseArguments(args) {
  const options = { only: Object.keys(parts), force: false, migrate: false };
  for (const argument of args) {
    if (argument === '--force') {
      options.force = true;
    } else if (argument === '--migrate') {
      options.migrate = true;
    } else if (argument.startsWith('--only=')) {
      options.only = withNeeds(argument.slice('--only='.length).split(',').filter(Boolean));
    } else {
      throw new Error(`Unknown option ${argument}. Use --only=${Object.keys(parts).join(',')}, --migrate or --force.`);
    }
  }
  return options;
}

/** The named parts and everything they need, in starting order. */
export function withNeeds(names) {
  const wanted = new Set();
  const add = (name) => {
    if (!Object.hasOwn(parts, name)) {
      throw new Error(`Unknown part "${name}". The parts are ${Object.keys(parts).join(', ')}.`);
    }
    wanted.add(name);
    (parts[name].needs ?? []).forEach(add);
  };
  names.forEach(add);
  if (wanted.size === 0) {
    throw new Error('--only names no part.');
  }
  return Object.keys(parts).filter((name) => wanted.has(name));
}

/** Why the parts should not be started with this much free memory (MB), or '' when they fit. */
export function memoryProblem(names, freeMegabytes) {
  const needed = names.reduce((sum, name) => sum + parts[name].memory, reserveMemory);
  return freeMegabytes >= needed
    ? ''
    : `${Math.round(freeMegabytes)} MB of memory is free and about ${needed} MB is needed.`;
}
