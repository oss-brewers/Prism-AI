// @vitest-environment node
// The catalogue is complete and has nothing unused (L10, section 11; STU-UX-4). Every key the source names exists (the compiler checks a key
// given to t(); this also covers keys held in maps), and every key of the catalogue is named somewhere. A key built from a template
// (`format.duration.${unit}`) counts for every key under its prefix.
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { web } from '@/test/contract';
import core from './en-GB.json';
import areas from './en-GB.areas.json';

// The two files are one catalogue: no namespace in both.
const catalogue: Record<string, unknown> = { ...core, ...areas };
const overlap = Object.keys(core).filter((k) => k in areas);

function leaves(node: Record<string, unknown>, prefix = ''): string[] {
  return Object.entries(node).flatMap(([k, v]) => (typeof v === 'object' && v !== null ? leaves(v as Record<string, unknown>, `${prefix}${k}.`) : [`${prefix}${k}`]));
}

const plural = /_(zero|one|two|few|many|other)$/;
const keys = new Set(leaves(catalogue).map((k) => k.replace(plural, '')));
const namespaces = Object.keys(catalogue);

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return ['test', 'mocks'].includes(name) ? [] : sources(path);
    return /\.(ts|tsx)$/.test(name) && !/\.test\.tsx?$/.test(name) && !name.endsWith('.gen.ts') && !name.endsWith('.d.ts') ? [path] : [];
  });
}

const literal = new RegExp(`['"\`]((?:${namespaces.join('|')})(?:\\.[A-Za-z0-9_]+)+)(['"\`]|\\.\\$\\{)`, 'g');

const used = new Set<string>();
const prefixes = new Set<string>();
for (const file of sources(join(web, 'src'))) {
  for (const m of readFileSync(file, 'utf8').matchAll(literal)) {
    if (m[2] === '.${') prefixes.add(`${m[1]}.`);
    else used.add(m[1]!.replace(plural, ''));
  }
}

describe('The catalogue', () => {
  it('keeps each namespace in one of its two files', () => {
    expect(overlap).toEqual([]);
  });

  it('has every key the source names', () => {
    const missing = [...used].filter((k) => !keys.has(k));
    expect(missing).toEqual([]);
    for (const p of prefixes) expect([...keys].some((k) => k.startsWith(p)), `nothing under ${p}`).toBe(true);
  });

  it('has no key the source does not name', () => {
    const unused = [...keys].filter((k) => !used.has(k) && ![...prefixes].some((p) => k.startsWith(p)));
    expect(unused).toEqual([]);
  });

  it('writes British English', () => {
    const text = JSON.stringify(catalogue);
    for (const american of [/\bcolor\b/i, /\borganization\b/i, /\blicense\b/i, /\bcanceled\b/i, /\bfavorite\b/i, /\bbehavior\b/i, /\bcatalog\b/i]) {
      expect(text).not.toMatch(american);
    }
  });
});
