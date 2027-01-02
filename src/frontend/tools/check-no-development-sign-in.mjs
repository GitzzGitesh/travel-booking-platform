// Fails if a production build still holds the local test sign-in: its address or its test accounts. They belong to
// development builds only (ADR 0023, ADR 0028), where `ngDevMode` keeps them.
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

const folder = process.argv[2];
const traces = ['development-sign-in', '0c0de000-0000-4000-8000-'];
const scripts = readdirSync(folder, { recursive: true }).filter((file) => /\.m?js$/.test(file));
if (scripts.length === 0) {
  console.error(`${folder} holds no script: build it first.`);
  process.exit(1);
}
const found = scripts.flatMap((file) => {
  const text = readFileSync(join(folder, file), 'utf8');
  return traces.filter((trace) => text.includes(trace)).map((trace) => `${file}: ${trace}`);
});
if (found.length > 0) {
  console.error(`${folder} holds the local test sign-in:\n- ${found.join('\n- ')}`);
  process.exit(1);
}
console.log(`${folder}: no local test sign-in in ${scripts.length} scripts.`);
