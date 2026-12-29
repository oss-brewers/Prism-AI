// The mock server in the page, for `npm run dev:mock` and for the routes Studio does not serve yet under `npm run dev` (L10, section 10).
import { setupWorker } from 'msw/browser';
import { createHandlers } from './handlers';

/** A page opened with ?mock-latency=0 answers at once: the browser tier measures the client, not a made-up network (CanvasScaleJourney). */
function latency(): readonly [number, number] | undefined {
  return new URLSearchParams(window.location.search).get('mock-latency') === '0' ? undefined : [200, 800];
}

export async function startMockServer(options: { described: boolean }): Promise<void> {
  const delay = latency();
  const worker = setupWorker(...createHandlers({ ...(delay ? { latency: delay } : {}), described: options.described, doubles: options.described, pageQuery: () => window.location.search }));
  await worker.start({ onUnhandledFrame: 'bypass', quiet: true });
}
