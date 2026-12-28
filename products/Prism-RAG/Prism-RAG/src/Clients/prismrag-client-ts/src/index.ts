/**
 * `@prismrag/client`: the typed client for the Prism-RAG public API.
 *
 * - `schema.d.ts`: the types of every path, generated from `openapi/v1.json` (`npm run generate`).
 * - `createPrismRagClient`: a typed fetch client with the session cookie or an API key, the workspace header and the
 *   anti-forgery header, which turns every problem document into an `ApiError`.
 * - `streamEvents`: an async iterator over server-sent events that resumes with `Last-Event-ID`.
 * - `createPrismRag`: the client with its convenience helpers: `datasets.upload` (resumable, in parts),
 *   `documents.waitForIngestion`, and `answers.ask`, which yields the typed events of a streamed answer.
 */
export type { components, operations, paths } from './schema.js';
export { ApiError, createPrismRagClient, type PrismRagClient, type PrismRagClientOptions } from './client.js';
export { streamEvents, type ServerEvent, type StreamEventsOptions } from './events.js';
export {
  createPrismRag,
  IngestionFailedError,
  UploadInterruptedError,
  type AnswerEvent,
  type AnswerEventDataMap,
  type AnswerEventName,
  type AnswerHttpRequest,
  type Document,
  type IngestionRun,
  type PrismRag,
  type UnsupportedSentence,
  type UploadOptions,
  type WaitOptions,
} from './helpers.js';
