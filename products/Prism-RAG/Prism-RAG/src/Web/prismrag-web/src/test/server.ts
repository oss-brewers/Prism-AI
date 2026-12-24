import { setupServer } from 'msw/node';

/**
 * The mock API server shared by every test. It starts with no handlers: a test declares the responses it
 * needs with `server.use(...)`, and they are removed again after the test.
 */
export const server = setupServer();
