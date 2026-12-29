// Vitest's setup: the DOM matchers and the accessibility matcher, the text catalogue, media queries and the browser APIs jsdom lacks, and the
// mock server in Node answering every pending route from a fresh database for each test. A request nothing answers fails the test. Each test
// starts with no preferences, no storage and a wide window.
import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import * as axeMatchers from 'vitest-axe/matchers';
import { afterAll, afterEach, beforeAll, expect } from 'vitest';
import { configureClient } from '@/api/client';
import { usePaletteState } from '@/app/commands';
import areaTexts from '@/i18n/en-GB.areas.json';
import { addAreaTexts, initText } from '@/i18n/i18n';
import { usePreferences } from '@/lib/preferences';
import { resetDatabase } from '@/mocks/db';
import { resetWindowFileDrag } from '@/ui/DropZone';
import { installMedia, resetViewport } from './media';
import { server, testOrigin } from './server';

expect.extend(axeMatchers);
initText();
// The areas' texts are there from the start in tests: a component is rendered without its area's lazy loading.
addAreaTexts(areaTexts);
// The first render of a file loads its lazy areas through the transform; under the whole suite's load that can pass a second.
configure({ asyncUtilTimeout: 15_000 });

if (typeof window !== 'undefined') {
  installMedia();
  class NoResizeObserver {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  }
  globalThis.ResizeObserver ??= NoResizeObserver as unknown as typeof ResizeObserver;
  Element.prototype.scrollIntoView ??= function scrollIntoView() {};
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.setPointerCapture ??= () => undefined;
  Element.prototype.releasePointerCapture ??= () => undefined;
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: () => Promise.resolve() } });
  // What React Flow measures with in a browser.
  class Matrix {
    m22: number;
    constructor(transform?: string) {
      const scale = /scale\(([0-9.]+)\)/.exec(transform ?? '');
      this.m22 = scale ? Number(scale[1]) : 1;
    }
  }
  globalThis.DOMMatrixReadOnly ??= Matrix as unknown as typeof DOMMatrixReadOnly;
  Object.defineProperties(HTMLElement.prototype, {
    offsetWidth: { configurable: true, get() { return 200; } },
    offsetHeight: { configurable: true, get() { return 80; } },
  });
}

beforeAll(() => {
  server.listen({ onUnhandledFrame: 'error' });
});

afterEach(() => {
  server.resetHandlers();
  resetDatabase();
  configureClient({ baseUrl: testOrigin });
  if (typeof window === 'undefined') return;
  cleanup();
  localStorage.clear();
  sessionStorage.clear();
  usePreferences.getState().reset();
  usePaletteState.setState({ palette: false, shortcuts: false });
  resetViewport();
  resetWindowFileDrag();
});

afterAll(() => {
  server.close();
});

configureClient({ baseUrl: testOrigin });
