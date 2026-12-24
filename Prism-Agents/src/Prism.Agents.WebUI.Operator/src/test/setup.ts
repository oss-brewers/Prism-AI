import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach, beforeEach } from 'vitest';
import { eventStreamTiming } from '../api/events';

beforeEach(() => {
  // The event stream connects again at once in tests, rather than after a second.
  eventStreamTiming.retryDelaysMs = [0];
});

afterEach(() => {
  cleanup();
  sessionStorage.clear();
  localStorage.clear();
  window.history.replaceState(null, '', '/');
});
