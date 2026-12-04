import type { components } from '@prismrag/client';
import { http, HttpResponse } from 'msw';

import { answer, origin } from '@/test/api';
import { server } from '@/test/server';

type Schemas = components['schemas'];

export function assistant(change: Partial<Schemas['AssistantDto']> = {}): Schemas['AssistantDto'] {
  return {
    id: 'as1',
    name: 'HR helper',
    description: 'Answers from the handbook',
    chatModel: 'chat@main@scripted',
    generation: {
      preset: 'precise',
      temperature: 0.2,
      topP: 0.75,
      presencePenalty: 0.5,
      frequencyPenalty: 0.5,
      maxOutputTokens: 4096,
    },
    greeting: 'Hello! Ask me about the handbook.',
    datasets: ['ds1'],
    systemPrompt: 'Answer from {knowledge}.',
    variables: [],
    retrieval: {
      similarityThreshold: 0.2,
      keywordWeight: 0.7,
      rerankCandidates: 64,
      topN: 8,
      fusion: 'weighted-sum',
      kinds: null,
      highlight: false,
    },
    emptyResponse: null,
    features: {
      citations: true,
      multiTurn: false,
      keywordAnalysis: false,
      textToSpeech: false,
      relatedQuestions: false,
    },
    ownerUserId: 'usr_01',
    warnings: [],
    createdAt: '2026-11-28T09:00:00Z',
    updatedAt: '2026-11-28T09:00:00Z',
    hasAvatar: false,
    agentic: { model: null, effort: 'medium' },
    hasCustomAgenticTemplate: false,
    ...change,
  };
}

export function conversation(change: Partial<Schemas['ConversationDto']> = {}): Schemas['ConversationDto'] {
  return {
    id: 'conv1',
    assistant: 'as1',
    title: 'Annual leave',
    messageCount: 2,
    createdAt: '2026-11-28T10:00:00Z',
    lastMessageAt: '2026-11-28T10:00:05Z',
    ...change,
  };
}

export function source(change: Partial<Schemas['SourceRef']> = {}): Schemas['SourceRef'] {
  return {
    id: 1,
    kind: 'corpus',
    chunkId: 'c1',
    document: 'doc1',
    documentName: 'Leave policy.pdf',
    dataset: 'ds1',
    pages: [3],
    positions: null,
    score: 0.9,
    sourceUrl: null,
    text: 'Annual leave is twenty-five days a year.',
    ...change,
  };
}

export function message(change: Partial<Schemas['MessageDto']> = {}): Schemas['MessageDto'] {
  return {
    id: 'm1',
    seq: 1,
    role: 'user',
    content: 'How much leave do I get?',
    reasoning: null,
    mode: null,
    usage: null,
    finishReason: null,
    citations: [],
    references: [],
    feedback: null,
    createdAt: '2026-11-28T10:00:00Z',
    ...change,
  };
}

/** A stored exchange: the question and its cited answer. */
export function exchange(): Schemas['MessageDto'][] {
  return [
    message(),
    message({
      id: 'm2',
      seq: 2,
      role: 'assistant',
      content: 'You get 25 days a year.',
      mode: 'naive',
      usage: { inputTokens: 120, outputTokens: 9 },
      finishReason: 'stop',
      citations: [{ start: 0, end: 23, sources: [1] }],
      references: [source()],
    }),
  ];
}

export function dataset(change: Partial<Schemas['DatasetDto']> = {}): Schemas['DatasetDto'] {
  return {
    id: 'ds1',
    name: 'Handbook',
    description: 'Staff policies',
    language: 'English',
    sharingScope: 'workspace',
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
    stats: { documents: 2, chunks: 12, tokens: 300, bytes: 100 },
    createdAt: '2026-11-28T09:00:00Z',
    updatedAt: '2026-11-28T09:00:00Z',
    ...change,
  };
}

/** The models and default models every settings form reads. */
export function modelAnswers() {
  answer('get', '/api/v1/models', [
    {
      reference: 'chat@main@scripted',
      name: 'chat',
      instanceName: 'main',
      providerId: 'scripted',
      capabilities: ['chat', 'streaming'],
    },
    {
      reference: 'embed@main@scripted',
      name: 'embed',
      instanceName: 'main',
      providerId: 'scripted',
      capabilities: ['embedding'],
    },
  ]);
  answer('get', '/api/v1/default-models', [{ capability: 'chat', model: 'chat@main@scripted' }]);
  answer('get', '/api/v1/web-search-providers', [{ id: 'searxng', displayName: 'SearXNG', requiresApiKey: false }]);
}

/** Answers an assistant with its entity tag. */
export function assistantAnswer(body: Schemas['AssistantDto'] = assistant(), etag = '"v1"') {
  server.use(
    http.get(`${origin}/api/v1/assistants/${body.id}`, () => HttpResponse.json(body, { headers: { ETag: etag } })),
  );
}

/** A server-sent event as the completion route writes it. */
export function sse(id: number, name: string, data: Record<string, unknown>): string {
  return `id: ${String(id)}\nevent: ${name}\ndata: ${JSON.stringify({ schemaVersion: 1, ...data })}\n\n`;
}
