import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { usePreferences } from '@/lib/preferences';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { slugify, timing } from './WorkspacesPage';

const poll = timing.provisioningPollMs;
beforeEach(() => { timing.provisioningPollMs = 20; });
afterEach(() => { timing.provisioningPollMs = poll; });

describe('Choosing a workspace', () => {
  it('lists the person\'s workspaces with their roles and states when there is no last one', async () => {
    const { router } = renderApp('/');
    await waitFor(() => expect(router.state.location.pathname).toBe('/workspaces'));
    const list = await screen.findByRole('list', { name: 'Your workspaces' });
    expect(within(list).getByRole('link', { name: /Customer care\s*Owner/ })).toHaveAttribute('href', '/w/default');
    await waitFor(() => expect(within(list).getByRole('link', { name: /Finance operations\s*Viewer/ })).toHaveTextContent('Provisioning'));
    await expectAccessible();
  });

  it('opens the last workspace straight away', async () => {
    usePreferences.getState().setLastWorkspace('finance');
    const { router } = renderApp('/');
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/finance'));
  });
});

describe('Creating a workspace', () => {
  it('derives the address from the name, then follows the operation to active', async () => {
    const { user, router } = renderApp('/workspaces');
    await user.click(await screen.findByRole('link', { name: 'Create workspace' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Create a workspace' })).toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Returns Desk');
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Address/ })).toHaveValue('returns-desk'));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Create workspace' })).toBeEnabled());
    await user.click(screen.getByRole('button', { name: 'Create workspace' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/workspaces/returns-desk/setup'));
    expect(await screen.findByRole('heading', { level: 1, name: 'Setting up Returns Desk' })).toBeInTheDocument();
    expect(await screen.findByText('Returns Desk is ready.')).toBeInTheDocument();
    const steps = screen.getByRole('list', { name: 'Steps' });
    expect(within(steps).getByText('Prism-Agents')).toBeInTheDocument();
    expect(within(steps).getByText('Ready to use')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Open Returns Desk' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/returns-desk'));
    expect(await screen.findByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
  });

  it('shows a failed step with what failed, when it is tried again, and Retry', async () => {
    const { user } = renderApp('/workspaces/new');
    await user.type(await screen.findByRole('textbox', { name: /^Name/ }), 'Will fail');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Create workspace' })).toBeEnabled());
    await user.click(screen.getByRole('button', { name: 'Create workspace' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Prism Gateway refused the tenant');
    expect(alert).toHaveTextContent('Studio tries again at');
    expect(within(screen.getByRole('list', { name: 'Steps' })).getByText('Failed')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Will fail is ready.')).toBeInTheDocument();
  });

  it('places a taken address on its field', async () => {
    const { user } = renderApp('/workspaces/new');
    await user.type(await screen.findByRole('textbox', { name: /^Name/ }), 'Anything');
    const slug = screen.getByRole('textbox', { name: /^Address/ });
    await user.clear(slug);
    await user.type(slug, 'finance');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Create workspace' })).toBeEnabled());
    await user.click(screen.getByRole('button', { name: 'Create workspace' }));
    expect(await screen.findByText('That address is taken.')).toBeInTheDocument();
  });

  it('makes an address from any name', () => {
    expect(slugify('Équipe Ventes — 2027')).toBe('equipe-ventes-2027');
  });
});
