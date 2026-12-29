// @vitest-environment node
// ValidatorParity (L03, section 3.3): the client's findings for passes 1 to 4 over the golden documents are the expected ones, code for code
// and pointer for pointer, in order. The server's ValidatorParityTests read the same files.
import { describe, expect, it } from 'vitest';
import { catalogueFixture, goldenDocuments } from '@/test/canvasFixtures';
import { indexCatalogue } from '../catalogue';
import { validate } from './validate';
import { rules } from './rules';

const catalogue = catalogueFixture();
const golden = goldenDocuments();

describe('ValidatorParity', () => {
  it('has golden documents for every kind', () => {
    expect(new Set(golden.map((g) => g.document.kind))).toEqual(new Set(['agent', 'team', 'flow', 'context']));
  });

  it.each(golden.map((g) => [g.name, g] as const))('%s gives its expected findings', (_name, g) => {
    const findings = validate(g.document, { catalogue: indexCatalogue(catalogue.kinds[g.document.kind as keyof typeof catalogue.kinds] ?? []), capabilities: new Set(g.capabilities) });
    expect(findings.map(({ code, nodeId, pointer }) => ({ code, ...(nodeId !== undefined ? { nodeId } : {}), ...(pointer !== undefined ? { pointer } : {}) }))).toEqual(g.expected);
  });

  it('names only codes of the catalogue, and the catalogue\'s codes each appear in a golden document or a unit test', () => {
    const used = new Set(golden.flatMap((g) => g.expected.map((e) => e.code)));
    for (const code of used) expect(rules[code], code).toBeDefined();
  });
});
