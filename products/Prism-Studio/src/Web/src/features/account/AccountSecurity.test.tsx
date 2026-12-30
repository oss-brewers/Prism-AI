import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { mockPassword } from '@/mocks/handlers';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

describe('Account: password and recovery codes', () => {
  it('changes the password, placing a wrong current password on its field', async () => {
    let sent: unknown;
    const { user } = renderApp('/me');
    await user.click(await screen.findByRole('button', { name: 'Change password' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change password' });
    await user.type(within(dialog).getByLabelText(/^Current password/), 'not it');
    await user.type(within(dialog).getByLabelText(/^New password/), 'short');
    await user.click(within(dialog).getByRole('button', { name: 'Change password' }));
    expect(await within(dialog).findByText('Use at least 12 characters.')).toBeInTheDocument();
    await user.type(within(dialog).getByLabelText(/^New password/), ' but long enough');
    await user.click(within(dialog).getByRole('button', { name: 'Change password' }));
    expect(await within(dialog).findByText('The current password is wrong.')).toBeInTheDocument();
    server.use(http.post(`${testOrigin}/api/v1/me/password`, async ({ request }) => {
      sent = await request.json();
      return new HttpResponse(null, { status: 204 });
    }));
    const current = within(dialog).getByLabelText(/^Current password/);
    await user.clear(current);
    await user.type(current, mockPassword);
    await user.click(within(dialog).getByRole('button', { name: 'Change password' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Change password' })).not.toBeInTheDocument());
    expect(sent).toEqual({ currentPassword: mockPassword, newPassword: 'short but long enough' });
  });

  it('makes new recovery codes after confirming and shows them once, with a download', async () => {
    const { user } = renderApp('/me');
    await user.click(await screen.findByRole('button', { name: 'Make new codes' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Make new recovery codes?' });
    await user.click(within(confirm).getByRole('button', { name: 'Make new codes' }));
    const codes = await screen.findByRole('alertdialog', { name: 'Your recovery codes' });
    expect((within(codes).getByLabelText('Value') as HTMLInputElement).value).toContain('zyxw-vuts');
    expect(within(codes).getByRole('button', { name: 'Download' })).toBeInTheDocument();
    await user.click(within(codes).getByRole('checkbox', { name: 'I have copied it' }));
    await user.click(within(codes).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog', { name: 'Your recovery codes' })).not.toBeInTheDocument());
  });

  it('offers no new recovery codes without a second factor', async () => {
    db.update('me', db.list('me')[0]!.id, { mfa: { enrolled: false, methods: [] } });
    renderApp('/me');
    expect(await screen.findByText('Set up an authenticator app or a passkey first.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Make new codes' })).toBeDisabled();
  });

  it('says why when new codes are refused', async () => {
    server.use(http.post(`${testOrigin}/api/v1/me/mfa/recovery-codes`, () => HttpResponse.json(
      { code: 'studio.mfa.not_enrolled', title: 'No second factor', status: 409, detail: 'There is no second factor.' },
      { status: 409, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/me');
    await user.click(await screen.findByRole('button', { name: 'Make new codes' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Make new recovery codes?' });
    await user.click(within(confirm).getByRole('button', { name: 'Make new codes' }));
    expect(await within(confirm).findByText('You have no second factor to change.')).toBeInTheDocument();
  });
});
