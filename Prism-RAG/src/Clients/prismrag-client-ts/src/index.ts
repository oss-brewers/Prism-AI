/**
 * `@prismrag/client`: the typed client for the Prism-RAG public API.
 *
 * - `schema.d.ts`: the types of every path, generated from `openapi/v1.json` (`npm run generate`).
 * - `createPrismRagClient`: a typed fetch client with the session cookie or an API key, the workspace header and the
 *   anti-forgery header, which turns every problem document into an `ApiError`.
 * - `streamEvents`: an async iterator over server-sent events that resumes with `Last-Event-ID`.
 */
export type { components, operations, paths } from './schema';
export { ApiError, createPrismRagClient, type PrismRagClient, type PrismRagClientOptions } from './client';
export { streamEvents, type ServerEvent, type StreamEventsOptions } from './events';
