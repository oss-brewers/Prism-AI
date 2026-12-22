import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import { answer, problem, profile, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderWithProviders } from '@/test/render';

import { QuotasPage } from './QuotasPage';

const quotas = {
  workspace: 'ws_team',
  quotas: [
    { kind: 'documents', used: 12, softLimit: 80, hardLimit: 100, periodStart: null, state: 'ok', overridden: true },
    {
      kind: 'tokensPerMonth',
      used: 500,
      softLimit: null,
      hardLimit: null,
      periodStart: '2026-12-01',
      state: 'ok',
      overridden: false,
    },
  ],
};

describe('QuotasPageTests', () => {
  it('shows a workspace quotas and sets the limits of one, without accessibility violations', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/quotas/ws_team', quotas);
    const sets = answer('put', '/api/v1/admin/quotas/ws_team/documents', quotas);
    const user = userEvent.setup();

    const { container } = renderWithProviders(<QuotasPage />);
    await user.type(screen.getByRole('textbox', { name: 'Workspace id' }), 'ws_team');
    await user.click(screen.getByRole('button', { name: 'Show quotas' }));
    const documents = await screen.findByRole('form', { name: 'Documents' });
    const hard = within(documents).getByRole('spinbutton', { name: 'Hard limit' });
    await user.clear(hard);
    await user.type(hard, '150');
    await user.click(within(documents).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(sets).toHaveLength(1);
    });

    expect(await sets[0]?.json()).toEqual({ softLimit: 80, hardLimit: 150 });
    expect(within(screen.getByRole('form', { name: 'Tokens a month' })).getByText('500 used')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('shows the problem of limits the server refuses', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/quotas/ws_team', quotas);
    answer('put', '/api/v1/admin/quotas/ws_team/documents', () =>
      problem(400, 'quota.invalid', 'Limits are 0 or more, and the soft limit is not above the hard one.'),
    );
    const user = userEvent.setup();

    renderWithProviders(<QuotasPage />);
    await user.type(screen.getByRole('textbox', { name: 'Workspace id' }), 'ws_team');
    await user.click(screen.getByRole('button', { name: 'Show quotas' }));
    const documents = await screen.findByRole('form', { name: 'Documents' });
    await user.click(within(documents).getByRole('button', { name: 'Save' }));

    expect(await within(documents).findByRole('alert')).toHaveTextContent('the soft limit is not above the hard one');
  });
});
