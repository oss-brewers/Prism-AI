// Provisioning tokens (L08, section 3.2; design 12, section 6.13): the operator lists them with their state, reads the SCIM address on the
// page at all times and copies it, makes a token whose secret is shown once, with the address beside it, and dropped when the dialog closes,
// has the server's refusal placed on its field, and revokes one after a confirmation that says what stops; a failed revoke says why and
// changes nothing; a server without the address's route shows the tokens all the same.
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { problem } from '@/mocks/handlers';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

const rowOf = (table: HTMLElement, text: string) => within(table).getAllByRole('row').find((r) => r.textContent?.includes(text))!;

describe('ProvisioningTokens', () => {
  it('lists the tokens with their state, never their secret', async () => {
    renderApp('/admin/provisioning');
    const table = await screen.findByRole('table', { name: 'Provisioning tokens' });
    const inUse = rowOf(table, 'Company directory');
    expect(inUse).toHaveTextContent('Starts with Qm4tT9xKp2Lw');
    expect(inUse).toHaveTextContent('Active');
    expect(inUse).toHaveTextContent('Never');
    expect(rowOf(table, 'Old directory')).toHaveTextContent('Revoked');
    expect(screen.getByRole('tab', { name: 'Provisioning' })).toHaveAttribute('aria-selected', 'true');
    await expectAccessible();
  });

  it('shows the SCIM address on the page at all times, with Copy', async () => {
    const { user } = renderApp('/admin/provisioning');
    await screen.findByRole('table', { name: 'Provisioning tokens' });
    // No token is being made: the address is there without one.
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(await screen.findByRole('textbox', { name: 'SCIM address' })).toHaveValue(`${testOrigin}/api/v1/scim/v2`);
    expect(screen.getByRole('textbox', { name: 'SCIM address' })).toHaveAttribute('readonly');
    await user.click(screen.getByRole('button', { name: 'Copy the SCIM address' }));
    expect(await screen.findByRole('button', { name: 'Copied the SCIM address' })).toBeInTheDocument();
    expect(await navigator.clipboard.readText()).toBe(`${testOrigin}/api/v1/scim/v2`);
    await expectAccessible();
  });

  it('shows the tokens without the address when the server has no route for it', async () => {
    let answered = false;
    server.use(http.get(`${testOrigin}/api/v1/admin/scim`, () => { answered = true; return new HttpResponse(null, { status: 404 }); }));
    renderApp('/admin/provisioning');
    expect(await screen.findByRole('table', { name: 'Provisioning tokens' })).toHaveTextContent('Company directory');
    await waitFor(() => expect(answered).toBe(true));
    expect(screen.queryByRole('textbox', { name: 'SCIM address' })).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('says in place that the address could not be read, the tokens still showing, and reads it again on asking', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/scim`, () => problem('studio.internal', 'Boom.', 500), { once: true }));
    const { user } = renderApp('/admin/provisioning');
    expect(await screen.findByRole('table', { name: 'Provisioning tokens' })).toHaveTextContent('Company directory');
    expect(await screen.findByText('Something went wrong on our side.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('textbox', { name: 'SCIM address' })).toHaveValue(`${testOrigin}/api/v1/scim/v2`);
  });

  it('makes a token: the secret and the SCIM address are shown once, and dropped on close', async () => {
    const { user } = renderApp('/admin/provisioning');
    await screen.findByRole('table', { name: 'Provisioning tokens' });
    await user.click(screen.getByRole('button', { name: 'Make a token' }));
    const form = await screen.findByRole('dialog', { name: 'Make a token' });
    expect(within(form).getByRole('button', { name: 'Make token' })).toBeDisabled();
    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'New directory');
    // A day that has passed: the server refuses it on its field, and the dialog stays.
    fireEvent.change(within(form).getByLabelText(/^Stops working after/), { target: { value: '2020-01-01' } });
    await user.click(within(form).getByRole('button', { name: 'Make token' }));
    expect(await within(form).findByText('Choose a time in the future.')).toBeInTheDocument();
    expect(db.list('scimTokens')).toHaveLength(2);
    fireEvent.change(within(form).getByLabelText(/^Stops working after/), { target: { value: '' } });
    await user.click(within(form).getByRole('button', { name: 'Make token' }));

    const secret = await screen.findByRole('alertdialog', { name: 'Your new provisioning token' });
    const value = (within(secret).getByRole('textbox', { name: 'Value' }) as HTMLInputElement).value;
    expect(value).toMatch(/^pst_[A-Za-z0-9]{12}_/);
    expect(within(secret).getByRole('textbox', { name: /^SCIM address/ })).toHaveValue(`${testOrigin}/api/v1/scim/v2`);
    expect(within(secret).getByRole('button', { name: 'Copy the SCIM address' })).toBeInTheDocument();
    expect(within(secret).getByRole('button', { name: 'Close' })).toBeDisabled();
    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(document.body.textContent).not.toContain(value);
    expect([...document.querySelectorAll('input')].some((i) => i.value === value)).toBe(false);

    const made = rowOf(await screen.findByRole('table', { name: 'Provisioning tokens' }), 'New directory');
    expect(made).toHaveTextContent('Active');
    expect(made).toHaveTextContent('Not used yet');
    expect(db.list('scimTokens').find((t) => t.name === 'New directory')).toMatchObject({ expiresAt: null, revokedAt: null });
  });

  it('revokes a token after a confirmation that says what stops', async () => {
    const { user } = renderApp('/admin/provisioning');
    const table = await screen.findByRole('table', { name: 'Provisioning tokens' });
    await user.click(within(table).getByRole('button', { name: 'Actions for Company directory' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Revoke token' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Revoke Company directory?' });
    expect(dialog).toHaveTextContent('can no longer add, change or remove people and groups');
    await user.click(within(dialog).getByRole('button', { name: 'Revoke token' }));
    await waitFor(() => expect(db.list('scimTokens').find((t) => t.name === 'Company directory')!.revokedAt).not.toBeNull());
    await waitFor(() => expect(rowOf(screen.getByRole('table', { name: 'Provisioning tokens' }), 'Company directory')).toHaveTextContent('Revoked'));
    expect(await screen.findByText('Company directory revoked')).toBeInTheDocument();
  });

  it('says why a revoke failed, in its dialog, and changes nothing', async () => {
    server.use(http.delete(`${testOrigin}/api/v1/admin/scim/tokens/:id`, () => problem('studio.scim_token.not_found', 'There is no provisioning token with this id.', 404)));
    const { user } = renderApp('/admin/provisioning');
    const table = await screen.findByRole('table', { name: 'Provisioning tokens' });
    await user.click(within(table).getByRole('button', { name: 'Actions for Company directory' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Revoke token' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Revoke Company directory?' });
    await user.click(within(dialog).getByRole('button', { name: 'Revoke token' }));
    expect(await within(dialog).findByText('This provisioning token no longer exists.')).toBeInTheDocument();
    expect(db.list('scimTokens').find((t) => t.name === 'Company directory')!.revokedAt).toBeNull();
  });

  it('says so when the list cannot be read, and reads it again on asking', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/scim/tokens`, () => problem('studio.internal', 'Boom.', 500), { once: true }));
    const { user } = renderApp('/admin/provisioning');
    await user.click(await screen.findByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('table', { name: 'Provisioning tokens' })).toHaveTextContent('Company directory');
  });
});
