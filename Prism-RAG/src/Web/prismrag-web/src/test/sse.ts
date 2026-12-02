import { HttpResponse } from 'msw';

/** One server-sent event. */
export function sse(id: number, name: string, data: unknown): string {
  return `id: ${String(id)}\nevent: ${name}\ndata: ${JSON.stringify(data)}\n\n`;
}

/** A response that streams the events given, then ends. */
export function eventStream(chunks: readonly string[]) {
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
