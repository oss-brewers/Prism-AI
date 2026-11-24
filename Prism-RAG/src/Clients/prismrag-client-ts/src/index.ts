/**
 * `@prismrag/client`: the typed client for the Prism-RAG public API.
 *
 * It will hold three things: schema types generated from `openapi/v1.json` (`npm run generate`), a typed
 * fetch client built on them, and a helper that reads server-sent event streams. They arrive with
 * WP-1.12, once the API has an OpenAPI description (WP-1.11). Until then the package exports nothing.
 */
export {};
