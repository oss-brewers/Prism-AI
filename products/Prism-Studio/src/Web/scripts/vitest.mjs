// Starts Vitest from a working directory whose drive letter is upper case. On Windows a directory spelled "c:\…" (as some shells and
// editors start one) makes Node load Vitest twice, once under each spelling of the same path, and every test file then fails with
// "Vitest failed to find the runner" before any test runs. The fix has to come before Vitest loads, so this starts it as a child.
import { spawnSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';

const cwd = process.platform === 'win32' ? process.cwd().replace(/^[a-z]:/, (drive) => drive.toUpperCase()) : process.cwd();
const require = createRequire(join(cwd, 'package.json'));
// The package's own entry for its command, found through its package.json, which its exports allow.
const bin = join(dirname(require.resolve('vitest/package.json')), 'vitest.mjs');
const run = spawnSync(process.execPath, [bin, ...process.argv.slice(2)], { cwd, stdio: 'inherit' });
process.exit(run.status ?? 1);
