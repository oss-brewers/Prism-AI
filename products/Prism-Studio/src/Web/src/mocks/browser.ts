// The mock server in the page, for `npm run dev:mock` and for the routes Studio does not serve yet under `npm run dev` (L10, section 10).
import { setupWorker } from 'msw/browser';
import { createHandlers } from './handlers';

export async function startMockServer(options: { described: boolean }): Promise<void> {
  const worker = setupWorker(...createHandlers({ latency: [200, 800], described: options.described, doubles: options.described, pageQuery: () => window.location.search }));
  await worker.start({ onUnhandledFrame: 'bypass', quiet: true });
}
