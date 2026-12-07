import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import { answer, problem, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderWithProviders } from '@/test/render';

import { DataRetentionPage, UsagePage } from './DataPages';

const totals = {
  calls: 3,
  failures: 1,
  inputTokens: 450,
  outputTokens: 30,
  cachedTokens: 0,
  reasoningTokens: 0,
  durationMilliseconds: 120,
  documents: 2,
  pages: 15,
  storageBytes: 3584,
};

const quotas = {
  workspace: 'ws_personal',
  quotas: [
    { kind: 'storage', used: 3584, softLimit: 4096, hardLimit: 8192, periodStart: null, state: 'ok', overridden: true },
    {
      kind: 'tokensPerMonth',
      used: 1000,
      softLimit: 800,
      hardLimit: 1000,
      periodStart: '2026-12-01',
      state: 'exceeded',
      overridden: false,
    },
  ],
};

function retention(category: string, value: number, change: Record<string, unknown> = {}) {
  return {
    category,
    setting: `retention.${category}`,
    unit: category === 'audit' ? 'months' : 'days',
    value,
    platformValue: value,
    overridden: false,
    workspaceMayOverride: category !== 'audit',
    description: 'A period.',
    ...change,
  };
}

describe('UsagePageTests', () => {
  it('shows the totals, the lines and the quotas of the workspace, with the export link, without accessibility violations', async () => {
    signedIn();
    const reads = answer('get', '/api/v1/workspaces/ws_personal/usage', {
      from: '2026-11-07',
      to: '2026-12-06',
      lines: [
        {
          day: '2026-12-06',
          feature: 'chat',
          provider: 'scripted',
          instance: 'main',
          model: 'scripted-chat',
          userId: null,
          calls: 3,
          failures: 1,
          inputTokens: 450,
          outputTokens: 30,
          cachedTokens: 0,
          reasoningTokens: 0,
          durationMilliseconds: 120,
          documents: 0,
          pages: 0,
          storageBytes: 0,
        },
        {
          day: '2026-12-06',
          feature: 'knowledge.upload',
          provider: 'knowledge',
          instance: '',
          model: '',
          userId: null,
          calls: 0,
          failures: 0,
          inputTokens: 0,
          outputTokens: 0,
          cachedTokens: 0,
          reasoningTokens: 0,
          durationMilliseconds: 0,
          documents: 2,
          pages: 15,
          storageBytes: 3584,
        },
      ],
      totals,
    });
    answer('get', '/api/v1/workspaces/ws_personal/quotas', quotas);

    const { container } = renderWithProviders(<UsagePage />);

    const sums = await screen.findByRole('region', { name: 'Totals of the period' });
    expect(within(sums).getByText('450')).toBeInTheDocument();
    expect(within(sums).getByText('3.5 kB')).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'knowledge.upload' })).toBeInTheDocument();
    expect(await screen.findByText('At the hard limit')).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'Tokens a month' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Export as CSV' })).toHaveAttribute(
      'href',
      expect.stringMatching(
        /^\/api\/v1\/workspaces\/ws_personal\/usage\/export\?from=\d{4}-\d{2}-\d{2}&to=\d{4}-\d{2}-\d{2}$/,
      ),
    );
    expect(new URL(reads[0]?.url ?? '').searchParams.get('from')).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('says so when a member who may not see the usage opens the page', async () => {
    signedIn();
    answer('get', '/api/v1/workspaces/ws_personal/usage', () =>
      problem(403, 'permission.denied', 'Only owners and admins see the usage.'),
    );
    answer('get', '/api/v1/workspaces/ws_personal/quotas', () =>
      problem(403, 'permission.denied', 'Only owners and admins see the usage.'),
    );

    renderWithProviders(<UsagePage />);

    expect(await screen.findByText('The usage could not be read.')).toBeInTheDocument();
    expect(await screen.findByText('The quotas could not be read.')).toBeInTheDocument();
  });
});

describe('DataRetentionPageTests', () => {
  it('sets a period of the workspace and goes back to the platforms, and leaves the audit log to the platform', async () => {
    signedIn();
    answer('get', '/api/v1/workspaces/ws_personal/retention', [
      retention('conversations', 45, { platformValue: 0, overridden: true }),
      retention('audit', 24),
    ]);
    answer('get', '/api/v1/workspaces/ws_personal/exports', []);
    const sets = answer('put', '/api/v1/workspaces/ws_personal/retention/conversations', []);
    const user = userEvent.setup();

    const { container } = renderWithProviders(<DataRetentionPage />);

    const field = await screen.findByRole('spinbutton', { name: /Conversations and agent sessions/ });
    await user.clear(field);
    await user.type(field, '30');
    await user.click(screen.getByRole('button', { name: 'Save the period of Conversations and agent sessions' }));
    await waitFor(() => {
      expect(sets).toHaveLength(1);
    });
    await user.click(
      screen.getByRole('button', { name: "Use the platform's period of Conversations and agent sessions" }),
    );
    await waitFor(() => {
      expect(sets).toHaveLength(2);
    });

    expect(await sets[0]?.json()).toEqual({ value: 30 });
    expect(await sets[1]?.json()).toEqual({ value: null });
    expect(screen.getByRole('spinbutton', { name: /Audit log/ })).toBeDisabled();
    expect(screen.getByText('Set for the whole platform.')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('starts an export and offers the download of a ready one until it expires', async () => {
    signedIn();
    answer('get', '/api/v1/workspaces/ws_personal/retention', []);
    answer('get', '/api/v1/workspaces/ws_personal/exports', [
      {
        operationId: 'op-ready',
        status: 'succeeded',
        downloadPath: '/api/v1/workspaces/ws_personal/exports/op-ready/download',
        expiresAt: '2026-12-07T09:00:00Z',
        sizeBytes: 2048,
        sections: { datasets: 3 },
        createdAt: '2026-12-06T09:00:00Z',
      },
      {
        operationId: 'op-old',
        status: 'expired',
        downloadPath: null,
        expiresAt: '2026-12-01T09:00:00Z',
        sizeBytes: 1024,
        sections: null,
        createdAt: '2026-11-30T09:00:00Z',
      },
    ]);
    const starts = answer(
      'post',
      '/api/v1/workspaces/ws_personal/exports',
      {
        operationId: 'op-new',
        status: 'running',
        downloadPath: null,
        expiresAt: null,
        sizeBytes: null,
        sections: null,
        createdAt: '2026-12-06T10:00:00Z',
      },
      202,
    );
    const user = userEvent.setup();

    renderWithProviders(<DataRetentionPage />);

    expect(await screen.findByRole('link', { name: /Download \(until/ })).toHaveAttribute(
      'href',
      '/api/v1/workspaces/ws_personal/exports/op-ready/download',
    );
    expect(screen.getByText('Expired')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Export the workspace' }));
    await waitFor(() => {
      expect(starts).toHaveLength(1);
    });
  });
});
