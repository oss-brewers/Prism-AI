// Vitest's setup: the DOM matchers, the text catalogue, and the mock server in Node answering every pending route from a fresh database for
// each test. A request nothing answers fails the test.
import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterAll, afterEach, beforeAll } from 'vitest';
import { configureClient } from '@/api/client';
import { initText } from '@/i18n/i18n';
import { resetDatabase } from '@/mocks/db';
import { server, testOrigin } from './server';

initText();

beforeAll(() => {
  server.listen({ onUnhandledFrame: 'error' });
});

afterEach(() => {
  cleanup();
  server.resetHandlers();
  resetDatabase();
  configureClient({ baseUrl: testOrigin });
});

afterAll(() => {
  server.close();
});

configureClient({ baseUrl: testOrigin });
