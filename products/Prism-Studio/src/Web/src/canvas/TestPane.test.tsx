// The test pane against a stream the test writes (design 12, section 6.4; L10, section 14): a streamed answer, a tool call, an approval card
// decided from the pane, the draft read-only while its test runs, and the overlay of each node's outcome, time and cost afterwards.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

const agentDocument = {
  schemaVersion: '2.0', kind: 'agent', settings: {}, variables: { conversation: [], environment: [] },
  nodes: [
    { id: 'agent', type: 'agent', name: 'Triage', config: { instructions: 'Help the customer.', model: 'openai/gpt-5-mini' } },
    { id: 'lookup', type: 'tool', name: 'Lookup order', config: { tool: 'lookup-order', approval: 'never' } },
  ],
  edges: [{ from: 'lookup', to: 'agent', port: 'attach' }],
  layout: { agent: { x: 0, y: 0 }, lookup: { x: 360, y: 0 } },
};

/** A stream held open by the test, which writes its events one at a time. */
function heldStream() {
  const encoder = new TextEncoder();
  let controller: ReadableStreamDefaultController<Uint8Array> | undefined;
  let seq = 0;
  const requests: unknown[] = [];
  server.use(http.post(/\/designs\/triage-agent\/draft:run$/, async ({ request }) => {
    requests.push(await request.json());
    return new Response(new ReadableStream<Uint8Array>({ start(c) { controller = c; } }), { headers: { 'Content-Type': 'text/event-stream' } });
  }));
  return {
    requests,
    opened: () => controller !== undefined,
    send(event: string, data: Record<string, unknown>) {
      seq += 1;
      controller!.enqueue(encoder.encode(`id: ${seq}.0\nevent: ${event}\ndata: ${JSON.stringify(data)}\n\n`));
    },
    close: () => controller!.close(),
  };
}

async function openTest() {
  const row = db.find('designs', 'triage-agent')!;
  db.update('designs', row.id, { document: agentDocument });
  const rendered = renderApp('/w/default/solutions/support/designs/triage-agent');
  await screen.findByRole('application', { name: /^Canvas/ });
  await rendered.user.click(await screen.findByRole('tab', { name: 'Test' }));
  return { ...rendered, pane: await screen.findByRole('region', { name: 'Conversation with the draft' }) };
}

describe('TestPane', () => {
  it('streams an answer with a tool call, decides an approval, and locks the draft while it runs', async () => {
    const stream = heldStream();
    const { user, pane } = await openTest();
    const decided: unknown[] = [];
    server.use(http.post(/\/inbox\/[^/]+\/decision$/, async ({ request }) => {
      decided.push(await request.json());
      stream.send('approval.decided', { requestId: 'r1', decision: 'approved', decidedBy: 'me' });
      stream.send('run.resumed', { runId: 'run_t' });
      stream.send('node.completed', { nodeId: 'agent', port: 'default', durationMs: 1400, usage: { inputTokens: 300, outputTokens: 60, cost: 0.0021, currency: 'GBP' }, output: 'Refund issued' });
      stream.send('message.completed', { messageId: 'm1', text: 'Your refund was issued on 12 December.' });
      stream.send('run.completed', { runId: 'run_t', status: 'completed', durationMs: 1500 });
      stream.close();
      return HttpResponse.json({ id: 'ap_1' });
    }));

    await user.type(within(pane).getByRole('textbox', { name: 'Message' }), 'Where is my refund?');
    await user.click(within(pane).getByRole('button', { name: 'Send' }));
    await waitFor(() => expect(stream.opened()).toBe(true));
    expect(stream.requests[0]).toMatchObject({ draftHash: 'h-triage-41', input: { text: 'Where is my refund?' } });

    stream.send('run.started', { runId: 'run_t', design: 'triage-agent', version: 0, mode: 'test' });
    stream.send('node.started', { nodeId: 'agent', nodeName: 'Triage', step: 1, input: { text: 'Where is my refund?' } });
    stream.send('tool.started', { toolCallId: 't1', name: 'lookup-order', nodeId: 'agent', arguments: { order: 'A-1009' } });
    stream.send('tool.completed', { toolCallId: 't1', status: 'ok', durationMs: 80 });
    stream.send('content.delta', { text: 'Your refund ', messageId: 'm1' });

    expect(await within(pane).findByText('Your refund')).toBeInTheDocument();
    expect(within(pane).getByRole('list', { name: 'Tool calls' })).toHaveTextContent('Called lookup-order');
    // The draft is read-only while its test runs: Tidy and the composer are off.
    expect(screen.getByRole('button', { name: 'Tidy' })).toBeDisabled();
    expect(within(pane).getByRole('textbox', { name: 'Message' })).toBeDisabled();
    expect(document.querySelector('[data-node-id="agent"]')).toHaveAttribute('data-run', 'running');

    stream.send('approval.requested', { requestId: 'r1', inboxId: 'ap_1', title: 'Refund 240.00 EUR', assignees: ['me'], canDecide: true });
    stream.send('run.suspended', { reason: 'approval', waitingFor: ['r1'] });
    const card = await within(pane).findByRole('group', { name: 'Waiting for approval' });
    expect(card).toHaveTextContent('Refund 240.00 EUR');
    expect(screen.getByRole('button', { name: 'Tidy' })).toBeDisabled();

    await user.click(within(card).getByRole('button', { name: 'Approve' }));
    expect(decided).toEqual([{ decision: 'approve' }]);

    expect(await within(pane).findByText('Your refund was issued on 12 December.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Tidy' })).toBeEnabled());
    expect(within(pane).queryByRole('group', { name: 'Waiting for approval' })).not.toBeInTheDocument();
    // The overlay: the node's outcome, time and cost.
    const node = document.querySelector('[data-node-id="agent"]')!;
    expect(node).toHaveAttribute('data-run', 'succeeded');
    expect(within(node as HTMLElement).getByLabelText('Last test run')).toHaveTextContent(/Done1\s?s/);
    expect(within(node as HTMLElement).getByLabelText('Last test run')).toHaveTextContent('£0.0021');
  });

  it('lists the run in the timeline, and a node\'s event selects it', async () => {
    const stream = heldStream();
    const { user, pane } = await openTest();
    await user.type(within(pane).getByRole('textbox', { name: 'Message' }), 'Hello');
    await user.click(within(pane).getByRole('button', { name: 'Send' }));
    await waitFor(() => expect(stream.opened()).toBe(true));
    stream.send('run.started', { runId: 'run_u', design: 'triage-agent', version: 0, mode: 'test' });
    stream.send('node.started', { nodeId: 'agent', nodeName: 'Triage', step: 1 });
    stream.send('node.failed', { nodeId: 'agent', code: 'model.unavailable', message: 'No model answered', handled: false, durationMs: 30 });
    stream.send('run.failed', { runId: 'run_u', code: 'model.unavailable', message: 'No model answered', retryable: true, nodeId: 'agent' });
    stream.close();

    expect(await within(pane).findByText('No model answered')).toBeInTheDocument();
    const timeline = screen.getByRole('list', { name: 'Run' });
    expect(within(timeline).getAllByRole('listitem').map((li) => li.textContent)).toEqual(
      expect.arrayContaining([expect.stringContaining('Run started'), expect.stringContaining('Triage failed'), expect.stringContaining('Run failed')]),
    );
    await user.click(within(timeline).getByRole('button', { name: 'Triage failed' }));
    expect(await screen.findByRole('complementary', { name: /Triage/ })).toHaveTextContent('No model answered');
    expect(screen.getByRole('button', { name: 'Tidy' })).toBeEnabled();
  });

  it('shows an approval the person cannot decide as waiting for its assignees', async () => {
    const stream = heldStream();
    const { user, pane } = await openTest();
    await user.type(within(pane).getByRole('textbox', { name: 'Message' }), 'Refund me');
    await user.click(within(pane).getByRole('button', { name: 'Send' }));
    await waitFor(() => expect(stream.opened()).toBe(true));
    stream.send('run.started', { runId: 'run_v', design: 'triage-agent', version: 0, mode: 'test' });
    stream.send('approval.requested', { requestId: 'r2', inboxId: 'ap_2', title: 'Refund 90.00 EUR', assignees: ['group:finance'], canDecide: false });
    const card = await within(pane).findByRole('group', { name: 'Waiting for approval' });
    expect(card).toHaveTextContent('Waiting for group:finance');
    expect(within(card).queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    await user.click(within(pane).getByRole('button', { name: 'Stop' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Tidy' })).toBeEnabled());
  });
});
