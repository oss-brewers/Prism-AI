// The policy editor (design 12, section 6.12; L08, section 4): a value beyond the deployment's bound cannot be chosen; the policy in force
// beside each field; studio.policy.exceeds_deployment lands on its field; a stale If-Match asks to review; Save lists the affected apps first;
// each component's state; the history with what each version changed; and Access, which asks a second factor of the members: the deployment's
// rule cannot be lifted, asking it warns first of who is refused, and warns a person who has none that they are refused too.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';
import { changedPaths } from './PolicyPage';

async function open() {
  const rendered = renderApp('/w/default/settings/policy');
  await screen.findByRole('form', { name: 'Policy' });
  return rendered;
}

describe('PolicyEditor', () => {
  it('cannot choose a value beyond the deployment\'s bound, and shows the bound and the policy in force', async () => {
    db.update('policies', 'default', { deployment: { ...(db.find('policies', 'default')!.deployment as object), maxRisk: 'StateChanging' } });
    const { user } = await open();
    const risk = screen.getByRole('combobox', { name: 'Highest risk allowed' });
    expect(within(risk).getByRole('option', { name: 'Destructive' })).toBeDisabled();
    expect(within(risk).getByRole('option', { name: 'Read-only' })).toBeEnabled();
    const steps = screen.getByRole('spinbutton', { name: 'Steps' });
    expect(steps).toHaveAttribute('max', '50');
    expect(steps.closest('div')!.parentElement).toHaveTextContent('Deployment: 50');
    expect(steps.closest('div')!.parentElement).toHaveTextContent('In force: 40');
    await user.clear(steps);
    await user.type(steps, '60');
    expect(await screen.findByText('The deployment allows at most 50.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save the policy' })).toBeDisabled();
  });

  it('places studio.policy.exceeds_deployment on its field', async () => {
    server.use(http.put(/\/policy$/, () => HttpResponse.json(
      { title: 'Wider than the deployment', status: 400, code: 'studio.policy.exceeds_deployment', retryable: false, errors: [{ field: 'limitCeiling.maxCost', code: 'exceeds_deployment', message: 'The deployment allows a cost of at most 5.' }] },
      { status: 400, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = await open();
    const cost = screen.getByRole('spinbutton', { name: 'Cost' });
    await user.clear(cost);
    await user.type(cost, '4');
    await user.click(screen.getByRole('button', { name: 'Save the policy' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Save the policy?' })).getByRole('button', { name: 'Save the policy' }));
    expect(await screen.findByText('The deployment allows a cost of at most 5.')).toBeInTheDocument();
  });

  it('asks to review when the policy changed meanwhile', async () => {
    const { user } = await open();
    db.update('policies', 'default', { version: 3 });
    await user.click(screen.getByRole('switch', { name: 'A second person approves each publication' }));
    await user.click(screen.getByRole('button', { name: 'Save the policy' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Save the policy?' })).getByRole('button', { name: 'Save the policy' }));
    expect(await screen.findByText('Someone else changed the policy while you were editing.')).toBeInTheDocument();
  });

  it('lists the live apps a change affects before saving it with its version', async () => {
    let ifMatch: string | null = null;
    server.use(http.put(/\/policy$/, async ({ request }) => {
      ifMatch = request.headers.get('If-Match');
      const row = db.find('policies', 'default')!;
      return HttpResponse.json({ version: 3, policy: await request.json(), effective: row.deployment, deployment: row.deployment, projection: [] });
    }));
    const { user } = await open();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Highest risk allowed' }), 'ReadOnly');
    await user.click(screen.getByRole('button', { name: 'Save the policy' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Save the policy?' });
    expect(within(confirm).getByRole('list', { name: 'Affected apps' })).toHaveTextContent('triage-api, version 7 (tools.maxRisk)');
    await user.click(within(confirm).getByRole('button', { name: 'Save the policy' }));
    await waitFor(() => expect(ifMatch).toBe('"2"'));
    expect(await screen.findByText('Policy version 3 saved')).toBeInTheDocument();
  });

  it('asks a second factor of the members, saying first who is refused until they set one up', async () => {
    const { user } = await open();
    const factor = screen.getByRole('switch', { name: 'Members sign in with a second factor' });
    expect(factor).not.toBeChecked();
    expect(factor).toBeEnabled();
    const row = factor.closest('div')!.parentElement!.parentElement!;
    expect(row).toHaveTextContent('In force: not required');
    expect(row).not.toHaveTextContent('Deployment:');
    expect(screen.queryByText(/members who have no second factor are refused/)).not.toBeInTheDocument();
    await user.click(factor);
    expect(screen.getByText(/Once this is saved, members who have no second factor are refused until they set one up in their account\./)).toBeInTheDocument();
    // The person saving has one, so nothing is said of them.
    expect(screen.queryByText(/You have no second factor yourself/)).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Save the policy' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Save the policy?' });
    expect(confirm).toHaveTextContent('No live app is affected.');
    expect(confirm).toHaveTextContent('members who have no second factor are refused until they set one up');
    await user.click(within(confirm).getByRole('button', { name: 'Save the policy' }));
    expect(await screen.findByText('Policy version 3 saved')).toBeInTheDocument();
    expect(db.find('policies', 'default')!.policy).toMatchObject({ access: { requireSecondFactor: true }, tools: { maxRisk: 'StateChanging' } });
    await waitFor(() => expect(screen.getByRole('switch', { name: 'Members sign in with a second factor' }).closest('div')!.parentElement!.parentElement).toHaveTextContent('In force: required'));
    // In force now: switching it is no longer a start, and warns of nothing.
    expect(screen.getByRole('switch', { name: 'Members sign in with a second factor' })).toBeChecked();
    expect(screen.queryByText(/members who have no second factor are refused/)).not.toBeInTheDocument();
  });

  it('cannot lift the second factor the deployment asks of every workspace', async () => {
    db.update('policies', 'default', { deployment: { ...(db.find('policies', 'default')!.deployment as object), requireSecondFactor: true } });
    await open();
    const factor = screen.getByRole('switch', { name: 'Members sign in with a second factor' });
    expect(factor).toBeChecked();
    expect(factor).toBeDisabled();
    const row = factor.closest('div')!.parentElement!.parentElement!;
    expect(row).toHaveTextContent('Deployment: always required');
    expect(row).toHaveTextContent('In force: required');
    expect(screen.queryByText(/members who have no second factor are refused/)).not.toBeInTheDocument();
  });

  it('warns a person who has no second factor that they are refused too, and shows them out once it is saved', async () => {
    db.update('me', 'usr_dana', { mfa: { enrolled: false, methods: [] } });
    const { user } = await open();
    await user.click(screen.getByRole('switch', { name: 'Members sign in with a second factor' }));
    expect(screen.getByText('You have no second factor yourself, so you will be refused too.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Set one up in your account first' })).toHaveAttribute('href', '/me');
    await user.click(screen.getByRole('button', { name: 'Save the policy' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Save the policy?' });
    expect(confirm).toHaveTextContent('You have no second factor yourself, so you will be refused too.');
    await user.click(within(confirm).getByRole('button', { name: 'Save the policy' }));
    // The workspace refuses them from the next read on: the guard says what it asks, with the way to the account.
    expect(await screen.findByRole('heading', { name: 'This workspace asks for a second factor' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Set up a second factor' })).toHaveAttribute('href', '/me');
  });

  it('shows each component\'s state and the history with what changed', async () => {
    await open();
    const components = screen.getByRole('region', { name: 'Where it is in effect' });
    expect(components).toHaveTextContent('agents');
    expect(components).toHaveTextContent('Not yet in effect');
    expect(components).toHaveTextContent('Prism AI Workflow did not answer; retrying.');
    const history = await screen.findByRole('region', { name: 'History' });
    expect(await within(history).findByText(/Changed: limitCeiling.maxCost, limitCeiling.maxSteps, tools.maxRisk/)).toBeInTheDocument();
    expect(changedPaths({ a: 1, b: { c: 2 } }, { a: 1, b: { c: 3 } })).toEqual(['b.c']);
  });
});
