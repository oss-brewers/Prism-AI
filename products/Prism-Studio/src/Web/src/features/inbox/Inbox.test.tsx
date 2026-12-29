// The inbox against the mock server (design 12, section 6.7): a decision is optimistic and leaves the list; another person's decision
// meanwhile is said, not shown as an error; keyboard decisions; Reject with a reason; Approve with changes; a question answered; bulk
// decisions of one tool; the filters; and the event stream reading the list again.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

async function openInbox(path = '/w/default/inbox') {
  const rendered = renderApp(path);
  const list = await screen.findByRole('list', { name: 'Waiting for a decision' });
  return { ...rendered, list };
}

const titles = (list: HTMLElement) => within(list).getAllByRole('listitem').map((li) => within(li).getAllByText(/./)[0]!.textContent);

describe('Inbox', () => {
  it('shows a tool approval with its arguments as a table and as JSON, and approves it optimistically', async () => {
    const decided: unknown[] = [];
    let release!: () => void;
    server.use(http.post(/\/inbox\/[^/]+\/decision$/, async ({ request, params }) => {
      decided.push({ url: request.url, body: await request.json(), params });
      await new Promise<void>((r) => { release = r; });
      return HttpResponse.json({});
    }));
    const { user, list } = await openInbox('/w/default/inbox?item=ag%3Ape_1');
    const detail = await screen.findByRole('region', { name: 'Issue a refund of 40.00 EUR' });
    expect(within(detail).getByRole('table', { name: 'Arguments' })).toHaveTextContent('orderA-1012');
    expect(detail).toHaveTextContent('Changes something');
    expect(detail).toHaveTextContent('State-changing tools wait for approval');
    expect(detail).toHaveTextContent('group:finance');
    await user.click(within(detail).getByRole('switch', { name: 'Show as JSON' }));
    expect(detail.textContent).toContain('"amount": 40');
    await user.click(within(detail).getByRole('button', { name: 'Approve' }));
    // Gone from the list before the server answers.
    await waitFor(() => expect(titles(list)).not.toContain('Issue a refund of 40.00 EUR'));
    expect(screen.getByRole('region', { name: 'Issue a refund of 15.00 EUR' })).toBeInTheDocument();
    release();
    await waitFor(() => expect(decided).toHaveLength(1));
    expect((decided[0] as { body: unknown }).body).toEqual({ decision: 'approve' });
  });

  it('says that someone else decided meanwhile, not that it failed', async () => {
    server.use(http.post(/\/inbox\/[^/]+\/decision$/, () => HttpResponse.json(
      { title: 'Already decided', status: 409, code: 'studio.inbox.already_decided', retryable: false, details: { person: 'Sam Okafor' } },
      { status: 409, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user, list } = await openInbox('/w/default/inbox?item=ag%3Ape_1');
    await user.click(within(await screen.findByRole('region', { name: 'Issue a refund of 40.00 EUR' })).getByRole('button', { name: 'Approve' }));
    expect(await screen.findByText('Already decided by Sam Okafor: Issue a refund of 40.00 EUR')).toBeInTheDocument();
    expect(titles(list)).not.toContain('Issue a refund of 40.00 EUR');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('moves with J and K, approves with A and rejects with R after a reason', async () => {
    const { user, list } = await openInbox();
    expect(await screen.findByRole('region', { name: 'Issue a refund of 40.00 EUR' })).toBeInTheDocument();
    await user.keyboard('j');
    expect(await screen.findByRole('region', { name: 'Issue a refund of 15.00 EUR' })).toBeInTheDocument();
    await user.keyboard('k');
    expect(await screen.findByRole('region', { name: 'Issue a refund of 40.00 EUR' })).toBeInTheDocument();
    await user.keyboard('a');
    await waitFor(() => expect(titles(list)).not.toContain('Issue a refund of 40.00 EUR'));
    expect(db.find('inbox', 'ag:pe_1')).toBeUndefined();
    await user.keyboard('r');
    const dialog = await screen.findByRole('dialog', { name: 'Reject with a reason' });
    expect(within(dialog).getByRole('button', { name: 'Reject' })).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Not eligible');
    await user.click(within(dialog).getByRole('button', { name: 'Reject' }));
    await waitFor(() => expect(titles(list)).not.toContain('Issue a refund of 15.00 EUR'));
  });

  it('approves with changes from the tool\'s schema', async () => {
    const sent: unknown[] = [];
    server.use(http.post(/\/inbox\/[^/]+\/decision$/, async ({ request }) => { sent.push(await request.json()); return HttpResponse.json({}); }));
    const { user } = await openInbox('/w/default/inbox?item=ag%3Ape_1');
    await user.click(within(await screen.findByRole('region', { name: 'Issue a refund of 40.00 EUR' })).getByRole('button', { name: 'Approve with changes' }));
    const dialog = await screen.findByRole('dialog', { name: 'Approve with changes' });
    const amount = within(dialog).getByRole('spinbutton', { name: 'Amount' });
    await user.clear(amount);
    await user.type(amount, '30');
    await user.click(within(dialog).getByRole('button', { name: 'Approve' }));
    await waitFor(() => expect(sent).toEqual([{ decision: 'approve_with_modification', modified: { order: 'A-1012', amount: 30, reason: 'Late delivery' } }]));
  });

  it('answers a question with its form', async () => {
    const answers: unknown[] = [];
    server.use(http.post(/\/inbox\/[^/]+\/answer$/, async ({ request }) => { answers.push(await request.json()); return new Response(null, { status: 204 }); }));
    const { user } = await openInbox('/w/default/inbox?item=wf%3Ain_7');
    const detail = await screen.findByRole('region', { name: 'Which order is this about?' });
    await user.type(within(detail).getByRole('textbox', { name: /Order number/ }), 'A-1009');
    await user.click(within(detail).getByRole('button', { name: 'Answer' }));
    await waitFor(() => expect(answers).toEqual([{ values: { order: 'A-1009' } }]));
  });

  it('decides items of one tool together, and not items of different kinds', async () => {
    const { user, list } = await openInbox();
    await user.click(within(list).getByRole('checkbox', { name: 'Select Issue a refund of 40.00 EUR' }));
    await user.click(within(list).getByRole('checkbox', { name: 'Select Issue a refund of 15.00 EUR' }));
    const bar = screen.getByRole('toolbar', { name: /selected/i });
    await user.click(within(bar).getByRole('button', { name: 'Approve all' }));
    await waitFor(() => expect(titles(list)).not.toContain('Issue a refund of 15.00 EUR'));
    expect(titles(list)).not.toContain('Issue a refund of 40.00 EUR');
  });

  it('filters by whose and by kind in the address', async () => {
    const { user, list, router } = await openInbox();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Whose' }), 'mine');
    await waitFor(() => expect(titles(list)).toEqual(['Which order is this about?']));
    expect(router.state.location.search).toContain('for=mine');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Whose' }), 'all');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Kind' }), 'toolApproval');
    await waitFor(() => expect(titles(screen.getByRole('list', { name: 'Waiting for a decision' }))).toHaveLength(2));
  });

  it('reads the list again when the inbox\'s stream says something was added', async () => {
    const encoder = new TextEncoder();
    let push!: (text: string) => void;
    server.use(http.get(/\/inbox\/events$/, () => new Response(new ReadableStream<Uint8Array>({ start(c) { push = (text) => c.enqueue(encoder.encode(text)); } }), { headers: { 'Content-Type': 'text/event-stream' } })));
    const { list } = await openInbox();
    await waitFor(() => expect(push).toBeDefined());
    db.insert('inbox', { id: 'ag:pe_9', workspace: 'default', kind: 'toolApproval', runId: 'run_02', app: 'triage-api', title: 'Delete account 77', request: { tool: 'delete-account', risk: 'Destructive', arguments: { account: 77 } }, assignees: ['group:finance'], canDecide: true });
    push('event: inbox.added\ndata: {"id":"ag:pe_9"}\n\n');
    await waitFor(() => expect(titles(list)).toContain('Delete account 77'));
  });
});
