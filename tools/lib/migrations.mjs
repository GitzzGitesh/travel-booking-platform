// Which database updates a release brings. Pure: tested in tools/tests.

const migrationFile = /^(\d{14}_\w+)\.cs$/;

/** Migration ids, oldest first, from the file names of a migrations folder. */
export const migrationIds = (files) =>
  files.map((file) => migrationFile.exec(file)?.[1]).filter(Boolean).sort();

/**
 * The migrations in `now` that `before` lacks, and the one they follow ('0' for none). A problem is reported when a
 * released migration is gone, or when a new one sorts before a released one: a script "from the last released one" would
 * silently leave it out.
 */
export function newMigrations(before, now) {
  const added = now.filter((id) => !before.includes(id));
  const last = before.at(-1) ?? '0';
  const gone = before.filter((id) => !now.includes(id));
  const early = added.filter((id) => id < last);
  const problems = [
    ...gone.map((id) => `${id} was released and is gone`),
    ...early.map((id) => `${id} is new but older than the released ${last}`),
  ];
  return { added, from: last, problems };
}

/** Statements in the SQL that remove or rewrite something, for the reviewer to look at first. */
export const riskyStatements = (sql) =>
  sql
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => /\b(DROP\s+(TABLE|COLUMN|SCHEMA)|TRUNCATE|DELETE\s+FROM|ALTER\s+COLUMN|sp_rename)\b/i.test(line));
