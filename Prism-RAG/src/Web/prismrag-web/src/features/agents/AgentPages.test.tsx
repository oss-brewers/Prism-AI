import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import type { Agent } from '@/api/agents';
import { answer, signedIn } from '@/test/api';
import { defined } from '@/test/canvas';
import { findDialog, renderRoutes, renderWithProviders } from '@/test/render';

import { AgentListPage, TemplateGalleryPage } from './AgentListPage';
import { DebugNodeDialog } from './DebugNodeDialog';
import { RunHistoryPage } from './RunHistoryPage';

function agent(change: Partial<Agent> = {}): Agent {
  return {
    id: 'agt_1',
    name: 'Support',
    description: 'Answers customers.',
    kind: 'conversational',
    sharingScope: 'private',
    ownerUserId: 'usr_01',
    tags: ['support'],
    publishedVersion: null,
    draftHash: 'h',
    createdAt: '2026-12-02T09:00:00Z',
    updatedAt: '2026-12-02T09:00:00Z',
    ...change,
  };
}

const page = (items: Agent[]) => ({ items, nextCursor: null, total: null });

/** The agent list, the template gallery, the run history and the node debugger. */
describe('agent pages', () => {
  it('lists the agents with their state and tags, filters by tag, and creates one', async () => {
    signedIn();
    answer('get', '/api/v1/agents', (request) => {
      const tag = new URL(request.url).searchParams.get('tag');
      return Response.json(
        page(
          tag === 'sales'
            ? []
            : [agent(), agent({ id: 'agt_2', name: 'Seller', tags: ['sales'], publishedVersion: 2 })],
        ),
      );
    });
    const created = answer('post', '/api/v1/agents', agent({ id: 'agt_9', name: 'New one' }), 201);
    renderRoutes(
      [
        { path: '/agents', element: <AgentListPage /> },
        { path: '/agents/:agentId', element: <p>Canvas</p> },
      ],
      '/agents',
    );

    const list = await screen.findByRole('list', { name: 'Agents' });
    expect(await within(list).findByRole('link', { name: 'Support' })).toHaveAttribute('href', '/agents/agt_1');
    expect(within(list).getByText('Draft')).toBeInTheDocument();
    expect(within(list).getByText('Version 2 published')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'sales' }));
    expect(await screen.findByText('There are no agents yet.')).toBeInTheDocument();

    await userEvent.type(screen.getByRole('textbox', { name: 'Name of a new agent' }), 'New one');
    await userEvent.click(screen.getByRole('button', { name: 'Create agent' }));
    expect(await screen.findByText('Canvas')).toBeInTheDocument();
    expect(await defined(created[0]).json()).toEqual({ name: 'New one' });
  });

  it('makes an agent from a template, named as the person chooses', async () => {
    signedIn();
    answer('get', '/api/v1/agents/templates', [
      {
        slug: 'knowledge-qa',
        title: 'Knowledge Q&A',
        description: 'Answers from datasets.',
        category: 'knowledge',
        locale: 'en',
        kind: 'conversational',
      },
    ]);
    const created = answer('post', '/api/v1/agents', agent({ id: 'agt_5' }), 201);
    renderRoutes(
      [
        { path: '/agents/templates', element: <TemplateGalleryPage /> },
        { path: '/agents/:agentId', element: <p>Canvas</p> },
      ],
      '/agents/templates',
    );

    const card = await screen.findByRole('group', { name: 'Knowledge Q&A' });
    const name = within(card).getByRole('textbox', { name: 'Name of the agent' });
    await userEvent.clear(name);
    await userEvent.type(name, 'Handbook helper');
    await userEvent.click(within(card).getByRole('button', { name: 'Use this template' }));
    expect(await screen.findByText('Canvas')).toBeInTheDocument();
    expect(await defined(created[0]).json()).toEqual({ name: 'Handbook helper', template: 'knowledge-qa' });
  });

  it("lists an agent's runs and opens one in the trace viewer", async () => {
    signedIn();
    answer('get', '/api/v1/agents/agt_1', agent());
    answer('get', '/api/v1/agents/agt_1/runs', {
      items: [
        {
          id: 'run_1',
          status: 'failed',
          session: null,
          mode: 'test',
          versionHash: 'h',
          createdAt: '2026-12-02T10:00:00Z',
          finishedAt: null,
          steps: 3,
          outputs: null,
          error: null,
          usage: null,
          content: null,
        },
      ],
      nextCursor: null,
      total: null,
    });
    answer('get', '/api/v1/agents/agt_1/runs/run_1/trace', {
      run: 'run_1',
      status: 'failed',
      nodes: [
        {
          nodeId: 'order',
          step: 2,
          status: 'failed',
          startedAt: '2026-12-02T10:00:00Z',
          finishedAt: null,
          durationMs: 40,
          port: null,
          inputs: null,
          outputs: null,
          usage: null,
          error: 'The order API answered 500.',
        },
      ],
    });
    renderRoutes([{ path: '/agents/:agentId/runs/:runId?', element: <RunHistoryPage /> }], '/agents/agt_1/runs');

    expect(await screen.findByRole('heading', { name: 'Runs of Support' })).toBeInTheDocument();
    expect(screen.getByText('Choose a run to see its trace.')).toBeInTheDocument();
    await userEvent.click(await screen.findByRole('link', { name: /2026|12/ }));
    expect(await screen.findByRole('listitem', { name: 'order, Failed' })).toBeInTheDocument();
  });

  it('runs one node alone with the values it reads, and shows its outputs', async () => {
    const runner = vi.fn(async () =>
      Promise.resolve({
        run: 'run_d',
        status: 'succeeded',
        outputs: { content: 'Hello' },
        events: [
          {
            run: 'run_d',
            sequence: 1,
            at: '2026-12-02T10:00:00Z',
            type: 'node.completed',
            nodeId: 'answer',
            data: { durationMs: 5 },
          },
        ],
      }),
    );
    renderWithProviders(<DebugNodeDialog agentId="agt_1" nodeId="answer" onClose={() => undefined} runner={runner} />);
    const { dialog, button } = await findDialog();

    const nodes = within(dialog).getByRole('textbox', { name: /Outputs of the nodes it reads/, hidden: true });
    await userEvent.type(nodes, '{{not json');
    expect(within(dialog).getByText('This is not valid JSON.')).toBeInTheDocument();
    expect(button('Run the node')).toBeDisabled();
    await userEvent.clear(nodes);
    await userEvent.type(nodes, '{{"kb": {{"chunks": 2}}');
    await userEvent.type(within(dialog).getByRole('textbox', { name: /The user's message/, hidden: true }), 'Hi');
    await userEvent.click(button('Run the node'));

    expect(await within(dialog).findByText('The run ended: succeeded')).toBeInTheDocument();
    expect(within(dialog).getByText(/"content": "Hello"/)).toBeInTheDocument();
    await waitFor(() => {
      expect(runner).toHaveBeenCalledWith('agt_1', 'answer', { nodes: { kb: { chunks: 2 } }, sys: { query: 'Hi' } });
    });
  });
});
