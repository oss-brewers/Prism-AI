import type { components } from '@prismrag/client';
import { http, HttpResponse } from 'msw';

import { origin } from '@/test/api';
import { server } from '@/test/server';

type Schemas = components['schemas'];

export function dataset(change: Partial<Schemas['DatasetDto']> = {}): Schemas['DatasetDto'] {
  return {
    id: 'ds1',
    name: 'Handbook',
    description: 'Staff policies',
    language: 'English',
    sharingScope: 'private',
    ownerUserId: 'usr_01',
    embeddingModel: 'embed@main@scripted',
    embeddingDimensions: 64,
    priority: 0,
    parsingMode: {
      template: 'general',
      pipelineVersionId: null,
      parser: { pageRanges: null },
      chunker: { chunkSize: 512, overlapPercent: 0, delimiters: ['\n'] },
      indexer: { filenameWeight: 0.1, embeddedFields: ['text'] },
    },
    stats: { documents: 2, chunks: 0, tokens: 0, bytes: 100 },
    createdAt: '2026-11-28T09:00:00Z',
    updatedAt: '2026-11-28T09:00:00Z',
    ...change,
  };
}

export function document(change: Partial<Schemas['DocumentDto']> = {}): Schemas['DocumentDto'] {
  return {
    id: 'doc1',
    datasetId: 'ds1',
    name: 'leave.txt',
    mediaType: 'text/plain',
    sizeBytes: 40,
    status: 'succeeded',
    enabled: true,
    activeGeneration: 1,
    stats: { pages: 1, chunks: 3, tokens: 30 },
    uploadedBy: 'usr_01',
    createdAt: '2026-11-28T09:00:00Z',
    updatedAt: '2026-11-28T09:00:00Z',
    ...change,
  };
}

export function run(change: Partial<Schemas['IngestionRunDto']> = {}): Schemas['IngestionRunDto'] {
  return {
    id: 'run1',
    documentId: 'doc1',
    datasetId: 'ds1',
    trigger: 'manual',
    status: 'running',
    stage: 'parse',
    progress: 50,
    attempt: 1,
    targetGeneration: 1,
    configHash: 'hash',
    createdAt: '2026-11-28T09:00:00Z',
    startedAt: '2026-11-28T09:00:01Z',
    finishedAt: null,
    error: null,
    version: 1,
    ...change,
  };
}

/** Answers a dataset's progress stream with the runs given, as progress events after a delay, and keeps it open. */
export function delayedProgressStream(datasetId: string, delay: number, ...runs: Schemas['IngestionRunDto'][]) {
  server.use(
    http.get(`${origin}/api/v1/datasets/${datasetId}/events`, () => {
      const encoder = new TextEncoder();
      let timer: ReturnType<typeof setTimeout> | undefined;
      const stream = new ReadableStream<Uint8Array>({
        start(controller) {
          timer = setTimeout(() => {
            timer = undefined;
            try {
              for (const item of runs) {
                controller.enqueue(
                  encoder.encode(`id: ${String(item.version)}\nevent: progress\ndata: ${JSON.stringify(item)}\n\n`),
                );
              }
            } catch (error) {
              // The page, or the end of its test, closed the stream before the delay ran out (D-R1-67).
              if ((error as { code?: string }).code !== 'ERR_INVALID_STATE') {
                throw error;
              }
            }
          }, delay);
        },
        cancel() {
          // The page stopped reading: nothing more is sent.
          clearTimeout(timer);
        },
      });
      return new HttpResponse(stream, { headers: { 'Content-Type': 'text/event-stream' } });
    }),
  );
}

/** Answers a dataset's progress stream with the runs given at once, and keeps it open. */
export function progressStream(datasetId: string, ...runs: Schemas['IngestionRunDto'][]) {
  delayedProgressStream(datasetId, 0, ...runs);
}
