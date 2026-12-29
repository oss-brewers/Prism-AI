// EmbedIsolation (L10, sections 2 and 12): the embedded chat's bundle imports nothing of the shell, the canvas or another feature than the
// conversation and a search app's page (T10.6), and talks only to its own token's public routes, with the visitor's cookie (T9.2), which the
// server scopes to them.
import { readFileSync, existsSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it } from 'vitest';
import { runStream } from '@/mocks/handlers';
import { hostileCorpus } from '@/test/hostile';
import { server, testOrigin } from '@/test/server';
import { web } from '@/test/contract';
import { EmbedRoot, publicSearchTransport, publicTransport, siteTheme, tokenFromAddress } from './embed';

/** The feature modules the embedded bundle may reach: the conversation and a search app's page, which import no other feature. */
const embeddable = ['features/chat/Conversation.tsx', 'features/context/SearchPage.tsx'];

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
    const offences = files.filter((f) => f.startsWith('app/') || f.startsWith('canvas/') || (f.startsWith('features/') && !embeddable.includes(f)));
    expect(offences).toEqual([]);
    expect(files).toContain('features/chat/Conversation.tsx');
    expect(files).toContain('features/context/SearchPage.tsx');
  });

  it('takes its token from the address', () => {
    expect(tokenFromAddress({ search: '?token=pet_1', hash: '' })).toBe('pet_1');
    expect(tokenFromAddress({ search: '', hash: '#pet_2' })).toBe('pet_2');
    expect(tokenFromAddress({ search: '', hash: '' })).toBeUndefined();
  });

  it('builds only its token\'s public routes, with the visitor\'s cookie of its own origin and no other site\'s', () => {
    const transport = publicTransport('pet_1');
    const request = transport.send({ text: 'Hi' }, 'ses_1')();
    expect(new URL(request.url).pathname).toBe('/api/v1/public/apps/pet_1/messages');
    expect(request.credentials).toBe('same-origin');
    expect(transport.cancel).toBeUndefined();
    expect(transport.decide).toBeUndefined();
  });

  it('builds a search app\'s searches only on its token\'s public route, with the visitor\'s cookie of its own origin', () => {
    const request = publicSearchTransport('pet/1')('refund policy', 2);
    const url = new URL(request.url);
    expect(url.pathname).toBe('/api/v1/public/apps/pet%2F1/search');
    expect(url.searchParams.get('q')).toBe('refund policy');
    expect(url.searchParams.get('page')).toBe('2');
    expect(request.method).toBe('GET');
    expect(request.credentials).toBe('same-origin');
    expect(request.headers.get('Accept')).toBe('text/event-stream');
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

  it('opens a search app\'s page and searches only through its own token\'s public route', async () => {
    const requested: string[] = [];
    const listener = ({ request }: { request: Request }) => { requested.push(new URL(request.url).pathname); };
    server.use(
      http.get(`${testOrigin}/api/v1/public/apps/:token`, () => HttpResponse.json({ name: 'Policy search', kind: 'search', attachments: { enabled: false } })),
      http.get(`${testOrigin}/api/v1/public/apps/:token/search`, ({ request }) => {
        const q = new URL(request.url).searchParams.get('q');
        const frames = [
          `id: 1\nevent: results\ndata: ${JSON.stringify({ query: q, page: 1, pageSize: 10, documents: [{ document: 'doc_refunds', documentName: 'Refund policy.pdf', dataset: 'ds', hits: 1, bestScore: 0.9, passages: [{ chunk: 'ch_1', text: 'Refunds are issued within 14 days.', pages: [3], positions: [], score: 0.9, url: null }] }] })}\n\n`,
          'event: summary.delta\ndata: {"text":"Within 14 days."}\n\n',
          `id: 2\nevent: summary.completed\ndata: ${JSON.stringify({ text: 'Within 14 days.', citations: [{ start: 0, end: 15, sources: [1] }], sources: [{ id: 1, documentName: 'Refund policy.pdf' }] })}\n\n`,
          'id: 3\nevent: done\ndata: {}\n\n',
        ];
        return new Response(frames.join(''), { headers: { 'Content-Type': 'text/event-stream' } });
      }),
    );
    server.events.on('request:start', listener);
    window.history.replaceState(null, '', '/embed.html?token=pet_search_demo');
    const user = userEvent.setup();
    render(<EmbedRoot />);
    expect(await screen.findByRole('heading', { name: 'Policy search' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Message' })).not.toBeInTheDocument();
    await user.type(await screen.findByRole('searchbox', { name: 'Search' }), 'refund{Enter}');
    expect(await screen.findByRole('group', { name: 'Refund policy.pdf' })).toHaveTextContent('Refunds are issued within 14 days.');
    expect(await screen.findByRole('link', { name: 'Source 1: Refund policy.pdf' })).toBeInTheDocument();
    server.events.removeListener('request:start', listener);
    const api = requested.filter((p) => p.startsWith('/api/'));
    expect(api).toEqual(['/api/v1/public/apps/pet_search_demo', '/api/v1/public/apps/pet_search_demo/search']);
  });

  // HostileContent, extended to what the public routes return (T9.2): an app's name and greeting and a streamed answer are text, whatever a builder
  // or a model put in them, and the site's colour is a colour or nothing.
  it('renders what the public routes return inert', async () => {
    const hostile = hostileCorpus.join('\n\n');
    server.use(
      http.get(`${testOrigin}/api/v1/public/apps/:token`, () => HttpResponse.json({ name: '<img src=x onerror="alert(1)">Shop', greeting: hostile, theme: { brand: 'red;}body{display:none' } })),
      http.post(`${testOrigin}/api/v1/public/apps/:token/messages`, () => runStream(hostile)),
    );
    window.history.replaceState(null, '', '/embed.html?token=pet_91c2_demo');
    const user = userEvent.setup();
    const { container } = render(<EmbedRoot />);
    expect(await screen.findByRole('heading', { name: '<img src=x onerror="alert(1)">Shop' })).toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: 'Message' }), 'Hello{Enter}');
    await screen.findAllByText(/alert/);
    for (const el of Array.from(container.querySelectorAll('*'))) {
      expect(['script', 'iframe', 'object', 'embed', 'img', 'form', 'style']).not.toContain(el.tagName.toLowerCase());
      for (const attr of Array.from(el.attributes)) expect(attr.name).not.toMatch(/^on/i);
    }
    expect(container.innerHTML).not.toMatch(/javascript:|vbscript:|data:text\/html|display:none/i);
  });

  it('says so when it has no token', async () => {
    window.history.replaceState(null, '', '/embed.html');
    render(<EmbedRoot />);
    expect(await screen.findByRole('alert')).toHaveTextContent('This chat has no address');
  });
});
