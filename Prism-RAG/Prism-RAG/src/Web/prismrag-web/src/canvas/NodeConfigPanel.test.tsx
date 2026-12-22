import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { answer } from '@/test/api';
import { defined, renderCanvas } from '@/test/canvas';

import { agentCatalogue, pipelineCatalogue, supportAgent, tokenPipeline } from './canvasFixtures';
import { documentToCanvas } from './canvasSerializer';
import { createCanvasStore } from './canvasStore';
import { customFields, NodeConfigPanel, templateFields } from './NodeConfigPanel';

function configure(nodeId: string, document = supportAgent, catalogue = agentCatalogue) {
  const store = createCanvasStore(documentToCanvas(document, catalogue), catalogue);
  act(() => {
    store.getState().openConfig(nodeId);
  });
  renderCanvas(<NodeConfigPanel />, store);
  return store;
}

function configOf(store: ReturnType<typeof configure>, id: string) {
  return store.getState().nodes.find((node) => node.id === id)?.data.config;
}

beforeEach(() => {
  answer('get', '/api/v1/catalog/tools', [
    {
      name: 'web_search',
      description: 'Searches the web.',
      parameterSchema: {},
      settingsSchema: {},
      credentialKinds: [],
      hasSideEffects: false,
      requiresApprovalByDefault: false,
    },
    {
      name: 'send_email',
      description: 'Sends an email.',
      parameterSchema: {},
      settingsSchema: {},
      credentialKinds: [],
      hasSideEffects: true,
      requiresApprovalByDefault: true,
    },
  ]);
  answer('get', '/api/v1/mcp-servers', [
    {
      id: 'srv1',
      name: 'files',
      transport: 'http',
      url: 'https://mcp.example',
      command: null,
      arguments: [],
      headers: [],
      tools: {},
      createdAt: '2026-12-01T09:00:00Z',
      updatedAt: '2026-12-01T09:00:00Z',
    },
  ]);
  answer('get', '/api/v1/mcp-servers/srv1/tools', [
    { name: 'read', description: 'Reads.', schema: {}, requireApproval: false },
    { name: 'write', description: 'Writes.', schema: {}, requireApproval: true },
  ]);
});

/** NodeConfigPanelTests (WP-6.15): the configuration of the node being configured. */
describe('NodeConfigPanel', () => {
  it('generates a form from the type schema, and applies it to the node', async () => {
    const store = configure('kb');

    // The query is text, a template, so it has the variable picker; the number is the form's.
    expect(screen.getByRole('combobox', { name: 'query' })).toHaveValue('{{sys.query}}');
    const topN = screen.getByRole('spinbutton', { name: 'topN' });
    await userEvent.clear(topN);
    await userEvent.type(topN, '12');
    await userEvent.click(screen.getByRole('button', { name: 'Apply' }));

    expect(configOf(store, 'kb')).toEqual({ query: '{{sys.query}}', topN: 12 });
  });

  it('shows the schema form validation messages and applies nothing', async () => {
    const store = configure('answer');
    const retries = screen.getByRole('spinbutton', { name: 'retries' });
    await userEvent.type(retries, '-3');
    await userEvent.click(screen.getByRole('button', { name: 'Apply' }));

    expect(await screen.findByText(/must be >= 0/)).toBeInTheDocument();
    expect(configOf(store, 'answer')?.retries).toBeUndefined();
  });

  it('commits a text field, the name and the error policy as changes of the node', async () => {
    const store = configure('answer');
    const prompt = screen.getByRole('combobox', { name: 'System prompt' });
    fireEvent.change(prompt, { target: { value: 'Be brief.', selectionStart: 9 } });
    fireEvent.blur(prompt);
    expect(configOf(store, 'answer')?.systemPrompt).toBe('Be brief.');

    const name = screen.getByRole('textbox', { name: 'Name' });
    await userEvent.type(name, 'Answerer{Enter}');
    expect(store.getState().nodes.find((node) => node.id === 'answer')?.data.name).toBe('Answerer');

    await userEvent.click(screen.getByRole('combobox', { name: 'On failure' }));
    await userEvent.click(screen.getByRole('option', { name: 'Go on by the error port' }));
    expect(configOf(store, 'answer')?.onError).toEqual({ action: 'branch' });
    const retries = screen.getByRole('textbox', { name: 'Retries' });
    await userEvent.type(retries, '2{Enter}');
    expect(configOf(store, 'answer')?.onError).toEqual({ action: 'branch', retries: 2 });
  });

  it('chooses the tools of an Agent node, from the catalogue and an MCP server', async () => {
    const store = configure('answer');
    await userEvent.click(await screen.findByRole('checkbox', { name: 'web_search' }));
    expect(configOf(store, 'answer')?.tools).toEqual(['web_search']);
    expect(screen.getByRole('checkbox', { name: 'send_email (changes things outside the run)' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('checkbox', { name: 'All tools of files' }));
    expect(configOf(store, 'answer')?.mcpTools).toEqual([{ server: 'files' }]);
    await userEvent.click(await screen.findByRole('checkbox', { name: 'write' }));
    expect(configOf(store, 'answer')?.mcpTools).toEqual([{ server: 'files', tools: ['read'] }]);
    await userEvent.click(screen.getByRole('checkbox', { name: 'write' }));
    expect(configOf(store, 'answer')?.mcpTools).toEqual([{ server: 'files' }]);
    await userEvent.click(screen.getByRole('checkbox', { name: 'All tools of files' }));
    expect(configOf(store, 'answer')?.mcpTools).toBeUndefined();
  });

  it('edits an Agent node structured output as a JSON Schema, refusing what is not one', () => {
    const store = configure('answer');
    const editor = screen.getByRole('textbox', { name: /Structured output/ });

    fireEvent.change(editor, { target: { value: '{ not json' } });
    fireEvent.blur(editor);
    expect(screen.getByText('This is not valid JSON.')).toBeInTheDocument();
    fireEvent.change(editor, { target: { value: '[1]' } });
    fireEvent.blur(editor);
    expect(screen.getByText('Write a JSON Schema object with a type.')).toBeInTheDocument();
    fireEvent.change(editor, { target: { value: '{"type":"object","properties":{"answer":{"type":"string"}}}' } });
    fireEvent.blur(editor);
    expect(configOf(store, 'answer')?.outputSchema).toEqual({
      type: 'object',
      properties: { answer: { type: 'string' } },
    });
    fireEvent.change(editor, { target: { value: '' } });
    fireEvent.blur(editor);
    expect(configOf(store, 'answer')?.outputSchema).toBeUndefined();
  });

  it('builds the cases of a Switch, each case a port', async () => {
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    const id = defined(store.getState().addNode('switch'));
    act(() => {
      store.getState().openConfig(id);
    });
    renderCanvas(<NodeConfigPanel />, store);

    await userEvent.click(screen.getByRole('button', { name: 'Add case' }));
    const first = screen.getByRole('group', { name: 'Case case_1' });
    await userEvent.type(within(first).getByRole('textbox', { name: 'Value' }), '{{{{sys.query}}{Enter}');
    await userEvent.type(within(first).getByRole('textbox', { name: 'Compared with' }), 'refund{Enter}');
    await userEvent.click(within(first).getByRole('combobox', { name: 'Comparison' }));
    await userEvent.click(screen.getByRole('option', { name: 'contains' }));
    expect(configOf(store, id)?.cases).toEqual([
      {
        name: 'case_1',
        condition: { kind: 'condition', left: '{{sys.query}}', operator: 'contains', right: 'refund' },
      },
    ]);

    await userEvent.click(within(first).getByRole('button', { name: 'Add condition' }));
    await userEvent.click(defined(within(first).getAllByRole('combobox', { name: 'Comparison' })[1]));
    await userEvent.click(screen.getByRole('option', { name: 'is empty' }));
    await userEvent.click(within(first).getByRole('combobox', { name: 'Holds when' }));
    await userEvent.click(screen.getByRole('option', { name: 'any condition holds' }));
    expect(configOf(store, id)?.cases).toEqual([
      {
        name: 'case_1',
        condition: {
          kind: 'group',
          logic: 'or',
          conditions: [
            { kind: 'condition', left: '{{sys.query}}', operator: 'contains', right: 'refund' },
            { kind: 'condition', left: '', operator: 'is_empty' },
          ],
        },
      },
    ]);
    // The case is a port of the node, which an edge can leave from.
    expect(store.getState().connect({ source: id, target: 'reply', sourceHandle: 'case_1' }).ok).toBe(true);

    await userEvent.click(defined(within(first).getAllByRole('button', { name: 'Remove condition' })[1]));
    expect((configOf(store, id)?.cases as { condition: unknown }[])[0]?.condition).toEqual({
      kind: 'condition',
      left: '{{sys.query}}',
      operator: 'contains',
      right: 'refund',
    });
    await userEvent.type(
      within(first).getByRole('textbox', { name: 'Case name (its port)' }),
      '{Backspace}{Backspace}x{Enter}',
    );
    expect((configOf(store, id)?.cases as { name: string }[])[0]?.name).toBe('casex');
    await userEvent.click(screen.getByRole('button', { name: 'Remove case' }));
    expect(configOf(store, id)?.cases).toEqual([]);
  });

  it('edits the heading rules of a pipeline title chunker', async () => {
    const store = configure('chunk', tokenPipeline, pipelineCatalogue);

    await userEvent.click(screen.getByRole('checkbox', { name: 'Decimal numbering (1, 1.1, 1.1.1)' }));
    expect(configOf(store, 'chunk')?.ruleSets).toEqual(['markdown', 'decimal']);
    await userEvent.click(screen.getByRole('button', { name: 'Add rule set' }));
    expect(configOf(store, 'chunk')?.customRuleSets).toEqual({ rules_1: ['^#\\s'] });
    const set = screen.getByRole('group', { name: 'Rule set rules_1' });
    await userEvent.click(within(set).getByRole('button', { name: 'Add level' }));
    const level = within(set).getByRole('textbox', { name: 'Level 2 pattern' });
    await userEvent.type(level, '(({Enter}');
    expect(await within(set).findByText('This is not a valid regular expression.')).toBeInTheDocument();
    await userEvent.click(within(set).getByRole('button', { name: 'Remove rule set' }));
    await waitFor(() => {
      expect(configOf(store, 'chunk')?.customRuleSets).toBeUndefined();
    });
  });

  it('knows which fields each type edits with its own panel, and which are templates', () => {
    expect(customFields('switch')).toEqual(['cases']);
    expect(customFields('message')).toEqual([]);
    expect(templateFields(agentCatalogue.get('agent'), 'agent')).toEqual(['systemPrompt', 'userPrompt']);
    expect(templateFields(pipelineCatalogue.get('parser'), 'pipeline')).toEqual([]);
  });

  it('renders nothing without a node to configure, and closes', async () => {
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    let closed = false;
    renderCanvas(
      <NodeConfigPanel
        onClose={() => {
          closed = true;
        }}
      />,
      store,
    );
    expect(screen.queryByRole('region')).toBeNull();
    act(() => {
      store.getState().openConfig('reply');
    });
    await userEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(closed).toBe(true);
  });
});
