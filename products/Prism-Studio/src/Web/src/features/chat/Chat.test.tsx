// An app's chat against the mock server (design 12, section 6.6): a streamed answer rendered inert, a new conversation taking its identifier,
// a parked run's approval answered inline, a refusal by a limit with its countdown and Retry, Stop, feedback, attachments, and ↑ bringing
// back the last message.
import { act, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import type { Attachment, ChatTurn } from '@/api/pending';
import { renderApp, renderUi } from '@/test/render';
import { server, testOrigin } from '@/test/server';
import { Conversation, type ChatTransport } from './Conversation';

/** A stream the test writes, for the app's messages route. */
function heldStream() {
  const encoder = new TextEncoder();
  let controller: ReadableStreamDefaultController<Uint8Array> | undefined;
  let seq = 0;
  server.use(http.post(/\/apps\/support-chat\/sessions\/[^/]+\/messages$/, () =>
    new Response(new ReadableStream<Uint8Array>({ start(c) { controller = c; } }), { headers: { 'Content-Type': 'text/event-stream' } })));
  return {
    opened: () => controller !== undefined,
    send(event: string, data: Record<string, unknown>, transient = false) {
      seq += 1;
      controller!.enqueue(encoder.encode(`${transient ? '' : `id: ${seq}.0\n`}event: ${event}\ndata: ${JSON.stringify(data)}\n\n`));
    },
    close: () => controller!.close(),
  };
}

async function openChat(path = '/w/default/apps/support-chat/chat') {
  const rendered = renderApp(path);
  const composer = await screen.findByRole('textbox', { name: 'Message' });
  return { ...rendered, composer };
}

describe('Chat', () => {
  it('streams an answer, renders it inert, and keeps the new conversation', async () => {
    const { user, composer } = await openChat();
    await user.type(composer, 'Has my parcel shipped?{Enter}');
    const log = screen.getByRole('list', { name: 'Messages' });
    expect(within(log).getByText('Has my parcel shipped?')).toBeInTheDocument();
    expect(await within(log).findByText('Your refund was issued on 12 December.')).toBeInTheDocument();
    // The mock made a session for the new conversation, and the list shows it.
    const conversations = await screen.findByRole('navigation', { name: 'Conversations' });
    expect(await within(conversations).findByRole('button', { name: /Has my parcel shipped\?/ })).toBeInTheDocument();
    expect(within(log).getByRole('group', { name: 'Was this helpful?' })).toBeInTheDocument();
  });

  it('shows an earlier conversation with its messages, Markdown rendered and nothing executable', async () => {
    db.insert('messages', { session: 'ses_2', role: 'assistant', text: 'Click <img src=x onerror="alert(1)"> [here](javascript:alert(1)) **now**', at: new Date().toISOString() });
    await openChat('/w/default/apps/support-chat/chat/ses_2');
    const log = screen.getByRole('list', { name: 'Messages' });
    expect(await within(log).findByText('now')).toHaveProperty('tagName', 'STRONG');
    expect(log.querySelector('img')).toBeNull();
    expect(log.querySelector('a[href^="javascript"]')).toBeNull();
  });

  it('answers a parked run\'s approval inline and finishes the answer', async () => {
    const stream = heldStream();
    const decided: unknown[] = [];
    server.use(http.post(/\/inbox\/[^/]+\/decision$/, async ({ request }) => {
      decided.push(await request.json());
      stream.send('approval.decided', { requestId: 'r1', decision: 'approved', decidedBy: 'me' });
      stream.send('run.resumed', { runId: 'run_c' });
      stream.send('message.completed', { messageId: 'm1', text: 'Refund approved and issued.' });
      stream.send('run.completed', { runId: 'run_c', status: 'completed', durationMs: 10 });
      stream.close();
      return HttpResponse.json({ id: 'ap_9' });
    }));
    const { user, composer } = await openChat();
    await user.type(composer, 'Refund me{Enter}');
    await waitFor(() => expect(stream.opened()).toBe(true));
    stream.send('run.started', { runId: 'run_c', sessionId: 'ses_new', design: 'intake', version: 8, mode: 'live' });
    stream.send('approval.requested', { requestId: 'r1', inboxId: 'ap_9', title: 'Refund 40.00 EUR', assignees: ['me'], canDecide: true });
    stream.send('run.suspended', { reason: 'approval', waitingFor: ['r1'] });
    const card = await screen.findByRole('group', { name: 'Approval needed' });
    expect(card).toHaveTextContent('Refund 40.00 EUR');
    await user.click(within(card).getByRole('button', { name: 'Approve' }));
    expect(decided).toEqual([{ decision: 'approve' }]);
    expect(await screen.findByText('Refund approved and issued.')).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Approval needed' })).not.toBeInTheDocument();
  });

  it('says a refusal by a limit in words and counts down before Retry', async () => {
    let calls = 0;
    server.use(http.post(/\/apps\/support-chat\/sessions\/[^/]+\/messages$/, () => {
      calls += 1;
      return HttpResponse.json({ type: 'about:blank', title: 'Too many requests', status: 429, code: 'studio.rate_limited', retryable: true },
        { status: 429, headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '2' } });
    }));
    const { user, composer } = await openChat();
    await user.type(composer, 'Hello{Enter}');
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(/Too many requests — try again in [12] seconds/);
    expect(within(alert).getByRole('button', { name: /Try again in/ })).toBeDisabled();
    await act(async () => { await new Promise((r) => setTimeout(r, 2200)); });
    await user.click(await within(screen.getByRole('alert')).findByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(calls).toBe(2));
  });

  it('stops a streaming answer and cancels the run', async () => {
    const stream = heldStream();
    let cancelled = 0;
    server.use(http.post(/\/sessions\/[^/]+:cancel$/, () => { cancelled += 1; return new Response(null, { status: 204 }); }));
    const { user, composer } = await openChat('/w/default/apps/support-chat/chat/ses_2');
    await user.type(composer, 'Tell me everything{Enter}');
    await waitFor(() => expect(stream.opened()).toBe(true));
    stream.send('run.started', { runId: 'run_s', sessionId: 'ses_2', design: 'intake', version: 8, mode: 'live' });
    stream.send('content.delta', { text: 'Once upon ', messageId: 'm1' }, true);
    expect(await screen.findByText('Once upon')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Stop' }));
    expect(await screen.findByText('You stopped this answer.')).toBeInTheDocument();
    await waitFor(() => expect(cancelled).toBe(1));
    expect(screen.getByRole('textbox', { name: 'Message' })).toBeEnabled();
  });

  it('attaches a file with its progress and sends it with the message; ↑ brings back the last message', async () => {
    // jsdom's File cannot travel through Vitest's Request or XMLHttpRequest, so the transport here is the test's own.
    const sent: { turn: ChatTurn; session: string | undefined }[] = [];
    let progress: ((f: number) => void) | undefined;
    let finish: ((a: Attachment) => void) | undefined;
    const transport: ChatTransport = {
      send: (turn, session) => {
        sent.push({ turn, session });
        return () => new Request(`${testOrigin}/stream`, { method: 'POST' });
      },
      upload: (_file, onProgress) => { progress = onProgress; return new Promise((resolve) => { finish = resolve; }); },
    };
    server.use(http.post(`${testOrigin}/stream`, () => new Response(
      'event: run.started\ndata: {"runId":"r","sessionId":"ses_x"}\n\nevent: message.completed\ndata: {"messageId":"m","text":"Got it."}\n\nevent: run.completed\ndata: {"runId":"r"}\n\n',
      { headers: { 'Content-Type': 'text/event-stream' } })));
    const { user } = renderUi(<div style={{ height: 600 }}><Conversation transport={transport} /></div>);
    const composer = screen.getByRole('textbox', { name: 'Message' });
    await user.upload(document.querySelector('input[type="file"]') as HTMLInputElement, new File(['receipt'], 'receipt.pdf', { type: 'application/pdf' }));
    const chips = await screen.findByRole('list', { name: 'Attachments' });
    expect(chips).toHaveTextContent('receipt.pdf');
    act(() => progress!(0.5));
    expect(within(chips).getByRole('progressbar')).toHaveAttribute('aria-valuenow', '0.5');
    // Sending waits for the upload.
    await user.type(composer, 'Here is the receipt');
    expect(screen.getByRole('button', { name: 'Send' })).toBeDisabled();
    act(() => finish!({ blob: 'blob_1', name: 'receipt.pdf', sizeBytes: 7, mediaType: 'application/pdf' }));
    await user.type(composer, '{Enter}');
    expect(await screen.findByText('Got it.')).toBeInTheDocument();
    expect(sent[0]).toEqual({ turn: { text: 'Here is the receipt', attachments: [{ blob: 'blob_1', name: 'receipt.pdf' }] }, session: undefined });
    await user.click(composer);
    await user.keyboard('{ArrowUp}');
    expect(composer).toHaveValue('Here is the receipt');
  });
});
