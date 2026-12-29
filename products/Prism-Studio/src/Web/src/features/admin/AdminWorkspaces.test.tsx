// Admin (design 12, section 6.13): only an operator reaches the area; workspaces with their state, owners and use, suspended after asking and
// resumed; the deployment's policy read-only.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

describe('AdminWorkspaces', () => {
  it('lets only an operator reach the area', async () => {
    const me = db.list('me')[0]!;
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({ ...me, isOperator: false })));
    renderApp('/admin/workspaces');
    expect(await screen.findByText("You don't have access to this")).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'Workspaces' })).not.toBeInTheDocument();
  });

  it('lists workspaces with their state, owners and use; suspends after asking and resumes', async () => {
    const { user } = renderApp('/admin/workspaces');
    const table = await screen.findByRole('table', { name: 'Workspaces' });
    const care = within(table).getAllByRole('row').find((r) => r.textContent?.includes('Customer care'))!;
    expect(care).toHaveTextContent('Dana Ilić');
    expect(care).toHaveTextContent('£182.40');
    expect(within(table).getAllByRole('row').find((r) => r.textContent?.includes('Finance operations'))).toHaveTextContent('—');
    await user.click(within(care).getByRole('button', { name: 'Suspend Customer care' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Suspend Customer care?' })).getByRole('button', { name: 'Suspend' }));
    await waitFor(() => expect(db.find('adminWorkspaces', 'default')!.state).toBe('suspended'));
    await user.click(await screen.findByRole('button', { name: 'Resume Customer care' }));
    await waitFor(() => expect(db.find('adminWorkspaces', 'default')!.state).toBe('active'));
  });

  it('shows the deployment\'s policy read-only', async () => {
    renderApp('/admin/policy');
    const policy = await screen.findByRole('region', { name: 'The deployment\'s policy' });
    expect(policy.textContent).toContain('"maxRisk": "Destructive"');
    expect(within(policy).queryByRole('textbox')).not.toBeInTheDocument();
  });
});
