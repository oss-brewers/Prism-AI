// A new embed token or key (L10, section 12): shown once in its dialog, copied from there, and dropped when the dialog closes; the list shows
// only its prefix and its origins.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';

describe('OneTimeSecret', () => {
  it('shows a new embed token once and drops it on close', async () => {
    const { user } = renderApp('/w/default/apps/support-chat/access');
    const tokens = await screen.findByRole('list', { name: 'Embed tokens' });
    expect(tokens).toHaveTextContent('Help centre');
    await user.click(screen.getByRole('button', { name: 'Make an embed token' }));
    const form = await screen.findByRole('dialog', { name: 'Make an embed token' });
    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Partner portal');
    await user.type(within(form).getByRole('textbox', { name: /Sites that may embed it/ }), 'not a site');
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    expect(await within(form).findByText(/Not valid: not a site/)).toBeInTheDocument();
    await user.clear(within(form).getByRole('textbox', { name: /Sites that may embed it/ }));
    await user.type(within(form).getByRole('textbox', { name: /Sites that may embed it/ }), 'https://partners.example.com');
    await user.click(within(form).getByRole('button', { name: 'Make' }));

    const secret = await screen.findByRole('alertdialog', { name: 'Your new embed token' });
    const value = (within(secret).getByRole('textbox') as HTMLInputElement).value;
    expect(value).toMatch(/^pet_/);
    expect(db.list('embedTokens').find((e) => e.name === 'Partner portal')).toMatchObject({ origins: ['https://partners.example.com'] });

    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(document.body.textContent).not.toContain(value);
    expect([...document.querySelectorAll('input')].some((i) => i.value === value)).toBe(false);
    expect(await within(screen.getByRole('list', { name: 'Embed tokens' })).findByText('Partner portal')).toBeInTheDocument();
  });

  it('makes a key for the app and shows it once', async () => {
    const { user } = renderApp('/w/default/apps/triage-api/access');
    expect(await screen.findByRole('list', { name: 'Keys' })).toHaveTextContent('Billing backend');
    await user.click(screen.getByRole('button', { name: 'Make a key' }));
    const form = await screen.findByRole('dialog', { name: 'Make a key' });
    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Reporting');
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    const secret = await screen.findByRole('alertdialog', { name: 'Your new key' });
    expect((within(secret).getByRole('textbox') as HTMLInputElement).value).toMatch(/^psk_/);
    expect(db.list('keys').find((k) => k.name === 'Reporting')).toMatchObject({ apps: ['app_api'] });
  });
});
