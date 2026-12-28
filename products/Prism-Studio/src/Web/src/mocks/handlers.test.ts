import { describe, expect, it } from 'vitest';
import { api } from '@/api/client';
import { isApiError } from '@/api/problems';
import { openStream, type ServerEvent } from '@/api/sse';
import { buildRequest } from '@/api/client';
import { compile, match, noBehaviour } from './handlers';

const ws = { workspace: 'default' };

describe('the mock server', () => {
  it('splits a parameter from an action where the path does', () => {
    const { pattern } = compile('/api/v1/workspaces/{workspace}/solutions/{solution}:export');
    expect(pattern.exec('/api/v1/workspaces/default/solutions/support:export')?.slice(1)).toEqual(['default', 'support']);
    expect(match('POST', '/api/v1/workspaces/default/solutions:from-template')?.route.path).toBe('/api/v1/workspaces/{workspace}/solutions:from-template');
    expect(match('POST', '/api/v1/workspaces/default/solutions/support/designs/helper:activate')?.params).toEqual({ workspace: 'default', solution: 'support', design: 'helper' });
  });

  it('lists, pages, creates, changes and deletes from the seed', async () => {
    const first = await api.GET('/api/v1/workspaces/{workspace}/solutions', { params: { path: ws, query: { limit: 2 } } });
    expect(first.data!.items).toHaveLength(2);
    expect(first.data!.nextCursor).toBe('2');

    const created = await api.POST('/api/v1/workspaces/{workspace}/solutions', { params: { path: ws }, body: { name: 'Returns desk' } });
    expect(created.response.status).toBe(201);
    expect(created.data!.slug).toBe('returns-desk');

    const changed = await api.PATCH('/api/v1/workspaces/{workspace}/solutions/{solution}', {
      params: { path: { ...ws, solution: 'returns-desk' } }, body: { description: 'Returns.' },
    });
    expect(changed.data!.description).toBe('Returns.');

    await api.DELETE('/api/v1/workspaces/{workspace}/solutions/{solution}', { params: { path: { ...ws, solution: 'returns-desk' } } });
    const gone = await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}', { params: { path: { ...ws, solution: 'returns-desk' } } })
      .catch((e: unknown) => e);
    expect(isApiError(gone, 'studio.not_found')).toBe(true);
  });

  it('keeps a draft by its hash and refuses a stale save', async () => {
    const path = { ...ws, solution: 'support', design: 'intake' };
    const draft = await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', { params: { path } });
    const saved = await api.PUT('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', {
      params: { path }, body: { baseHash: draft.data!.documentHash, document: draft.data!.document },
    });
    expect(Number(saved.data!.revision)).toBe(Number(draft.data!.revision) + 1);

    const stale = await api.PUT('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft', {
      params: { path }, body: { baseHash: draft.data!.documentHash, document: draft.data!.document },
    }).catch((e: unknown) => e);
    expect(isApiError(stale, 'studio.design.draft_changed')).toBe(true);
  });

  it('fails on demand with the code asked for', async () => {
    const failure = await api.GET('/api/v1/workspaces/{workspace}/solutions', {
      params: { path: ws, query: { 'mock-fail': 'studio.rate_limited' } as never },
    }).catch((e: unknown) => e);
    expect(isApiError(failure, 'studio.rate_limited')).toBe(true);
    expect((failure as { problem: { retryAfterSeconds?: number } }).problem.retryAfterSeconds).toBe(2);
  });

  it('streams a run to its end', async () => {
    const events = await new Promise<ServerEvent[]>((resolve) => {
      const seen: ServerEvent[] = [];
      openStream(() => buildRequest('/api/v1/workspaces/default/apps/support-chat/sessions/new/messages', {
        method: 'POST', body: JSON.stringify({ text: 'Where is my refund?' }), headers: { 'Content-Type': 'application/json' },
      }), { onEvent: (e) => seen.push(e), onClose: () => resolve(seen) });
    });
    expect(events[0]!.event).toBe('run.started');
    expect(events.at(-1)!.event).toBe('run.completed');
    expect(events.filter((e) => e.event === 'content.delta').map((e) => (e.data as { text: string }).text).join(''))
      .toBe('Your refund was issued on 12 December.');
  });

  it('says which package serves a route it has no behaviour for', async () => {
    // Every action route has a behaviour by now; the answer a route without one would get is checked as it is made.
    const answer = noBehaviour({ method: 'POST', path: '/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:sample', servedBy: 'T10.3' });
    expect(answer.status).toBe(501);
    const body = await answer.json() as { code: string; title: string };
    expect(body.code).toBe('studio.plane.unsupported');
    expect(body.title).toContain('T10.3');
  });
});
