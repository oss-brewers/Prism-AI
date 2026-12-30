// An app's triggers against the mock server (design 06, section 7.3; L07, section 7): a schedule app's schedules with their next due time and
// failures, made and refused on a field; a webhook made with its address and secret shown once, its secret rotated with an overlap, its calls;
// a flow's event topic; and only the triggers an app's kind has.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

describe('Triggers', () => {
  it('lists a schedule app\'s schedules with how their last runs went, and makes one', async () => {
    const { user } = renderApp('/w/default/apps/invoice-intake/triggers');
    const list = await screen.findByRole('list', { name: 'Schedules' });
    const item = within(list).getByRole('listitem', { name: 'Schedule 0 7 * * 1-5 (Europe/London)' });
    expect(item).toHaveTextContent(/Next run/);
    expect(item).toHaveTextContent('Failed 2 times in a row. At 5 the schedule pauses itself.');
    expect(within(item).getByRole('link', { name: 'Run run_03' })).toHaveAttribute('href', '/w/default/runs/run_03');
    // A schedule app of a flow may also start on an event; it has no webhook.
    expect(screen.getByRole('heading', { name: 'Event' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Webhook' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'New schedule' }));
    const dialog = await screen.findByRole('dialog', { name: 'New schedule' });
    const cron = within(dialog).getByRole('textbox', { name: /^When/ });
    await user.clear(cron);
    await user.type(cron, '0 9 *');
    await user.click(within(dialog).getByRole('button', { name: 'Make schedule' }));
    // The server's field error is placed on its field.
    expect(await within(dialog).findByText('Give five cron fields, such as 0 9 * * 1-5.')).toBeInTheDocument();
    await user.clear(cron);
    await user.type(cron, '30 18 * * 5');
    const zone = within(dialog).getByRole('textbox', { name: /^Time zone/ });
    await user.clear(zone);
    await user.type(zone, 'Europe/Paris');
    await user.type(within(dialog).getByRole('textbox', { name: /^Message/ }), 'Weekly summary');
    await user.click(within(dialog).getByRole('button', { name: 'Make schedule' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(await within(list).findByRole('listitem', { name: 'Schedule 30 18 * * 5 (Europe/Paris)' })).toBeInTheDocument();
    expect(db.list('schedules').find((s) => s.cron === '30 18 * * 5')).toMatchObject({ app: 'app_invoices', input: { text: 'Weekly summary' }, onMissed: 'run_once' });
  });

  it('pauses and deletes a schedule', async () => {
    const { user } = renderApp('/w/default/apps/invoice-intake/triggers');
    const list = await screen.findByRole('list', { name: 'Schedules' });
    await user.click(within(list).getByRole('button', { name: /^Actions for Schedule 0 7/ }));
    await user.click(await screen.findByRole('menuitem', { name: 'Pause' }));
    await waitFor(() => expect(db.list('schedules')[0]!.enabled).toBe(false));
    expect(await within(list).findByText('Paused: no run is due.')).toBeInTheDocument();
    await user.click(within(list).getByRole('button', { name: /^Actions for Schedule 0 7/ }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete the schedule 0 7 * * 1-5?' });
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('No schedules yet')).toBeInTheDocument();
    expect(db.list('schedules')).toHaveLength(0);
  });

  it('shows a webhook\'s cut address, how to call it, and its calls; rotates its secret once', async () => {
    const { user } = renderApp('/w/default/apps/invoice-hook/triggers');
    expect(await screen.findByDisplayValue(/\/api\/v1\/hooks\/apps\/k3v9q2m8x1za…$/)).toBeInTheDocument();
    expect(document.body.textContent).toContain('X-Prism-Signature: t=<unix-seconds>');
    const calls = await screen.findByRole('table', { name: 'Latest calls' });
    expect(calls).toHaveTextContent('Run started');
    expect(calls).toHaveTextContent('Proof not accepted');
    expect(within(calls).getByRole('link', { name: 'Run run_02' })).toHaveAttribute('href', '/w/default/runs/run_02');
    // A webhook app has no schedules.
    expect(screen.queryByRole('heading', { name: 'Schedules' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Webhook actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Make a new secret' }));
    const rotate = await screen.findByRole('dialog', { name: 'Make a new secret for the webhook' });
    expect(within(rotate).getByRole('combobox', { name: /Keep taking the current secret for/ })).toHaveValue('86400');
    await user.click(within(rotate).getByRole('button', { name: 'Make a new secret' }));
    const secret = await screen.findByRole('alertdialog', { name: 'The webhook\'s new secret' });
    const value = (within(secret).getByRole('textbox') as HTMLInputElement).value;
    expect(value).toMatch(/^whs_/);
    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(document.body.textContent).not.toContain(value);
    expect(await screen.findByRole('note')).toHaveTextContent(/The secret before the last one is still taken until/);
  });

  it('makes a webhook and shows its whole address and its secret once each', async () => {
    db.remove('webhooks', '0190f0aa-0000-7000-8000-00000000a0e1');
    const { user } = renderApp('/w/default/apps/invoice-hook/triggers');
    await user.click(await screen.findByRole('button', { name: 'Make the webhook' }));
    const dialog = await screen.findByRole('dialog', { name: 'Make the webhook' });
    await user.selectOptions(within(dialog).getByRole('combobox', { name: /How a call proves itself/ }), 'none');
    await user.click(within(dialog).getByRole('button', { name: 'Make webhook' }));
    // A webhook with no proof must name its addresses: the server's refusal is placed on the field.
    expect(await within(dialog).findByText('A webhook of the kind none takes calls only from the addresses it names.')).toBeInTheDocument();
    await user.selectOptions(within(dialog).getByRole('combobox', { name: /How a call proves itself/ }), 'token');
    await user.click(within(dialog).getByRole('button', { name: 'Make webhook' }));

    const address = await screen.findByRole('alertdialog', { name: 'The webhook\'s address' });
    expect((within(address).getByRole('textbox') as HTMLInputElement).value).toMatch(/\/api\/v1\/hooks\/apps\/[a-z0-9]+$/);
    await user.click(within(address).getByRole('checkbox'));
    await user.click(within(address).getByRole('button', { name: 'Close' }));
    const secret = await screen.findByRole('alertdialog', { name: 'The webhook\'s secret' });
    expect((within(secret).getByRole('textbox') as HTMLInputElement).value).toMatch(/^whs_/);
    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(db.find('webhooks', '0190f0aa-0000-7000-8000-00000000a0e1')).toMatchObject({ security: 'token', methods: ['POST'] });
    expect(document.body.textContent).toContain('X-Prism-Token: <secret>');
  });

  it('sets a flow app\'s event topic and places the server\'s refusal on the field', async () => {
    const { user } = renderApp('/w/default/apps/support-chat/triggers');
    expect(await screen.findByText('It starts on no event.')).toBeInTheDocument();
    const topic = screen.getByRole('textbox', { name: /^Topic/ });
    await user.type(topic, 'orders..placed');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/A topic is dot-separated segments/)).toBeInTheDocument();
    await user.clear(topic);
    await user.type(topic, 'orders.placed');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Each event on orders.placed starts a run.')).toBeInTheDocument();
    expect(db.find('apps', 'support-chat')!.eventTopic).toBe('orders.placed');
  });

  it('says a failure to load the schedules, and shows no Triggers tab where the app has none', async () => {
    server.use(http.get(/\/apps\/invoice-intake\/schedules$/, () => HttpResponse.json(
      { title: 'Down.', status: 503, code: 'studio.plane.unavailable', retryable: true }, { status: 503, headers: { 'Content-Type': 'application/problem+json' } })));
    const { unmount } = renderApp('/w/default/apps/invoice-intake/triggers');
    const card = (await screen.findByRole('heading', { name: 'Schedules' })).closest('div')!.parentElement!;
    expect(await within(card).findByRole('alert')).toBeInTheDocument();
    unmount();
    renderApp('/w/default/apps/triage-api');
    expect(await screen.findByRole('heading', { name: 'Triage API', level: 1 })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Triggers' })).not.toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Sessions' })).not.toBeInTheDocument();
  });
});
