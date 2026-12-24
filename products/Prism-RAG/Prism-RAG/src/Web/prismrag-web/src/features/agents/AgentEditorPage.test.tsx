import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type * as Flow from '@xyflow/react';
import { http, HttpResponse } from 'msw';
import { beforeAll, describe, expect, it, vi } from 'vitest';

import { agentTypes, supportAgent } from '@/canvas/canvasFixtures';
import { answer, origin, problem, signedIn } from '@/test/api';
import { defined, stubLayoutForTheGraphLibrary } from '@/test/canvas';
import { findDialog, renderRoutes } from '@/test/render';
import { server } from '@/test/server';

import { AgentEditorPage } from './AgentEditorPage';

// jsdom lays nothing out, so the minimap's scale is not a number and it renders without end; the browser journeys
// show it.
vi.mock('@xyflow/react', async (importOriginal) => ({
  ...(await importOriginal<typeof Flow>()),
  MiniMap: () => null,
}));

beforeAll(() => {
  stubLayoutForTheGraphLibrary();
});

const agent = {
  id: 'agt_1',
  name: 'Support',
  description: null,
  kind: 'conversational',
  sharingScope: 'private',
  ownerUserId: 'usr_01',
  tags: [],
  publishedVersion: 1,
  draftHash: 'h1',
  createdAt: '2026-12-02T09:00:00Z',
  updatedAt: '2026-12-02T09:00:00Z',
};

const version = {
  number: 1,
  name: null,
  notes: 'First',
  definitionHash: 'h0',
  publishedAt: '2026-12-01T09:00:00Z',
  publishedBy: 'usr_01',
  isPublished: true,
};

function serveEditor(checklist: unknown[] = []) {
  signedIn();
  answer('get', '/api/v1/agents/agt_1', agent);
  answer('get', '/api/v1/catalog/nodes', agentTypes);
  answer('get', '/api/v1/agents/agt_1/publishing', { public: false, exposeInputs: false });
  answer('get', '/api/v1/agents/agt_1/versions', [version]);
  answer('get', '/api/v1/agents/agt_1/versions/1', { ...version, canvas: supportAgent });
  const saves: Request[] = [];
  server.use(
    http.get(`${origin}/api/v1/agents/agt_1/draft`, () =>
      HttpResponse.json(
        { canvas: supportAgent, hash: 'h1', checklist: { items: checklist, hasErrors: checklist.length > 0 } },
        { headers: { ETag: '"v1"' } },
      ),
    ),
    http.put(`${origin}/api/v1/agents/agt_1/draft`, ({ request }) => {
      saves.push(request.clone());
      return HttpResponse.json(
        { canvas: supportAgent, hash: 'h2', checklist: { items: [], hasErrors: false } },
        { headers: { ETag: '"v2"' } },
      );
    }),
  );
  renderRoutes([{ path: '/agents/:agentId', element: <AgentEditorPage /> }], '/agents/agt_1');
  return saves;
}

/** The canvas of an agent, its draft read and saved through the API. */
describe('AgentEditorPage', () => {
  it('loads the draft, shows its checklist, and checks it again', async () => {
    serveEditor([{ nodeId: 'kb', severity: 'error', code: 'resource.missing', message: 'The dataset is gone.' }]);
    const validated = answer('post', '/api/v1/agents/agt_1\\:validate', { items: [], hasErrors: false });

    expect(await screen.findByRole('heading', { name: 'Support', level: 1 })).toBeInTheDocument();
    await waitFor(() => {
      expect(document.querySelector('.react-flow__node[data-id="kb"]')).not.toBeNull();
    });
    expect(screen.getByRole('button', { name: /kb: The dataset is gone/ })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Check again' }));
    expect(await screen.findByText('Nothing to fix.')).toBeInTheDocument();
    expect(validated).toHaveLength(1);
  });

  it('saves a change with the draft tag, and says when it is saved', async () => {
    const saves = serveEditor();
    await waitFor(() => {
      expect(document.querySelector('.react-flow__node[data-id="answer"]')).not.toBeNull();
    });
    const surface = screen.getByTestId('flow-canvas');
    act(() => {
      surface.focus();
    });
    fireEvent.keyDown(surface, { key: 'ArrowRight' });
    fireEvent.keyDown(surface, { key: 'ArrowRight', altKey: true });

    expect(await screen.findByText('All changes saved', {}, { timeout: 5000 })).toBeInTheDocument();
    await waitFor(() => {
      expect(saves).toHaveLength(1);
    });
    expect(defined(saves[0]).headers.get('If-Match')).toBe('"v1"');
  });

  it('publishes the draft, and restores a version as the draft after a confirmation', async () => {
    serveEditor();
    const published = answer('post', '/api/v1/agents/agt_1\\:publish', { ...version, number: 2, notes: 'Second' }, 201);
    const restored = answer('post', '/api/v1/agents/agt_1/versions/1\\:restore', {
      canvas: supportAgent,
      hash: 'h0',
      checklist: { items: [], hasErrors: false },
    });
    await userEvent.click(await screen.findByRole('tab', { name: 'Versions' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'What changed' }), 'Second');
    await userEvent.click(screen.getByRole('button', { name: 'Publish' }));
    await waitFor(() => {
      expect(published).toHaveLength(1);
    });

    const first = defined((await screen.findByText('Version 1')).closest('li'));
    await userEvent.click(within(first).getByRole('button', { name: 'Restore' }));
    const { button } = await findDialog();
    await userEvent.click(button('Restore'));
    await waitFor(() => {
      expect(restored).toHaveLength(1);
    });
  });

  it('shows the run and the trace beside the canvas, and opens the embed dialog', async () => {
    serveEditor();
    await userEvent.click(await screen.findByRole('tab', { name: 'Run' }));
    expect(screen.getByRole('region', { name: 'Test run' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Trace' }));
    expect(screen.getByRole('button', { name: 'Select a node to debug it' })).toBeDisabled();
    expect(screen.getByText('Run the agent to see its trace.')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Embed' }));
    const { dialog } = await findDialog();
    expect(dialog).toHaveTextContent('Embed the agent');
  });

  it('says so when the agent cannot be read', async () => {
    signedIn();
    answer('get', '/api/v1/agents/agt_9', () => problem(404, 'agents.not_found', 'There is no agent.'));
    renderRoutes([{ path: '/agents/:agentId', element: <AgentEditorPage /> }], '/agents/agt_9');

    expect(await screen.findByText('There is no such canvas, or you cannot see it.')).toBeInTheDocument();
  });
});
