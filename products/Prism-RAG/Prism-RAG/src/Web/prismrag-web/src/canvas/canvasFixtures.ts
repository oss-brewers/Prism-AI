import { catalogueOf } from './catalogue';
import type { CanvasDocument, NodeType } from './document';

function type(typeId: string, displayName: string, extra: Partial<NodeType> = {}): NodeType {
  return {
    typeId,
    displayName,
    category: 'agent',
    description: null,
    configSchema: { type: 'object', properties: {} },
    outputs: [{ name: 'default', dataType: 'message', allowsMultiple: false }],
    outputValues: [],
    bodyScope: null,
    bodyValues: [],
    requestPorts: [],
    repeatable: true,
    uiHints: {},
    inputs: [],
    configuredOutputs: null,
    configuredValues: null,
    ...extra,
  };
}

/** A node catalogue of an agent canvas, as the server lists it: enough types for every rule the editor applies. */
export const agentTypes: NodeType[] = [
  type('begin', 'Begin', {
    configSchema: {
      type: 'object',
      properties: {
        mode: { type: 'string', enum: ['conversational', 'task'] },
        greeting: { type: 'string', title: 'Greeting' },
      },
    },
  }),
  type('agent', 'Agent', {
    configSchema: {
      type: 'object',
      properties: {
        model: { type: 'string', title: 'Model', 'x-prismrag-resource': 'model' },
        systemPrompt: { type: 'string', title: 'System prompt' },
        userPrompt: { type: 'string', title: 'User prompt' },
        tools: { type: 'array', items: { type: 'string' } },
        mcpTools: { type: 'array', items: { type: 'object' } },
        outputSchema: { type: 'object' },
        citations: { type: 'boolean', default: true },
        retries: { type: 'integer', minimum: 0 },
      },
    },
    outputValues: [
      { name: 'content', type: 'string', description: 'The answer.' },
      { name: 'structured', type: 'object', description: null },
    ],
  }),
  type('retrieval', 'Retrieval', {
    configSchema: { type: 'object', properties: { query: { type: 'string' }, topN: { type: 'integer', default: 8 } } },
    outputValues: [
      { name: 'formalized_content', type: 'string', description: null },
      { name: 'chunks', type: 'array', description: null },
    ],
  }),
  type('switch', 'Switch', {
    configSchema: { type: 'object', properties: { cases: { type: 'array' } }, required: ['cases'] },
    configuredOutputs: 'cases',
    outputValues: [{ name: 'case', type: 'string', description: null }],
  }),
  type('categorize', 'Categorize', {
    configSchema: { type: 'object', properties: { query: { type: 'string' }, categories: { type: 'array' } } },
    configuredOutputs: 'categories',
  }),
  type('message', 'Message', { configSchema: { type: 'object', properties: { content: { type: 'string' } } } }),
  type('code', 'Code', { configuredValues: 'outputs' }),
  type('summary', 'Summary', {
    inputs: [{ name: 'in', dataType: 'text', allowsMultiple: false }],
    outputs: [{ name: 'out', dataType: 'text', allowsMultiple: false }],
  }),
  type('loop', 'Loop', {
    uiHints: { container: 'true' },
    bodyScope: 'loop',
    bodyValues: [{ name: 'index', type: 'number', description: 'The round.' }],
  }),
  type('iteration', 'Iteration', {
    uiHints: { container: 'true' },
    bodyScope: 'item',
    bodyValues: [{ name: 'value', type: 'any', description: null }],
  }),
];

/** A node catalogue of a pipeline canvas. */
export const pipelineTypes: NodeType[] = [
  type('begin', 'Begin', { category: 'ingestion' }),
  type('parser', 'Parser', { category: 'ingestion' }),
  type('chunker.token', 'Token chunker', { category: 'ingestion' }),
  type('chunker.title', 'Title chunker', { category: 'ingestion' }),
  type('transformer', 'Transformer', { category: 'ingestion' }),
  type('indexer', 'Indexer', { category: 'ingestion' }),
];

export const agentCatalogue = catalogueOf(agentTypes);
export const pipelineCatalogue = catalogueOf(pipelineTypes);

/** A conversational agent: a categorizer's ports, retrieval, an agent and two replies. */
export const supportAgent: CanvasDocument = {
  schemaVersion: '1.0',
  kind: 'agent',
  variables: {
    conversation: [{ key: 'tier', type: 'string', default: 'standard' }],
    environment: [{ key: 'ORDER_API_KEY', secret: true }],
  },
  nodes: [
    { id: 'begin', type: 'begin', config: { mode: 'conversational', greeting: 'Hi!' } },
    {
      id: 'route',
      type: 'categorize',
      config: { query: '{{sys.query}}', categories: [{ name: 'product' }, { name: 'order' }] },
      name: 'Route',
    },
    { id: 'kb', type: 'retrieval', config: { query: '{{sys.query}}', topN: 8 } },
    { id: 'answer', type: 'agent', config: { systemPrompt: 'You help.', userPrompt: '{{kb.formalized_content}}' } },
    { id: 'reply', type: 'message', config: { content: '{{answer.content}}' } },
    { id: 'sorry', type: 'message', config: { content: 'Order lookups are not here yet.' } },
  ],
  edges: [
    { from: 'begin', to: 'route' },
    { from: 'route', port: 'product', to: 'kb' },
    { from: 'route', port: 'order', to: 'sorry' },
    { from: 'kb', to: 'answer' },
    { from: 'answer', to: 'reply' },
  ],
  layout: {
    begin: { x: 0, y: 0 },
    route: { x: 300, y: 0 },
    kb: { x: 600, y: -100 },
    answer: { x: 900, y: -100 },
    reply: { x: 1200, y: -100 },
    sorry: { x: 600, y: 150 },
  },
};

/** A loop whose body holds two nodes, a node after it, and a document property this client does not know. */
export const loopAgent: CanvasDocument = {
  schemaVersion: '1.0',
  kind: 'agent',
  nodes: [
    { id: 'begin', type: 'begin', config: { mode: 'task' } },
    {
      id: 'repeat',
      type: 'loop',
      config: { maxRounds: 3 },
      body: {
        nodes: [
          { id: 'think', type: 'agent', config: { userPrompt: 'Round {{loop.index}}' } },
          { id: 'note', type: 'message', config: { content: '{{think.content}}' } },
        ],
        edges: [{ from: 'think', to: 'note' }],
      },
    },
    { id: 'done', type: 'message', config: { content: 'Done' } },
  ],
  edges: [
    { from: 'begin', to: 'repeat' },
    { from: 'repeat', to: 'done', port: null },
  ],
  layout: {
    begin: { x: 0, y: 0 },
    repeat: { x: 300, y: 0, width: 500, height: 300 },
    think: { x: 20, y: 70 },
    note: { x: 280, y: 70 },
    done: { x: 900, y: 0 },
  },
  meta: { author: 'kept as it is' },
};

/** A node of a type no plugin provides, kept with its configuration and a property of its own. */
export const unknownTypeAgent: CanvasDocument = {
  schemaVersion: '1.0',
  kind: 'agent',
  nodes: [
    { id: 'begin', type: 'begin' },
    { id: 'legacy', type: 'acme.legacy', config: { level: 3 }, note: 'from an older plugin' },
  ],
  edges: [{ from: 'begin', to: 'legacy', weight: 2 }],
  layout: { begin: { x: 0, y: 0 }, legacy: { x: 300, y: 0 } },
};

/** A custom ingestion pipeline. */
export const tokenPipeline: CanvasDocument = {
  schemaVersion: '1.0',
  kind: 'pipeline',
  nodes: [
    { id: 'begin', type: 'begin', config: {} },
    { id: 'parse', type: 'parser', config: { parser: 'auto' } },
    { id: 'chunk', type: 'chunker.title', config: { chunker: 'title', ruleSets: ['markdown'] } },
    { id: 'index', type: 'indexer', config: {} },
  ],
  edges: [
    { from: 'begin', to: 'parse' },
    { from: 'parse', to: 'chunk' },
    { from: 'chunk', to: 'index' },
  ],
  layout: { begin: { x: 0, y: 0 }, parse: { x: 300, y: 0 }, chunk: { x: 600, y: 0 }, index: { x: 900, y: 0 } },
};

/** Every fixture canvas, for the round trip. */
export const fixtureCanvases: Readonly<Record<string, CanvasDocument>> = {
  supportAgent,
  loopAgent,
  unknownTypeAgent,
  tokenPipeline,
};
