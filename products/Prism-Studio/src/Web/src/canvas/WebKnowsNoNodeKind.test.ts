// @vitest-environment node
// WebKnowsNoNodeKind (L10, section 6.4): the client holds no knowledge of any node type. Outside tests, fixtures and the mock server, no source
// compares a node's type with a type's identifier, looks one up, or makes one by name, apart from `begin` and `agent`, on which two kinds'
// layouts anchor. Behaviour comes from the descriptors.
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { catalogueFixture } from '@/test/canvasFixtures';
import { web } from '@/test/contract';

const allowed = new Set(['begin', 'agent']);
const typeIds = [...new Set(Object.values(catalogueFixture().kinds).flat().map((d) => d.typeId))].filter((id) => !allowed.has(id));

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return ['test', 'mocks'].includes(name) ? [] : sources(path);
    return /\.(ts|tsx)$/.test(name) && !/\.test\.tsx?$/.test(name) && !name.endsWith('.gen.ts') ? [path] : [];
  });
}

describe('WebKnowsNoNodeKind', () => {
  it('finds no node type named in the source', () => {
    const id = `(${typeIds.map((t) => t.replace(/[-]/g, '\\-')).join('|')})`;
    const patterns = [
      new RegExp(`\\b(type|typeId)\\s*(===|!==|==|!=)\\s*['"]${id}['"]`),
      new RegExp(`['"]${id}['"]\\s*(===|!==)\\s*[A-Za-z_.]*\\b(type|typeId)\\b`),
      new RegExp(`\\b(type|typeId)\\s*:\\s*['"]${id}['"]`),
      new RegExp(`\\.(get|has|addNode|attach|insertOnEdge)\\(\\s*['"]${id}['"]`),
    ];
    const offences: string[] = [];
    for (const file of sources(join(web, 'src'))) {
      readFileSync(file, 'utf8').split('\n').forEach((line, i) => {
        if (patterns.some((p) => p.test(line))) offences.push(`${file.slice(web.length + 1)}:${i + 1}: ${line.trim()}`);
      });
    }
    expect(offences).toEqual([]);
  });
});
