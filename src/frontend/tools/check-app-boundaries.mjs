// Fails if one Angular app imports another. Apps share code only through libraries (ADR 0009).
// An app is a project with src/main.ts; libraries such as api-client are shared and allowed, except the staff API
// client, which only admin-web may import (ADR 0023). The motion libraries (gsap, lenis) stay lazy and customer-web
// only (ADR 0041, 0055): customer-web/src/app/ui/motion.ts alone loads it, with import(); other customer-web files may use
// `import type` only, and no other app may mention it at all.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, relative, resolve, sep } from 'node:path';

const projectsDir = resolve('projects');
const apps = readdirSync(projectsDir).filter((name) =>
  existsSync(join(projectsDir, name, 'src', 'main.ts')),
);

const sourceFiles = (dir) =>
  readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    return statSync(path).isDirectory()
      ? sourceFiles(path)
      : /\.(ts|mts|html|css)$/.test(name)
        ? [path]
        : [];
  });

const motionLoader = join('customer-web', 'src', 'app', 'ui', 'motion.ts');
const motionImport =
  /(import\s+type\b[^;]*?from\s*|export\s+type\b[^;]*?from\s*|import\s*\(\s*|from\s*|import\s+)['"]((?:gsap|lenis)(?:\/[^'"]*)?)['"]/g;

const violations = [];
for (const app of apps) {
  for (const file of sourceFiles(join(projectsDir, app, 'src'))) {
    const source = readFileSync(file, 'utf8');
    const where = relative(projectsDir, file);
    for (const [, how, library] of source.matchAll(motionImport)) {
      const typeOnly = /^(import|export)\s+type\b/.test(how);
      const loader = /^import\s*\(/.test(how) && where === motionLoader;
      if (app !== 'customer-web') {
        violations.push(`${where} references ${library} (customer-web only, ADR 0041)`);
      } else if (!typeOnly && !loader) {
        violations.push(
          `${where} imports ${library} as a value (only ui/motion.ts loads it, with import(), ADR 0041)`,
        );
      }
    }
    const specifiers = [
      ...source.matchAll(/(?:from\s+|import\s*\(\s*|@import\s+|url\(\s*)['"]([^'"]+)['"]/g),
    ].map((m) => m[1]);
    if (app !== 'admin-web' && specifiers.some((s) => s.includes('admin-api-client'))) {
      violations.push(
        `${relative(projectsDir, file)} imports the staff API client (admin-web only)`,
      );
    }
    if (app === 'admin-web' && specifiers.some((s) => s === '@travel-booking/api-client')) {
      violations.push(
        `${relative(projectsDir, file)} imports the customer API client (admin-web uses the staff client)`,
      );
    }
    for (const specifier of specifiers.filter((s) => s.startsWith('.'))) {
      const target = relative(projectsDir, resolve(dirname(file), specifier)).split(sep)[0];
      if (apps.includes(target) && target !== app) {
        violations.push(`${relative(projectsDir, file)} imports ${specifier} (app '${target}')`);
      }
    }
  }
}

if (violations.length > 0) {
  console.error(
    `Apps must not import each other (ADR 0009), only admin-web uses the staff API client (ADR 0023), and only customer-web's ui/motion.ts loads the motion libraries (ADR 0041):\n- ${violations.join('\n- ')}`,
  );
  process.exit(1);
}
console.log(`App boundaries OK: ${apps.join(', ')} do not import each other.`);
