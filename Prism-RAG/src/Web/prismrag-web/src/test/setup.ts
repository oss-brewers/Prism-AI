import '@testing-library/jest-dom/vitest';

import { cleanup, configure } from '@testing-library/react';
import { afterAll, afterEach, beforeAll } from 'vitest';

import { server } from './server';

// Under coverage on a loaded runner a page can take more than the default second to show what a test waits for.
configure({ asyncUtilTimeout: 5000 });

// jsdom lays nothing out, so it has no ResizeObserver; Fluent's message bar observes its own size to reflow.
class NoLayoutResizeObserver implements ResizeObserver {
  observe(): void {
    // Nothing is laid out, so no size ever changes.
  }

  unobserve(): void {
    // As observe.
  }

  disconnect(): void {
    // As observe.
  }
}

globalThis.ResizeObserver = NoLayoutResizeObserver;

// A request that no handler answers is a test bug, so it fails the test instead of reaching the network.
beforeAll(() => {
  server.listen({ onUnhandledFrame: 'error' });
});

afterEach(() => {
  cleanup();
  server.resetHandlers();
});

afterAll(() => {
  server.close();
});
