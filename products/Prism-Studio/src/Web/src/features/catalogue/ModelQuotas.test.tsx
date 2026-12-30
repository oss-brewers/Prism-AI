// The workspace's own quota cap (design 12, section 6.9; STU-OPS-2): the operator's limit beside each field; a cap saved on its own, apart from
// the model settings; a value above the operator's refused before sending, and the server's refusal placed on its field; only an
// administrator sees it.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

const asRole = (role: string) => server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({
  ...db.list('me')[0], workspaces: [{ id: 'wsp_default', slug: 'default', name: 'Customer care', role }],
})));

async function open() {
  const rendered = renderApp('/w/default/catalogue/models');
  await screen.findByRole('list', { name: 'Connections' });
  return { ...rendered, cap: await screen.findByRole('group', { name: 'Your workspace\'s own cap' }) };
}

describe('ModelQuotas', () => {
  it('shows the operator\'s limits and saves the cap on its own', async () => {
    const sent: unknown[] = [];
    server.use(http.put(/\/models\/quotas$/, async ({ request }) => { sent.push(await request.clone().json()); }));
    const { user, cap } = await open();
    const perDay = within(cap).getByRole('spinbutton', { name: 'Tokens a day' });
    expect(within(cap).getByText('At most 2,000,000, the operator\'s limit')).toBeInTheDocument();
    expect(within(cap).getByText('The operator sets no limit')).toBeInTheDocument();
    expect(within(cap).getByRole('spinbutton', { name: 'Cost a month (GBP)' })).toHaveValue(400);
    expect(within(cap).getByRole('button', { name: 'Save the cap' })).toBeDisabled();
    await user.type(perDay, '1000000');
    // The settings' own Save is not touched by the cap.
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    await user.click(within(cap).getByRole('button', { name: 'Save the cap' }));
    await waitFor(() => expect(sent).toEqual([{ tokensPerDay: 1_000_000, tokensPerMonth: null, costPerDay: null, costPerMonth: 400 }]));
    await waitFor(() => expect(db.find('modelQuotas', 'default')!.cap).toEqual({ tokensPerDay: 1_000_000, costPerMonth: 400 }));
    await waitFor(() => expect(within(cap).getByRole('button', { name: 'Save the cap' })).toBeDisabled());
  });

  it('refuses a cap above the operator\'s before sending it', async () => {
    const sent: unknown[] = [];
    server.use(http.put(/\/models\/quotas$/, async ({ request }) => { sent.push(await request.clone().json()); }));
    const { user, cap } = await open();
    const perMonth = within(cap).getByRole('spinbutton', { name: 'Cost a month (GBP)' });
    await user.clear(perMonth);
    await user.type(perMonth, '600');
    await user.type(within(cap).getByRole('spinbutton', { name: 'Tokens a day' }), '1.5');
    await user.click(within(cap).getByRole('button', { name: 'Save the cap' }));
    expect(await within(cap).findByText(/The operator allows at most £500/)).toBeInTheDocument();
    expect(within(cap).getByText('Use a whole number, 0 or more.')).toBeInTheDocument();
    expect(sent).toEqual([]);
  });

  it('places the server\'s refusal on its field', async () => {
    server.use(http.put(/\/models\/quotas$/, () => HttpResponse.json({
      type: 'x', title: 'Above', status: 400, code: 'studio.policy.exceeds_deployment', detail: 'The workspace\'s quotas cannot be above the operator\'s.',
      errors: [{ field: 'tokensPerMonth', code: 'exceeds_deployment', message: 'The operator allows 30000000.' }],
    }, { status: 400, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user, cap } = await open();
    await user.type(within(cap).getByRole('spinbutton', { name: 'Tokens a month' }), '35000000');
    await user.click(within(cap).getByRole('button', { name: 'Save the cap' }));
    expect(await within(cap).findByText('The operator allows 30000000.')).toBeInTheDocument();
    // On its field, and not again as a problem below the fields.
    expect(cap.querySelector('[data-state="error"]')).toBeNull();
  });

  it('is not shown to a builder', async () => {
    asRole('builder');
    renderApp('/w/default/catalogue/models');
    await screen.findByRole('list', { name: 'Connections' });
    await new Promise((r) => setTimeout(r, 50));
    expect(screen.queryByRole('group', { name: 'Your workspace\'s own cap' })).not.toBeInTheDocument();
  });
});
