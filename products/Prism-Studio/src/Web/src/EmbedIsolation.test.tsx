// EmbedIsolation (L10, sections 2 and 12): the embedded chat's bundle imports nothing of the shell, the canvas or another feature than the
// conversation, and talks only to its own token's public routes, without the workspace's cookies.
import { readFileSync, existsSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { server } from '@/test/server';
import { web } from '@/test/contract';
import { EmbedRoot, publicTransport, siteTheme, tokenFromAddress } from './embed';

const src = join(web, 'src');

function resolveImport(from: string, spec: string): string | undefined {
  const base = spec.startsWith('@/') ? join(src, spec.slice(2)) : spec.startsWith('.') ? resolve(dirname(from), spec) : undefined;
  if (!base) return undefined;
  for (const candidate of [base, `${base}.ts`, `${base}.tsx`, join(base, 'index.ts'), join(base, 'index.tsx')]) {
    if (existsSync(candidate) && /\.(ts|tsx)$/.test(candidate)) return candidate;
  }
  return undefined;
}

/** Every module of the source the entry reaches by value (type-only imports bring no code). */
function reach(entry: string): Set<string> {
  const seen = new Set<string>();
  const queue = [entry];
  while (queue.length > 0) {
    const file = queue.pop()!;
    if (seen.has(file)) continue;
    seen.add(file);
    const text = readFileSync(file, 'utf8');
    const specs = [...text.matchAll(/^import\s+(?!type\s)[^'"]*?from\s+['"]([^'"]+)['"]/gm), ...text.matchAll(/^export\s+(?!type\s)[^'"]*?from\s+['"]([^'"]+)['"]/gm), ...text.matchAll(/import\(\s*['"]([^'"]+)['"]\s*\)/g)]
      .map((m) => m[1]!);
    for (const spec of specs) {
      const next = resolveImport(file, spec);
      if (next) queue.push(next);
    }
  }
  return seen;
}

describe('EmbedIsolation', () => {
  afterEach(() => window.history.replaceState(null, '', '/'));

  it('imports nothing of the shell, the canvas or another feature', () => {
    const files = [...reach(join(src, 'embed.tsx'))].map((f) => relative(src, f).replace(/\\/g, '/'));
    // The mock server is loaded in development only, behind import.meta.env.DEV.
    const offences = files.filter((f) => f.startsWith('app/') || f.startsWith('canvas/') || (f.startsWith('features/') && f !== 'features/chat/Conversation.tsx'));
    expect(offences).toEqual([]);
    expect(files).toContain('features/chat/Conversation.tsx');
  });

  it('takes its token from the address', () => {
    expect(tokenFromAddress({ search: '?token=pet_1', hash: '' })).toBe('pet_1');
    expect(tokenFromAddress({ search: '', hash: '#pet_2' })).toBe('pet_2');
    expect(tokenFromAddress({ search: '', hash: '' })).toBeUndefined();
  });

  it('builds only its token\'s public routes, without cookies', () => {
    const transport = publicTransport('pet_1');
    const request = transport.send({ text: 'Hi' }, 'ses_1')();
    expect(new URL(request.url).pathname).toBe('/api/v1/public/apps/pet_1/messages');
    expect(request.credentials).toBe('omit');
    expect(transport.cancel).toBeUndefined();
    expect(transport.decide).toBeUndefined();
  });

  it('takes the site\'s colour only when it is a colour', () => {
    expect(siteTheme({ brand: '#0f6cbd' }).colorBrandBackground).toBe('#0f6cbd');
    expect(siteTheme({ brand: 'red;}body{display:none' }).colorBrandBackground).not.toContain('display');
  });

  it('requests only its token\'s routes while a person chats', async () => {
    const requested: string[] = [];
    const listener = ({ request }: { request: Request }) => { requested.push(new URL(request.url).pathname); };
    server.events.on('request:start', listener);
    window.history.replaceState(null, '', '/embed.html?token=pet_91c2_demo');
    const user = userEvent.setup();
    render(<EmbedRoot />);
    expect(await screen.findByRole('heading', { name: 'Support chat' })).toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: 'Message' }), 'Hello{Enter}');
    expect(await screen.findByText('Hello from the embedded chat.')).toBeInTheDocument();
    server.events.removeListener('request:start', listener);
    expect(requested.length).toBeGreaterThanOrEqual(2);
    expect(requested.filter((p) => p.startsWith('/api/')).every((p) => p.startsWith('/api/v1/public/apps/pet_91c2_demo'))).toBe(true);
  });

  it('says so when it has no token', async () => {
    window.history.replaceState(null, '', '/embed.html');
    render(<EmbedRoot />);
    expect(await screen.findByRole('alert')).toHaveTextContent('This chat has no address');
  });
});
