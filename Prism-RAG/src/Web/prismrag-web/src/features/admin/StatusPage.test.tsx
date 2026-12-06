import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { createQueryClient } from '@/app/AppProviders';
import { createRoutes } from '@/app/router';
import { answer, signedIn, profile } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderRoutes } from '@/test/render';

function renderStatus() {
  const queryClient = createQueryClient();
  return renderRoutes(createRoutes(queryClient), '/admin/status', queryClient);
}

function status(change: Record<string, unknown> = {}) {
  return {
    at: '2026-12-06T09:00:00Z',
    state: 'healthy',
    dependencies: [],
    hosts: [],
    queues: [],
    active: [],
    providers: [],
    ...change,
  };
}

describe('ProviderHealthPanelTests', () => {
  it('lists each instance with the state of its circuit, without accessibility violations', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/status', status());
    answer('get', '/api/v1/system/providers', [
      { instance: 'main', state: 'open', since: '2026-11-27T09:00:00Z' },
      { instance: 'local', state: 'half-open', since: '2026-11-27T09:01:00Z' },
      { instance: 'backup', state: 'closed', since: '2026-11-27T09:02:00Z' },
    ]);

    const { container } = renderStatus();

    expect(await screen.findByRole('cell', { name: 'main' })).toBeInTheDocument();
    expect(screen.getByText('Not called (circuit open)')).toBeInTheDocument();
    expect(screen.getByText('Being probed')).toBeInTheDocument();
    expect(screen.getByText('Answering')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('says when every provider is answering', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/status', status());
    answer('get', '/api/v1/system/providers', []);

    renderStatus();

    expect(await screen.findByText('Every model provider is answering.')).toBeInTheDocument();
  });
});

describe('StatusPageTests', () => {
  it('shows the dependencies, a missing host, the queues and the work in flight, without accessibility violations', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/system/providers', []);
    answer(
      'get',
      '/api/v1/admin/status',
      status({
        state: 'degraded',
        dependencies: [
          { name: 'database', provider: null, state: 'healthy', description: null, durationMilliseconds: 2.5 },
          {
            name: 'SearchIndex',
            provider: 'search.postgres',
            state: 'degraded',
            description: 'Slow answers.',
            durationMilliseconds: 40,
          },
        ],
        hosts: [
          {
            hostId: 'worker-1:20',
            kind: 'worker',
            roles: ['ingestion'],
            version: '1.2.3',
            startedAt: '2026-12-06T08:00:00Z',
            lastSeenAt: '2026-12-06T08:59:00Z',
            state: 'missing',
            queues: { ingestion: 4 },
          },
        ],
        queues: [
          {
            queue: 'ingestion',
            ready: 12,
            leased: 4,
            delayed: 0,
            deadLettered: 1,
            oldestReadySeconds: 95.5,
            error: null,
          },
        ],
        active: [{ kind: 'runs.agent', state: 'running', count: 3 }],
      }),
    );

    const { container } = renderStatus();

    expect(await screen.findByText('Overall: Degraded')).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'Slow answers.' })).toBeInTheDocument();
    expect(screen.getByText('Missing')).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'ingestion × 4' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '12' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '95.5 s' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'runs.agent (running)' })).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });
});
