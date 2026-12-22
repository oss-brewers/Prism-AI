import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';

import { visitorHeader, visitorId } from '@/api/publicAssistant';
import { origin } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderRoutes } from '@/test/render';
import { server } from '@/test/server';

import { PublicChatPage } from './PublicChatPage';

const routes = [{ path: '/public/assistants/:assistantId', element: <PublicChatPage /> }];

/** One server-sent event of an answer. */
function sse(id: number, name: string, data: Record<string, unknown>): string {
  return `id: ${String(id)}\nevent: ${name}\ndata: ${JSON.stringify({ schemaVersion: 1, ...data })}\n\n`;
}

function stream(chunks: readonly string[]) {
  return new HttpResponse(
    new ReadableStream<Uint8Array>({
      start(controller) {
        for (const chunk of chunks) controller.enqueue(new TextEncoder().encode(chunk));
        controller.close();
      },
    }),
    { headers: { 'Content-Type': 'text/event-stream' } },
  );
}

describe('PublicChatPage', () => {
  it('opens the assistant with the token, greets, and streams answers in the visitor’s conversation', async () => {
    const seen: { authorization: string | null; visitor: string | null; body: unknown }[] = [];
    server.use(
      http.get(`${origin}/api/v1/public/assistants/ast1`, ({ request }) => {
        seen.push({ authorization: request.headers.get('Authorization'), visitor: null, body: null });
        return HttpResponse.json({ id: 'ast1', name: 'Shop helper', greeting: 'Hello! Ask me anything.' });
      }),
      http.post(`${origin}/api/v1/public/assistants/ast1/completions`, async ({ request }) => {
        seen.push({
          authorization: request.headers.get('Authorization'),
          visitor: request.headers.get(visitorHeader),
          body: await request.json(),
        });
        return stream([
          sse(1, 'message.started', { conversation: 'conv9', message: 'm1', mode: 'naive' }),
          sse(2, 'content.delta', { text: 'We open ' }),
          sse(3, 'content.delta', { text: 'at nine.' }),
          sse(4, 'message.completed', { finishReason: 'stop' }),
        ]);
      }),
    );

    renderRoutes(routes, '/public/assistants/ast1?token=pet_abc');

    expect(await screen.findByRole('heading', { name: 'Chat with Shop helper' })).toBeInTheDocument();
    expect(screen.getByText('Hello! Ask me anything.')).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Your question' }), 'When do you open?');
    await userEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(await screen.findByText('We open at nine.')).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Your question' }), 'And on Sunday?');
    await userEvent.click(screen.getByRole('button', { name: 'Send' }));

    await waitFor(() => {
      expect(seen).toHaveLength(3);
    });
    expect(seen.every((call) => call.authorization === 'Bearer pet_abc')).toBe(true);
    expect(seen[1]?.visitor).toMatch(/^[A-Za-z0-9_-]{1,64}$/);
    expect(seen[1]?.body).toEqual({ question: 'When do you open?', stream: true });
    expect(seen[2]?.body).toEqual({ question: 'And on Sunday?', conversation: 'conv9', stream: true });
    expect(await findAccessibilityViolations(document.body)).toEqual([]);
  });

  it('says the assistant is not available without a token, or when the token does not open it', async () => {
    server.use(
      http.get(`${origin}/api/v1/public/assistants/ast2`, () =>
        HttpResponse.json(
          { code: 'assistant.not_public', detail: 'There is no public assistant of this id.' },
          { status: 404 },
        ),
      ),
    );

    const first = renderRoutes(routes, '/public/assistants/ast2');
    expect(await screen.findByRole('alert')).toHaveTextContent('not available');
    first.unmount();

    renderRoutes(routes, '/public/assistants/ast2?token=pet_closed');
    expect(await screen.findByRole('alert')).toHaveTextContent('not available');
  });

  it('says so when an answer fails', async () => {
    server.use(
      http.get(`${origin}/api/v1/public/assistants/ast3`, () => HttpResponse.json({ id: 'ast3', name: 'Flaky' })),
      http.post(`${origin}/api/v1/public/assistants/ast3/completions`, () =>
        stream([
          sse(1, 'message.started', { conversation: 'c', message: 'm', mode: 'naive' }),
          sse(2, 'error', { code: 'completion.model_failed', detail: 'down' }),
        ]),
      ),
    );

    renderRoutes(routes, '/public/assistants/ast3?token=pet_x');
    await userEvent.type(await screen.findByRole('textbox', { name: 'Your question' }), 'Hi');
    await userEvent.click(screen.getByRole('button', { name: 'Send' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('The answer failed');
  });
});

describe('visitorId', () => {
  it('keeps the visitor’s id in storage, makes one when there is none, and makes one each time without storage', () => {
    const kept = new Map<string, string>();
    const storage = {
      getItem: (key: string) => kept.get(key) ?? null,
      setItem: (key: string, value: string) => {
        kept.set(key, value);
      },
    };
    const broken = {
      getItem: () => {
        throw new Error('blocked');
      },
      setItem: () => undefined,
    };

    const first = visitorId(storage);

    expect(visitorId(storage)).toBe(first);
    expect(first).toMatch(/^[A-Za-z0-9]{32}$/);
    expect(visitorId(broken)).not.toBe(visitorId(broken));
    kept.set('prismrag.visitor', 'not valid!');
    expect(visitorId(storage)).not.toBe('not valid!');
  });

  it('makes an id where the page is not a secure context, which has no randomUUID', () => {
    const randomUUID = vi.spyOn(globalThis.crypto, 'randomUUID').mockImplementation(() => {
      throw new TypeError('globalThis.crypto.randomUUID is not a function');
    });
    try {
      expect(visitorId({ getItem: () => null, setItem: () => undefined })).toMatch(/^[0-9a-f]{32}$/);
    } finally {
      randomUUID.mockRestore();
    }
  });
});
