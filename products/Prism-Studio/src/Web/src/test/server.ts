// The mock server in Node for the tests, and the origin the client is configured with.
import { setupServer } from 'msw/node';
import { createHandlers } from '@/mocks/handlers';

export const testOrigin = 'http://studio.test';
export const server = setupServer(...createHandlers({ doubles: true }));
