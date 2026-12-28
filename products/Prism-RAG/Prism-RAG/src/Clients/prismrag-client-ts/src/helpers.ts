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

/** The question of an answer asked for, with its settings: the datasets, a template, the history and overrides. */
export type AnswerHttpRequest = Schemas['AnswerHttpRequest'];

/** A sentence the answer check removed, with why. */
export type UnsupportedSentence = NonNullable<Schemas['AnswerResponse']['unsupported']>[number];

/**
 * The data of each event of a streamed answer, by the event's name, as `POST /rag/v1/answers` writes it with
 * `stream: true`. Nothing of an answer is stored, so a dropped stream is not resumed: ask again.
 */
export interface AnswerEventDataMap {
  /** Retrieval finished: the passages found, those given to the model, and the sources the answer cites by number. */
  readonly 'retrieval.completed': {
    readonly strategy: string;
    readonly completeness: Schemas['Completeness'];
    readonly identity: Schemas['RetrievalIdentity'] | null;
    readonly found: number;
    readonly included: number;
    readonly sources: Schemas['SourceRef'][];
  };
  /** A piece of the model's reasoning, for a model that gives it. */
  readonly 'reasoning.delta': { readonly text: string };
  /** A piece of the answer's text, without citation markers. */
  readonly 'content.delta': { readonly text: string };
  /** The answer's citations: which spans of its text rest on which sources. */
  readonly citations: { readonly citations: Schemas['CitationSpan'][] };
  /** The answer check revised the answer: a client that showed the stream replaces what it showed. */
  readonly 'answer.revised': {
    readonly text: string;
    readonly citations: Schemas['CitationSpan'][];
    readonly removed: UnsupportedSentence[];
  };
  /** The tokens the model read and wrote. */
  readonly usage: Pick<Schemas['AnswerUsage'], 'inputTokens' | 'outputTokens'>;
  /** The answer ended: the whole text, its citations and sources, and why the model stopped. */
  readonly 'answer.completed': {
    readonly text: string;
    readonly citations: Schemas['CitationSpan'][];
    readonly sources: Schemas['SourceRef'][];
    readonly unsupported: UnsupportedSentence[];
    readonly completeness: Schemas['Completeness'];
    /** `stop`, `length`, or `empty` for the dataset's empty response. */
    readonly finishReason: string;
  };
  /** The answer failed after its stream began; nothing of it stands. */
  readonly error: Schemas['Problem'];
}

/** The names of the events of a streamed answer. */
export type AnswerEventName = keyof AnswerEventDataMap;

/** An event of a streamed answer; comparing `event` with a name narrows `data` to that event's data. */
export type AnswerEvent = {
  readonly [Name in AnswerEventName]: ServerEvent<AnswerEventDataMap[Name]> & { readonly event: Name };
}[AnswerEventName];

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

/** The convenience helpers over the typed client: an upload that resumes, a wait for an ingestion, and a typed answer stream. */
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
  readonly answers: {
    /** Asks a question of the datasets and yields the answer's events as they arrive. */
    ask(question: string | AnswerHttpRequest, signal?: AbortSignal): AsyncGenerator<AnswerEvent>;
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

  // An answer asked by a POST is not resumed by sending the POST again: nothing of it is stored.
  const streamOptions = { retries: 0, ...(options.fetch ? { fetch: options.fetch } : {}) };
  const segment = encodeURIComponent;

  async function upload(
    datasetId: string,
    file: Blob,
    fileName: string,
    uploadOptions: UploadOptions = {},
  ): Promise<Document> {
    const signal = uploadOptions.signal;
    const base = `/rag/v1/datasets/${segment(datasetId)}/uploads`;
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
    const dataset = `/rag/v1/datasets/${segment(datasetId)}`;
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

  async function* ask(question: string | AnswerHttpRequest, signal?: AbortSignal): AsyncGenerator<AnswerEvent> {
    const body = typeof question === 'string' ? { question } : question;
    const post = await request('POST', '/rag/v1/answers', json({ ...body, stream: true }), 'application/json', signal);
    // Each event's data is the one its name gives (AnswerEventDataMap), as the server writes it.
    yield* streamEvents(post, { ...streamOptions, ...(signal ? { signal } : {}) }) as AsyncGenerator<AnswerEvent>;
  }

  return {
    api,
    datasets: { upload },
    documents: { waitForIngestion },
    answers: { ask },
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
