import {
  ApiError,
  apiErrorOf,
  createPrismRagClient,
  type PrismRagClient,
  type PrismRagClientOptions,
} from './client.js';
import { streamEvents, type ServerEvent } from './events.js';
import type { components } from './schema.js';

type Schemas = components['schemas'];

/** A document of a dataset. */
export type Document = Schemas['DocumentDto'];

/** An ingestion run of a document. */
export type IngestionRun = Schemas['IngestionRunDto'];

/** The data of an event of a streamed answer. */
export type CompletionEventData = Schemas['CompletionEvent'];

/** The settings of an answer asked for, such as the conversation to continue. */
export type CompletionRequest = Schemas['CompletionRequest'];

/** An event of a streamed agent run. */
export type RunEventData = Schemas['RunEventDto'];

/** The settings of an agent run, such as the session or the values of Begin's form. */
export type StartRunRequest = Schemas['StartRunRequest'];

/** The names of the events of a streamed answer (product document 05, section 4.1). */
export type AssistantEventName =
  | 'message.started'
  | 'retrieval.completed'
  | 'progress'
  | 'reasoning.delta'
  | 'content.delta'
  | 'citations'
  | 'usage'
  | 'message.completed'
  | 'error';

/** The names of the events of a streamed agent run (product document 05, section 4.2). */
export type AgentRunEventName =
  | 'run.started'
  | 'node.started'
  | 'node.completed'
  | 'node.failed'
  | 'content.delta'
  | 'reasoning.delta'
  | 'tool.started'
  | 'tool.completed'
  | 'input.requested'
  | 'approval.requested'
  | 'attachment'
  | 'run.suspended'
  | 'run.completed'
  | 'run.failed'
  | 'run.cancelled';

/** An event of a streamed answer, by name; an event a later version adds keeps its name. */
export type AssistantEvent = ServerEvent<CompletionEventData> & { readonly event: AssistantEventName | (string & {}) };

/** An event of a streamed agent run, by name. */
export type AgentRunEvent = ServerEvent<RunEventData> & { readonly event: AgentRunEventName | (string & {}) };

/** How a file is uploaded. */
export interface UploadOptions {
  /** Whether the new document is parsed at once. */
  readonly autoParse?: boolean;
  /** The size of each part in bytes; 8 MiB, or the deployment's largest part when that is smaller, by default. */
  readonly partSize?: number;
  /** How many times one part is sent before the upload stops with an `UploadInterruptedError`; 3 by default. */
  readonly maxAttempts?: number;
  /** The session of an earlier upload of the same file to carry on with: only the parts it lacks are sent. */
  readonly uploadId?: string;
  /** Stops the upload; the session stays until it expires, and can be resumed. */
  readonly signal?: AbortSignal;
}

/** How a wait for an ingestion goes. */
export interface WaitOptions {
  /** The time between two looks at the document, in milliseconds; 1,000 by default. */
  readonly pollInterval?: number;
  /** How long to wait in milliseconds before rejecting with a `TimeoutError`; until aborted by default. */
  readonly timeout?: number;
  /** Stops waiting; the ingestion goes on. */
  readonly signal?: AbortSignal;
}

/** An upload stopped at a part that could not be sent; upload the same file again with `uploadId` to resume it. */
export class UploadInterruptedError extends Error {
  readonly uploadId: string;
  readonly partNumber: number;

  constructor(uploadId: string, partNumber: number, cause: unknown) {
    super(
      `The upload ${uploadId} stopped at part ${String(partNumber)}; upload the file again with this upload id to resume it.`,
      {
        cause,
      },
    );
    this.name = 'UploadInterruptedError';
    this.uploadId = uploadId;
    this.partNumber = partNumber;
  }
}

/** The ingestion of a document ended without success: it failed, or was cancelled. */
export class IngestionFailedError extends Error {
  /** The document as it was last read, with its status. */
  readonly document: Document;
  /** The run that failed, with its stage and error, when the deployment still lists it. */
  readonly run: IngestionRun | undefined;

  constructor(document: Document, run: IngestionRun | undefined) {
    const stage = run?.stage ? ` at ${run.stage}` : '';
    const reason = run?.error ? `: ${run.error}` : '.';
    super(`The ingestion of ${document.name} (${document.id}) ended ${document.status}${stage}${reason}`);
    this.name = 'IngestionFailedError';
    this.document = document;
    this.run = run;
  }

  /** Why the run failed, as the run says it. */
  get error(): string | null | undefined {
    return this.run?.error;
  }
}

/** The convenience helpers over the typed client: an upload that resumes, a wait for an ingestion, and typed streams. */
export interface PrismRag {
  /** The typed client of every route. */
  readonly api: PrismRagClient;
  readonly datasets: {
    /** Uploads a file to a dataset in parts through a resumable session; a part that fails is sent again. */
    upload(datasetId: string, file: Blob, fileName: string, options?: UploadOptions): Promise<Document>;
  };
  readonly documents: {
    /** Resolves with the document when its ingestion succeeded; rejects with an `IngestionFailedError` when it failed. */
    waitForIngestion(datasetId: string, documentId: string, options?: WaitOptions): Promise<Document>;
  };
  readonly assistants: {
    /** Asks an assistant and yields the answer's events as they arrive. */
    ask(
      assistantId: string,
      question: string | CompletionRequest,
      signal?: AbortSignal,
    ): AsyncGenerator<AssistantEvent>;
  };
  readonly agents: {
    /** Runs an agent and yields the run's events as they arrive. */
    run(agentId: string, query: string | StartRunRequest, signal?: AbortSignal): AsyncGenerator<AgentRunEvent>;
  };
}

const defaultPartSize = 8 * 1024 * 1024;
const finished = new Set(['succeeded', 'failed', 'cancelled']);
const stateChanging = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

/**
 * Creates the typed client and its convenience helpers. The options are those of `createPrismRagClient`; the streams
 * and the uploads carry the same credential, workspace and anti-forgery token.
 */
export function createPrismRag(options: PrismRagClientOptions = {}): PrismRag {
  const api = createPrismRagClient(options);
  const fetchImplementation = options.fetch ?? ((input: Request) => globalThis.fetch(input));
  const baseUrl = (options.baseUrl ?? '').replace(/\/$/, '');

  async function request(method: string, path: string, body?: BodyInit, contentType?: string, signal?: AbortSignal) {
    const headers = new Headers();
    if (contentType) {
      headers.set('Content-Type', contentType);
    }

    if (options.apiKey) {
      headers.set('Authorization', `Bearer ${options.apiKey}`);
    } else if (stateChanging.has(method)) {
      const token = await options.antiforgeryToken?.();
      if (token) {
        headers.set('X-CSRF-TOKEN', token);
      }
    }

    const workspace = options.workspace?.();
    if (workspace) {
      headers.set('X-Workspace-Id', workspace);
    }

    return new Request(`${baseUrl}${path}`, {
      method,
      headers,
      body: body ?? null,
      credentials: options.apiKey ? 'omit' : 'include',
      signal: signal ?? null,
    });
  }

  async function send<T>(
    method: string,
    path: string,
    body?: BodyInit,
    contentType?: string,
    signal?: AbortSignal,
  ): Promise<T> {
    let response: Response;
    try {
      response = await fetchImplementation(await request(method, path, body, contentType, signal));
    } catch (error) {
      if (signal?.aborted) {
        throw error;
      }

      throw new ApiError(
        0,
        'network.failed',
        error instanceof Error ? error.message : 'The request did not reach the server.',
      );
    }

    if (!response.ok) {
      throw await apiErrorOf(response);
    }

    const text = await response.text();
    return (text.length > 0 ? JSON.parse(text) : undefined) as T;
  }

  const json = (value: unknown) => JSON.stringify(value);

  // An answer or a run started by a POST is not resumed by sending the POST again.
  const streamOptions = { retries: 0, ...(options.fetch ? { fetch: options.fetch } : {}) };
  const segment = encodeURIComponent;

  async function upload(
    datasetId: string,
    file: Blob,
    fileName: string,
    uploadOptions: UploadOptions = {},
  ): Promise<Document> {
    const signal = uploadOptions.signal;
    const base = `/api/v1/datasets/${segment(datasetId)}/uploads`;
    const session = uploadOptions.uploadId
      ? await send<Schemas['UploadSessionDto']>(
          'GET',
          `${base}/${segment(uploadOptions.uploadId)}`,
          undefined,
          undefined,
          signal,
        )
      : await send<Schemas['UploadSessionDto']>(
          'POST',
          base,
          json({ fileName, size: file.size }),
          'application/json',
          signal,
        );
    const largest = Number(session.maxPartBytes) > 0 ? Number(session.maxPartBytes) : defaultPartSize;
    const partSize = Math.max(1, Math.min(uploadOptions.partSize ?? defaultPartSize, largest));
    const attempts = Math.max(1, uploadOptions.maxAttempts ?? 3);
    let received = receivedParts(session);
    const parts = Math.max(1, Math.ceil(file.size / partSize));
    for (let number = 1; number <= parts; number += 1) {
      const part = file.slice((number - 1) * partSize, Math.min(file.size, number * partSize));
      if (received.get(number) === part.size) {
        continue;
      }

      received = await sendPart(`${base}/${segment(session.id)}`, number, part, attempts, signal);
    }

    const digest = await crypto.subtle.digest('SHA-256', await file.arrayBuffer());
    const sha256 = [...new Uint8Array(digest)].map((byte) => byte.toString(16).padStart(2, '0')).join('');
    return send<Document>(
      'POST',
      `${base}/${segment(session.id)}/complete`,
      json({ sha256, autoParse: uploadOptions.autoParse ?? false }),
      'application/json',
      signal,
    );
  }

  // Sends one part; after a failure that may have left it stored, the session says whether it arrived before it is sent again.
  async function sendPart(path: string, number: number, part: Blob, attempts: number, signal?: AbortSignal) {
    for (let attempt = 1; ; attempt += 1) {
      try {
        const session = await send<Schemas['UploadSessionDto']>(
          'PUT',
          `${path}/parts/${String(number)}`,
          part,
          'application/octet-stream',
          signal,
        );
        return receivedParts(session);
      } catch (error) {
        if (signal?.aborted || !transient(error)) {
          throw error;
        }

        if (attempt >= attempts) {
          throw new UploadInterruptedError(path.slice(path.lastIndexOf('/') + 1), number, error);
        }

        const session = await send<Schemas['UploadSessionDto']>('GET', path, undefined, undefined, signal);
        const received = receivedParts(session);
        if (received.get(number) === part.size) {
          return received;
        }
      }
    }
  }

  async function waitForIngestion(
    datasetId: string,
    documentId: string,
    waitOptions: WaitOptions = {},
  ): Promise<Document> {
    const interval = waitOptions.pollInterval ?? 1000;
    const until = waitOptions.timeout === undefined ? undefined : Date.now() + waitOptions.timeout;
    const dataset = `/api/v1/datasets/${segment(datasetId)}`;
    for (;;) {
      const document = await send<Document>(
        'GET',
        `${dataset}/documents/${segment(documentId)}`,
        undefined,
        undefined,
        waitOptions.signal,
      );
      if (finished.has(document.status)) {
        if (document.status === 'succeeded') {
          return document;
        }

        const runs = await send<Schemas['PageOfIngestionRunDto']>(
          'GET',
          `${dataset}/ingestion-runs?limit=200`,
          undefined,
          undefined,
          waitOptions.signal,
        );
        const run = runs.items
          .filter((item) => item.documentId === documentId && item.status === document.status)
          .sort((left, right) => right.createdAt.localeCompare(left.createdAt))[0];
        throw new IngestionFailedError(document, run);
      }

      if (until !== undefined && Date.now() >= until) {
        const timeout = new Error(
          `The ingestion of ${document.name} (${documentId}) had not ended in time; it is ${document.status}.`,
        );
        timeout.name = 'TimeoutError';
        throw timeout;
      }

      await delay(interval, waitOptions.signal);
    }
  }

  async function* ask(
    assistantId: string,
    question: string | CompletionRequest,
    signal?: AbortSignal,
  ): AsyncGenerator<AssistantEvent> {
    const body = typeof question === 'string' ? { question } : question;
    const post = await request(
      'POST',
      `/api/v1/assistants/${segment(assistantId)}/completions`,
      json({ ...body, stream: true }),
      'application/json',
      signal,
    );
    yield* streamEvents<CompletionEventData>(post, { ...streamOptions, ...(signal ? { signal } : {}) });
  }

  async function* run(
    agentId: string,
    query: string | StartRunRequest,
    signal?: AbortSignal,
  ): AsyncGenerator<AgentRunEvent> {
    const body = typeof query === 'string' ? { query } : query;
    const post = await request(
      'POST',
      `/api/v1/agents/${segment(agentId)}/runs`,
      json({ ...body, stream: true }),
      'application/json',
      signal,
    );
    yield* streamEvents<RunEventData>(post, { ...streamOptions, ...(signal ? { signal } : {}) });
  }

  return {
    api,
    datasets: { upload },
    documents: { waitForIngestion },
    assistants: { ask },
    agents: { run },
  };
}

function receivedParts(session: Schemas['UploadSessionDto']) {
  return new Map(session.parts.map((part) => [Number(part.number), Number(part.size)]));
}

function transient(error: unknown) {
  return error instanceof ApiError
    ? error.status === 0 || error.status === 408 || error.status === 429 || error.status >= 500
    : true;
}

function delay(milliseconds: number, signal?: AbortSignal) {
  return new Promise<void>((resolve, reject) => {
    const timer = setTimeout(resolve, milliseconds);
    signal?.addEventListener(
      'abort',
      () => {
        clearTimeout(timer);
        reject(signal.reason instanceof Error ? signal.reason : new Error('The wait was aborted.'));
      },
      { once: true },
    );
  });
}
