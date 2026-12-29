// The bundle budgets (L10, section 13) and the production bundle's check (L10, section 12). Fails the build when:
// - the shell's entry chunk with its static imports is over 250 KB compressed, or any other chunk over 150 KB;
// - a production bundle holds the development credential, the mock server or its worker.
import { readdirSync, readFileSync, existsSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';

const dist = fileURLToPath(new URL('../dist/', import.meta.url));
const kb = (n) => Math.round(n / 102.4) / 10;
const shellBudget = 250 * 1024;
const areaBudget = 150 * 1024;

if (!existsSync(dist)) {
  console.error('size: dist/ does not exist; run the build first.');
  process.exit(1);
}

function files(directory) {
  return readdirSync(directory).flatMap((name) => {
    const full = join(directory, name);
    return statSync(full).isDirectory() ? files(full) : [full];
  });
}

const all = files(dist);
const scripts = all.filter((f) => f.endsWith('.js'));
const failures = [];

// The production check: nothing of development may ship.
const forbidden = [
  ['prism.studio.devCredential', 'the development credential'],
  ['VITE_STUDIO_DEV_KEY', 'the development credential'],
  ['startMockServer', 'the mock server'],
  ['mockServiceWorker', 'the mock server\'s worker'],
];
for (const file of all.filter((f) => /\.(js|html)$/.test(f))) {
  const text = readFileSync(file, 'utf8');
  for (const [marker, what] of forbidden) {
    if (text.includes(marker)) failures.push(`${relative(dist, file)} holds ${what} (${marker}).`);
  }
}
if (all.some((f) => f.endsWith('mockServiceWorker.js'))) failures.push('dist/ holds mockServiceWorker.js.');

// No inline script: the content security policy allows script from self only (L10, section 12).
for (const page of all.filter((f) => f.endsWith('.html'))) {
  const html = readFileSync(page, 'utf8');
  for (const tag of html.match(/<script\b[^>]*>[\s\S]*?<\/script>/g) ?? []) {
    if (!/\bsrc=/.test(tag)) failures.push(`${relative(dist, page)} has an inline script.`);
  }
}

// The budgets: an entry's size counts the chunks it imports statically.
const gz = new Map(scripts.map((f) => [f, gzipSync(readFileSync(f)).length]));
function imports(file, seen = new Set()) {
  if (seen.has(file)) return seen;
  seen.add(file);
  const text = readFileSync(file, 'utf8');
  for (const m of text.matchAll(/(?:^|[;\n}])\s*import\s*(?:[^'"()]*?from\s*)?["'](\.\/[^"']+\.js)["']/g)) {
    imports(join(file, '..', m[1]), seen);
  }
  return seen;
}
const entries = all.filter((f) => f.endsWith('.html')).flatMap((page) => {
  const html = readFileSync(page, 'utf8');
  return [...html.matchAll(/<script[^>]+src="\/?([^"]+\.js)"/g)].map((m) => join(dist, m[1]));
});
const inEntries = new Set();
for (const entry of entries) {
  const closure = imports(entry);
  const size = [...closure].reduce((sum, f) => sum + (gz.get(f) ?? 0), 0);
  closure.forEach((f) => inEntries.add(f));
  const name = relative(dist, entry);
  console.log(`size: entry ${name} ${kb(size)} KB compressed (budget ${kb(shellBudget)} KB)`);
  if (size > shellBudget) failures.push(`entry ${name} is ${kb(size)} KB compressed, over ${kb(shellBudget)} KB.`);
}
for (const [file, size] of gz) {
  if (inEntries.has(file)) continue;
  if (size > areaBudget) failures.push(`chunk ${relative(dist, file)} is ${kb(size)} KB compressed, over ${kb(areaBudget)} KB.`);
}

if (failures.length > 0) {
  for (const f of failures) console.error(`size: ${f}`);
  process.exit(1);
}
console.log(`size: ${scripts.length} script(s) within their budgets; no development code in the bundle.`);
