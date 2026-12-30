// Sandbox profiles (design 12, section 6.9): a profile added and changed within the policy in force, whose widest limits are shown beside each
// field and refused beyond; the server's "outside policy" placed on its field; a profile's isolation checked; a profile deleted after a
// confirmation; a profile's live versions shown on its card, named before it is deleted, and named again by the server's refusal; a builder
// reads the profiles and changes nothing.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';
import { isolationRank, secondsOf, timeSpanOf } from './SandboxProfiles';

const asRole = (role: string) => server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({
  ...db.list('me')[0], workspaces: [{ id: 'wsp_default', slug: 'default', name: 'Customer care', role }],
})));

async function openAdd() {
  const rendered = renderApp('/w/default/catalogue/sandboxes');
  await screen.findByRole('region', { name: 'standard' });
  await waitFor(() => expect(screen.getByRole('button', { name: 'Add a profile' })).toBeEnabled());
  await rendered.user.click(screen.getByRole('button', { name: 'Add a profile' }));
  return { ...rendered, dialog: await screen.findByRole('dialog', { name: 'Add a profile' }) };
}

describe('SandboxProfiles', () => {
  it('reads a time span either way and writes the one the server reads', () => {
    expect(secondsOf('00:00:30')).toBe(30);
    expect(secondsOf('1.02:00:00')).toBe(93_600);
    expect(secondsOf('PT2M')).toBe(120);
    expect(secondsOf('nonsense')).toBeUndefined();
    expect(timeSpanOf(90)).toBe('00:01:30');
    expect(timeSpanOf(90_061)).toBe('1.01:01:01');
    expect(isolationRank('virtualmachine')).toBe(2);
    expect(isolationRank('process')).toBe(-1);
  });

  it('adds a profile within the policy, with the policy\'s widest limits beside each field', async () => {
    const { user, dialog } = await openAdd();
    expect(within(dialog).getByText('At most 4, the policy\'s limit')).toBeInTheDocument();
    expect(within(dialog).getByText(/At most 5 min/)).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'batch');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'Isolation' }), 'VirtualMachine');
    await user.type(within(dialog).getByRole('spinbutton', { name: 'Processors' }), '2');
    await user.type(within(dialog).getByRole('spinbutton', { name: 'Memory, in MB' }), '512');
    await user.type(within(dialog).getByRole('spinbutton', { name: 'Time limit, in seconds' }), '90');
    await user.type(within(dialog).getByRole('spinbutton', { name: 'Output, in KB' }), '64');
    await user.type(within(dialog).getByRole('textbox', { name: 'Destinations it may reach' }), 'api.example.com:443');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(db.list('sandboxes').find((x) => x.slug === 'batch')).toMatchObject({
      isolation: 'VirtualMachine', limits: { processors: 2, memoryBytes: 512 * 1024 * 1024, wallClock: '00:01:30', outputBytes: 64 * 1024 }, allowedDestinations: ['api.example.com:443'], idleLimitSeconds: 300,
    }));
    expect(await screen.findByRole('region', { name: 'batch' })).toHaveTextContent('Within policy');
  });

  it('refuses a limit beyond the policy, or none where the policy has one, before sending anything', async () => {
    const sent: unknown[] = [];
    server.use(http.put(/\/sandboxes\/[^/]+$/, async ({ request }) => { sent.push(await request.clone().json()); }));
    const { user, dialog } = await openAdd();
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'huge');
    await user.type(within(dialog).getByRole('spinbutton', { name: 'Processors' }), '8');
    await user.type(within(dialog).getByRole('textbox', { name: 'Destinations it may reach' }), 'not a host');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('The policy allows at most 4.')).toBeInTheDocument();
    expect(within(dialog).getByText(/Give a limit: the policy allows at most 2/)).toBeInTheDocument();
    expect(within(dialog).getByText('not a host isn\'t a destination. Use host:port.')).toBeInTheDocument();
    expect(sent).toEqual([]);
  });

  it('places the server\'s "outside policy" on its field', async () => {
    server.use(http.put(/\/sandboxes\/[^/]+$/, () => HttpResponse.json({
      type: 'x', title: 'Outside', status: 422, code: 'studio.catalogue.outside_policy', detail: 'The profile is outside the workspace\'s policy.',
      errors: [{ field: 'sandbox.minimumIsolation', code: 'outside_policy', message: 'sandbox.minimumIsolation is VirtualMachine, above UserSpaceKernel' }],
    }, { status: 422, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/catalogue/sandboxes');
    const standard = await screen.findByRole('region', { name: 'standard' });
    await waitFor(() => expect(within(standard).getByRole('button', { name: 'Edit standard' })).toBeEnabled());
    await user.click(within(standard).getByRole('button', { name: 'Edit standard' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit standard' });
    expect(within(dialog).queryByRole('textbox', { name: /^Name/ })).not.toBeInTheDocument();
    expect(within(dialog).getByRole('spinbutton', { name: 'Time limit, in seconds' })).toHaveValue(30);
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('sandbox.minimumIsolation is VirtualMachine, above UserSpaceKernel')).toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: 'Edit standard' })).toBeInTheDocument();
  });

  it('checks the isolation the provider gives, and says when it cannot', async () => {
    const { user } = renderApp('/w/default/catalogue/sandboxes');
    const standard = await screen.findByRole('region', { name: 'standard' });
    await user.click(await within(standard).findByRole('button', { name: 'Check isolation' }));
    expect(await within(standard).findByText('The provider gives A kernel in user space and answers.')).toBeInTheDocument();
    server.use(http.post(/\/sandboxes\/networked:probe$/, () => HttpResponse.json(
      { type: 'x', title: 'No plane', status: 501, code: 'studio.plane.unsupported', detail: 'This host has no agent plane.' },
      { status: 501, headers: { 'Content-Type': 'application/problem+json' } },
    )));
    const networked = screen.getByRole('region', { name: 'networked' });
    await user.click(within(networked).getByRole('button', { name: 'Check isolation' }));
    expect(await within(networked).findByRole('alert')).toBeInTheDocument();
  });

  it('deletes a profile after a confirmation that says what stops', async () => {
    const { user } = renderApp('/w/default/catalogue/sandboxes');
    const networked = await screen.findByRole('region', { name: 'networked' });
    await user.click(within(networked).getByRole('button', { name: 'Delete networked' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete networked?' });
    expect(confirm).toHaveTextContent('designs that name it won\'t publish');
    await user.click(within(confirm).getByRole('button', { name: 'Delete profile' }));
    await waitFor(() => expect(screen.queryByRole('region', { name: 'networked' })).not.toBeInTheDocument());
    expect(db.list('sandboxes').some((x) => x.slug === 'networked')).toBe(false);
  });

  it('shows the live versions that use a profile, names them before deleting, and shows the refusal with its versions', async () => {
    const { user } = renderApp('/w/default/catalogue/sandboxes');
    const standard = await screen.findByRole('region', { name: 'standard' });
    expect(standard).toHaveTextContent('Live versions use it: support/refund-agent@3');
    expect(within(standard).getByRole('link', { name: 'support/refund-agent@3' })).toHaveAttribute('href', '/w/default/solutions/support/designs/refund-agent');
    expect(screen.getByRole('region', { name: 'networked' })).toHaveTextContent('No live version uses it.');

    await user.click(within(standard).getByRole('button', { name: 'Delete standard' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete standard?' });
    expect(confirm).toHaveTextContent("It can't be deleted while a live version uses it. Set another version live first: support/refund-agent@3");
    expect(within(confirm).queryByRole('alert')).not.toBeInTheDocument();
    // Another version went live with it since the list was read: the refusal's versions are the ones named.
    db.update('sandboxes', 'sbx_std', { usedBy: ['support/refund-agent@3', 'invoices/invoice-flow@2'] });
    await user.click(within(confirm).getByRole('button', { name: 'Delete profile' }));
    expect(await within(confirm).findByRole('alert')).toBeInTheDocument();
    expect(within(confirm).getByRole('link', { name: 'invoices/invoice-flow@2' })).toHaveAttribute('href', '/w/default/solutions/invoices/designs/invoice-flow');
    expect(within(confirm).getByRole('link', { name: 'support/refund-agent@3' })).toBeInTheDocument();
    expect(db.find('sandboxes', 'sbx_std')).toBeDefined();
    // The list is read again, so the card behind the dialog names them too.
    await waitFor(() => expect(within(screen.getByRole('region', { name: 'standard', hidden: true })).getByRole('link', { name: 'invoices/invoice-flow@2', hidden: true })).toBeInTheDocument());
  });

  it('leaves out what uses a profile where the server did not read it', async () => {
    db.update('sandboxes', 'sbx_net', { usedBy: undefined });
    renderApp('/w/default/catalogue/sandboxes');
    const networked = await screen.findByRole('region', { name: 'networked' });
    expect(networked).not.toHaveTextContent('No live version uses it.');
    expect(networked).not.toHaveTextContent('Live versions use it');
  });

  it('lets a builder read the profiles and change, check or try none', async () => {
    asRole('builder');
    renderApp('/w/default/catalogue/sandboxes');
    const standard = await screen.findByRole('region', { name: 'standard' });
    expect(standard).toHaveTextContent('Isolation: A kernel in user space');
    expect(standard).toHaveTextContent('at most 30 s');
    await new Promise((r) => setTimeout(r, 50));
    expect(screen.queryByRole('button', { name: 'Add a profile' })).not.toBeInTheDocument();
    expect(within(standard).queryByRole('button', { name: 'Edit standard' })).not.toBeInTheDocument();
    expect(within(standard).queryByRole('button', { name: 'Check isolation' })).not.toBeInTheDocument();
    expect(within(standard).queryByRole('region', { name: 'Try it' })).not.toBeInTheDocument();
  });
});
