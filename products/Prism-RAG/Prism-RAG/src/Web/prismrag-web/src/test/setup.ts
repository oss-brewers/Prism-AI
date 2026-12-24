/// <reference types="@testing-library/jest-dom/vitest" />

import * as domMatchers from '@testing-library/jest-dom/matchers';
import { cleanup, configure } from '@testing-library/react';
import { afterAll, afterEach, beforeAll, expect } from 'vitest';

import { i18n } from '@/i18n/i18n';
import admin from '@/i18n/locales/en/admin.json';
import agents from '@/i18n/locales/en/agents.json';
import canvas from '@/i18n/locales/en/canvas.json';

import { server } from './server';

// The strings the application loads with a feature's code are there from the start in the tests, which render
// pages without their routes.
i18n.addResourceBundle('en', 'canvas', canvas);
i18n.addResourceBundle('en', 'agents', agents);
i18n.addResourceBundle('en', 'admin', admin);

// The document matchers are added to this module's own expect. The package's vitest entry imports vitest itself, which
// can resolve to another instance of it than the tests', and then a test that runs first in a worker has no matchers.
expect.extend(domMatchers);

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
