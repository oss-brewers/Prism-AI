// Keys and embed tokens (design 12, section 6.12): a new key shown once and gone after its dialog; a stale key marked; an embed token made
// for an app with checked origins; Revoke after asking.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { isStale } from './KeysPage';

describe('Keys', () => {
  it('shows a new key once and drops it after the dialog', async () => {
    const { user } = renderApp('/w/default/settings/keys');
    const keys = await screen.findByRole('list', { name: 'Keys' });
    expect(keys).toHaveTextContent('Billing backend');
    expect(keys).toHaveTextContent('Stale');
    await user.click(screen.getByRole('button', { name: 'Make a key' }));
    const form = await screen.findByRole('dialog', { name: 'Make a key' });
    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Nightly export');
    await user.click(within(form).getByRole('checkbox', { name: 'Triage API' }));
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    const secret = await screen.findByRole('alertdialog', { name: 'Your new key' });
    const value = (within(secret).getByRole('textbox') as HTMLInputElement).value;
    expect(value).toMatch(/^psk_/);
    expect(db.list('keys').find((k) => k.name === 'Nightly export')).toMatchObject({ apps: ['app_api'] });
    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(document.body.textContent).not.toContain(value);
    expect([...document.querySelectorAll('input')].some((i) => i.value === value)).toBe(false);
    expect(await within(screen.getByRole('list', { name: 'Keys' })).findByText('Nightly export')).toBeInTheDocument();
  });

  it('marks a key stale after 90 days without use', () => {
    const now = Date.parse('2026-12-26T00:00:00Z');
    expect(isStale({ createdAt: '2026-08-01T00:00:00Z' }, now)).toBe(true);
    expect(isStale({ createdAt: '2026-08-01T00:00:00Z', lastUsedAt: '2026-12-01T00:00:00Z' }, now)).toBe(false);
    expect(isStale({ createdAt: '2026-11-01T00:00:00Z' }, now)).toBe(false);
  });

  it('makes an embed token with checked origins and revokes one after asking', async () => {
    const { user } = renderApp('/w/default/settings/keys');
    await user.click(await screen.findByRole('button', { name: 'Make an embed token' }));
    const form = await screen.findByRole('dialog', { name: 'Make an embed token' });
    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Intranet');
    await user.type(within(form).getByRole('textbox', { name: /Sites that may embed it/ }), 'intranet');
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    expect(await within(form).findByText('Enter at least one origin, each like https://help.example.com.')).toBeInTheDocument();
    await user.clear(within(form).getByRole('textbox', { name: /Sites that may embed it/ }));
    await user.type(within(form).getByRole('textbox', { name: /Sites that may embed it/ }), 'https://intranet.example.com');
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    const secret = await screen.findByRole('alertdialog', { name: 'Your new embed token' });
    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    await user.click(await screen.findByRole('button', { name: 'Revoke Help centre' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Revoke Help centre?' })).getByRole('button', { name: 'Revoke' }));
    await waitFor(() => expect(db.list('embedTokens').some((e) => e.name === 'Help centre')).toBe(false));
  });

  it('keeps retention in days, empty for until deleted', async () => {
    const { user } = renderApp('/w/default/settings/retention');
    const runs = await screen.findByRole('spinbutton', { name: /Keep runs for/ });
    expect(runs).toHaveValue(90);
    expect(screen.getByRole('spinbutton', { name: /Keep transcripts for/ })).toHaveValue(null);
    await user.clear(runs);
    await user.type(runs, '0');
    expect(await screen.findByText('Enter a whole number of days, at least 1.')).toBeInTheDocument();
    await user.clear(runs);
    await user.type(runs, '30');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(db.find('retention', 'default')!.runsDays).toBe(30));
  });
});
