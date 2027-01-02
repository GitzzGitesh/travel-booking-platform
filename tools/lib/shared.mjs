// Shared by the local tools (tools/README.md). Node only, no packages.
import { execFile, spawn } from 'node:child_process';
import { closeSync, mkdirSync, openSync, readFileSync } from 'node:fs';
import net from 'node:net';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

export const repoRoot = join(dirname(fileURLToPath(import.meta.url)), '..', '..');
export const artifacts = join(repoRoot, 'artifacts'); // git-ignored
export const isWindows = process.platform === 'win32';

export const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/** Runs a program and returns its exit code and output. Never throws, and never prints. */
export function capture(command, args, options = {}) {
  return new Promise((resolve) => {
    execFile(
      command,
      args,
      { cwd: repoRoot, windowsHide: true, maxBuffer: 64 * 1024 * 1024, ...options },
      (error, stdout, stderr) =>
        resolve({ code: error ? (typeof error.code === 'number' ? error.code : 1) : 0, stdout, stderr }),
    );
  });
}

/** Runs a program with its output in a log file. Returns its exit code and the log's text. */
export function runToLog(command, args, logFile, options = {}) {
  mkdirSync(dirname(logFile), { recursive: true });
  const log = openSync(logFile, options.append ? 'a' : 'w');
  const { append: _, ...spawnOptions } = options;
  return new Promise((resolve) => {
    const done = (code) => {
      closeSync(log);
      resolve({ code, output: readFileSync(logFile, 'utf8') });
    };
    const child = spawn(command, args, { cwd: repoRoot, windowsHide: true, ...spawnOptions, stdio: ['ignore', log, log] });
    child.once('error', () => done(127));
    child.once('exit', (code) => done(code ?? 1));
  });
}

/** Starts a program that outlives this one, with its output in a log file. */
export function startDetached(command, args, logFile, options = {}) {
  mkdirSync(dirname(logFile), { recursive: true });
  const log = openSync(logFile, 'w');
  const child = spawn(command, args, { cwd: repoRoot, windowsHide: true, detached: true, ...options, stdio: ['ignore', log, log] });
  child.once('error', () => undefined); // reported by the caller's own wait: the program never answers
  child.unref();
  closeSync(log);
  return child.pid;
}

/** Whether something accepts connections on this port. */
export function portAnswers(port, host = 'localhost') {
  return new Promise((resolve) => {
    const socket = net.connect({ port, host, timeout: 1000 });
    const end = (answer) => {
      socket.destroy();
      resolve(answer);
    };
    socket.once('connect', () => end(true));
    socket.once('timeout', () => end(false));
    socket.once('error', () => end(false));
  });
}

export async function busyPorts(ports) {
  const answers = await Promise.all(ports.map((port) => portAnswers(port)));
  return ports.filter((_, index) => answers[index]);
}

/**
 * The command line of a running process, '' when it is not running, or undefined when Windows could not say. The three
 * are kept apart, so a failed lookup is never taken for a stopped program.
 */
export async function commandLineOf(pid) {
  if (!isWindows) {
    return (await capture('ps', ['-o', 'args=', '-p', String(Number(pid))])).stdout.trim();
  }
  const query = `(Get-CimInstance Win32_Process -Filter 'ProcessId=${Number(pid)}' -ErrorAction Stop).CommandLine`;
  // PowerShell 7 first: Windows PowerShell 5 can fail to start (seen on a development computer).
  for (const shell of ['pwsh.exe', 'powershell.exe']) {
    const { code, stdout } = await capture(shell, ['-NoProfile', '-NonInteractive', '-Command', query]);
    if (code === 0) {
      return stdout.trim();
    }
  }
  return undefined;
}

/**
 * Stops a process this tooling started, with its children: 'stopped', 'not running' or 'unknown'. Windows reuses process
 * ids, so a process is stopped only while its command line still holds `marker`.
 */
export async function stopProcess({ pid, marker }) {
  const commandLine = await commandLineOf(pid);
  if (commandLine === undefined) {
    return 'unknown';
  }
  if (!commandLine.includes(marker)) {
    return 'not running';
  }
  if (isWindows) {
    return (await capture('taskkill', ['/PID', String(pid), '/T', '/F'])).code === 0 ? 'stopped' : 'unknown';
  }
  process.kill(-pid, 'SIGTERM'); // started detached: it leads its own group
  return 'stopped';
}
