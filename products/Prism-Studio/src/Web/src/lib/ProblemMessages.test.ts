// @vitest-environment node
// Every problem code of the catalogue has a sentence and a next step (design 12, section 8; L09, section 6; STU-UX-5): the codes are read
// from both documents, so that a code added to either without words fails here.
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import catalogue from '@/i18n/en-GB.json';
import { repository } from '@/test/contract';
import { describeProblem, problemMessages } from './problemMessages';
import { ApiError } from '@/api/problems';

function codesOf(file: string, from: string, to: string): string[] {
  const text = readFileSync(join(repository, file), 'utf8');
  const section = text.slice(text.indexOf(from), text.indexOf(to, text.indexOf(from)));
  const codes = new Set<string>();
  for (const line of section.split('\n').filter((l) => l.startsWith('|'))) {
    const first = line.split('|')[1] ?? '';
    for (const m of first.matchAll(/`(studio\.[a-z_.]+)`/g)) codes.add(m[1]!);
  }
  return [...codes];
}

function textAt(path: string): unknown {
  return path.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown> | undefined)?.[part], catalogue);
}

const l09 = codesOf('design/Prism-Studio/low-level-design/L09-api-contracts.md', '## 6. Errors', '## 7.');
const design12 = codesOf('design/Prism-Studio/design/12-user-interface.md', '## 8. Errors in words', '## 9.');

describe('Problem messages', () => {
  it('reads the catalogue from both documents', () => {
    expect(l09.length).toBeGreaterThan(30);
    expect(design12).toContain('studio.internal');
  });

  it.each([...new Set([...l09, ...design12])])('%s has a sentence and a next step', (code) => {
    const message = problemMessages[code];
    expect(message, `${code} has no entry in lib/problemMessages.ts`).toBeDefined();
    expect(typeof textAt(message!.text), `${message!.text} is not in the catalogue`).toBe('string');
    expect(message!.step).toBeTruthy();
  });

  it('falls back to the detail for a code it does not know, and to studio.internal for what is not a problem', () => {
    const unknown = describeProblem(new ApiError({ status: 422, code: 'model.context_length', title: 't', detail: 'Too long.', retryable: false }));
    expect(unknown).toMatchObject({ text: null, detail: 'Too long.', step: 'none' });
    expect(describeProblem(new Error('boom'))).toMatchObject({ code: 'studio.internal', text: 'problem.internal', step: 'retry' });
  });
});
