import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import type { Memory, MemoryItem } from '@/api/memories';
import { findAccessibilityViolations } from '@/test/a11y';
import { answer, signedIn } from '@/test/api';
import { defined } from '@/test/canvas';
import { findDialog, renderRoutes } from '@/test/render';

import { MemoryDetailPage, MemoryListPage, draftOf, mebibytes, requestOf } from './MemoryPages';

const prompt = (type: string) => ({ systemPrompt: `Default ${type} prompt.`, userPrompt: '{messages}', custom: false });

function memory(change: Partial<Memory> = {}): Memory {
  return {
    id: 'm1',
    name: 'Guests',
    description: 'What guests like.',
    embeddingModel: 'embed@main@openai',
    chatModel: null,
    types: ['raw', 'semantic'],
    sizeLimitBytes: 5 * 1024 * 1024,
    sizeBytes: 1024 * 1024,
    forgettingPolicy: 'fifo',
    isolation: 'per_user',
    extraction: { temperature: 0, prompts: { semantic: prompt('semantic') } },
    sharingScope: 'workspace',
    ownerUserId: 'usr_01',
    locked: true,
    messages: 4,
    items: 2,
    createdAt: '2026-12-03T09:00:00Z',
    updatedAt: '2026-12-03T09:00:00Z',
    ...change,
  };
}

function item(change: Partial<MemoryItem> = {}): MemoryItem {
  return {
    id: 'i1',
    type: 'semantic',
    content: 'Dana prefers green tea.',
    sourceMessageIds: ['msg1'],
    endUser: 'dana',
    agentId: null,
    sessionId: 's1',
    at: '2026-12-02T18:00:00Z',
    validFrom: null,
    validTo: null,
    forgotten: false,
    sizeBytes: 23,
    createdAt: '2026-12-02T18:00:00Z',
    updatedAt: '2026-12-02T18:00:00Z',
    score: null,
    ...change,
  };
}

function renderList() {
  return renderRoutes([{ path: '/memories', element: <MemoryListPage /> }], '/memories');
}

function renderDetail() {
  return renderRoutes([{ path: '/memories/:memoryId', element: <MemoryDetailPage /> }], '/memories/m1');
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('MemoryListPageTests', () => {
  it('lists the memories with their types, size, contents and sharing, and is accessible', async () => {
    signedIn();
    answer('get', '/api/v1/memories', [memory()]);
    const { container } = renderList();

    const table = await screen.findByRole('table', { name: 'Memories' });
    expect(within(table).getByRole('link', { name: 'Guests' })).toHaveAttribute('href', '/memories/m1');
    expect(within(table).getByText('Raw, Semantic')).toBeInTheDocument();
    expect(within(table).getByText('1.0 MiB of 5.0 MiB')).toBeInTheDocument();
    expect(within(table).getByText('Workspace')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('creates a memory with its types, limit, isolation and a custom prompt', async () => {
    signedIn();
    answer('get', '/api/v1/memories', []);
    const created = answer('post', '/api/v1/memories', memory());
    renderList();

    expect(await screen.findByText('There are no memories yet.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'New memory' }));
    await userEvent.type(screen.getByRole('textbox', { name: /^Name/ }), 'Guests');
    expect(screen.getByRole('checkbox', { name: /^Raw/ })).toBeDisabled();
    await userEvent.click(screen.getByRole('checkbox', { name: /^Episodic/ }));
    const limit = screen.getByRole('spinbutton', { name: /Size limit/ });
    await userEvent.clear(limit);
    await userEvent.type(limit, '2');
    await userEvent.click(screen.getByRole('combobox', { name: 'End users' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Kept apart per end user' }));
    const systems = screen.getAllByRole('textbox', { name: /System prompt/ });
    expect(systems).toHaveLength(2);
    await userEvent.type(defined(systems[1], 'second system prompt'), 'Note only trips.');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(created).toHaveLength(1);
    });
    expect(await created[0]?.json()).toEqual({
      name: 'Guests',
      description: null,
      embeddingModel: null,
      chatModel: null,
      types: ['raw', 'semantic', 'episodic'],
      sizeLimitBytes: 2 * 1024 * 1024,
      isolation: 'per_user',
      sharingScope: 'private',
      extraction: { temperature: 0, prompts: { episodic: { systemPrompt: 'Note only trips.', userPrompt: null } } },
    });
  });

  it('deletes a memory after asking', async () => {
    signedIn();
    answer('get', '/api/v1/memories', [memory()]);
    const deleted = answer('delete', '/api/v1/memories/m1', null, 204);
    renderList();

    await userEvent.click(await screen.findByRole('button', { name: 'Delete Guests' }));
    const dialog = await findDialog();
    expect(within(dialog.dialog).getByText('Delete Guests?')).toBeInTheDocument();
    await userEvent.click(dialog.button('Delete'));
    await waitFor(() => {
      expect(deleted).toHaveLength(1);
    });
  });

  it('shows why the memories could not be loaded', async () => {
    signedIn();
    answer('get', '/api/v1/memories', { title: 'Down', status: 500 }, 500);
    renderList();

    expect(await screen.findByText('The memories could not be loaded.')).toBeInTheDocument();
  });
});

describe('MemoryDetailPageTests', () => {
  it('shows the items, searches them, edits, forgets and traces one to its source', async () => {
    signedIn();
    answer('get', '/api/v1/memories/m1', memory());
    answer('get', '/api/v1/memories/m1/items', { items: [item()], nextCursor: null, total: null });
    const searched = answer('post', '/api/v1/memories/m1/items/search', [item({ score: 0.83 })]);
    const patched = answer('patch', '/api/v1/memories/m1/items/i1', item({ forgotten: true }));
    answer('get', '/api/v1/memories/m1/items/i1/source', {
      item: item(),
      messages: [
        {
          id: 'msg1',
          seq: 1,
          role: 'user',
          content: 'I prefer green tea.',
          agentId: null,
          sessionId: 's1',
          endUser: 'dana',
          at: '2026-12-02T18:00:00Z',
          extractedAt: '2026-12-02T18:01:00Z',
          sizeBytes: 19,
        },
      ],
      missing: 1,
    });
    const { container } = renderDetail();

    expect(await screen.findByRole('heading', { name: 'Guests' })).toBeInTheDocument();
    const table = await screen.findByRole('table', { name: 'Items' });
    expect(within(table).getByText('Dana prefers green tea.')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);

    await userEvent.type(screen.getByRole('textbox', { name: 'Search the memory' }), 'tea');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    const results = await screen.findByRole('region', { name: 'Results' });
    expect(within(results).getByText(/Score 0.83/)).toBeInTheDocument();
    expect(await searched[0]?.json()).toEqual({ query: 'tea', types: null });

    await userEvent.click(within(table).getByRole('button', { name: 'Edit' }));
    const content = within(table).getByRole('textbox', { name: 'Content' });
    await userEvent.clear(content);
    await userEvent.type(content, 'Dana prefers jasmine tea.');
    await userEvent.click(within(table).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(patched).toHaveLength(1);
    });
    expect(await patched[0]?.json()).toEqual({ content: 'Dana prefers jasmine tea.', forgotten: null });

    await userEvent.click(within(table).getByRole('button', { name: 'Forget' }));
    await waitFor(() => {
      expect(patched).toHaveLength(2);
    });
    expect(await patched[1]?.json()).toEqual({ content: null, forgotten: true });

    await userEvent.click(within(table).getByRole('button', { name: 'Source' }));
    const source = await screen.findByRole('region', { name: 'Where the item came from' });
    expect(within(source).getByText('user: I prefer green tea.')).toBeInTheDocument();
    expect(within(source).getByText('1 of its messages were forgotten since.')).toBeInTheDocument();
    await userEvent.click(within(source).getByRole('button', { name: 'Close' }));
    expect(screen.queryByRole('region', { name: 'Where the item came from' })).not.toBeInTheDocument();
  });

  it('deletes an item, and lists the forgotten ones apart', async () => {
    signedIn();
    answer('get', '/api/v1/memories/m1', memory());
    const listed = answer('get', '/api/v1/memories/m1/items', (request) =>
      Response.json({
        items:
          new URL(request.url).searchParams.get('forgotten') === 'true'
            ? [item({ id: 'i2', content: 'Old fact.', forgotten: true })]
            : [item()],
        nextCursor: null,
        total: null,
      }),
    );
    const deleted = answer('delete', '/api/v1/memories/m1/items/i1', null, 204);
    renderDetail();

    const table = await screen.findByRole('table', { name: 'Items' });
    await userEvent.click(within(table).getByRole('button', { name: 'Delete the item' }));
    await waitFor(() => {
      expect(deleted).toHaveLength(1);
    });
    await userEvent.click(screen.getByRole('checkbox', { name: 'Show forgotten items' }));
    const forgotten = await screen.findByRole('table', { name: 'Forgotten' });
    expect(within(forgotten).getByText('Old fact.')).toBeInTheDocument();
    expect(within(forgotten).getByRole('button', { name: 'Recall' })).toBeInTheDocument();
    expect(listed.some((request) => new URL(request.url).searchParams.get('forgotten') === 'true')).toBe(true);
  });

  it('shows the messages, and the settings with the embedding model and types fixed once it holds messages', async () => {
    signedIn();
    answer('get', '/api/v1/memories/m1', memory());
    answer('get', '/api/v1/memories/m1/items', { items: [], nextCursor: null, total: null });
    answer('get', '/api/v1/memories/m1/messages', {
      items: [
        {
          id: 'msg1',
          seq: 1,
          role: 'user',
          content: 'I prefer green tea.',
          agentId: null,
          sessionId: 's1',
          endUser: 'dana',
          at: '2026-12-02T18:00:00Z',
          extractedAt: null,
          sizeBytes: 19,
        },
      ],
      nextCursor: null,
      total: null,
    });
    const saved = answer('put', '/api/v1/memories/m1', memory({ chatModel: 'gpt-4o@main@openai' }));
    renderDetail();

    expect(await screen.findByText('No items.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Messages' }));
    const messages = await screen.findByRole('table', { name: 'Messages' });
    expect(within(messages).getByText('I prefer green tea.')).toBeInTheDocument();
    expect(within(messages).getByText('Waiting')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('tab', { name: 'Configuration' }));
    expect(
      screen.getByText('The memory holds messages, so its embedding model and types are fixed.'),
    ).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Embedding model/ })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: /^Semantic/ })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: /System prompt/ })).toHaveAttribute(
      'placeholder',
      'Default semantic prompt.',
    );
    await userEvent.type(screen.getByRole('textbox', { name: /Chat model/ }), 'gpt-4o@main@openai');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(saved).toHaveLength(1);
    });
    expect(await saved[0]?.json()).toMatchObject({
      chatModel: 'gpt-4o@main@openai',
      embeddingModel: 'embed@main@openai',
      types: ['raw', 'semantic'],
      isolation: 'per_user',
      sharingScope: 'workspace',
    });
  });

  it('says so when there is no such memory', async () => {
    signedIn();
    answer('get', '/api/v1/memories/m1', { title: 'Not found', status: 404, code: 'memory.not_found' }, 404);
    renderDetail();

    expect(await screen.findByText('There is no such memory, or you cannot see it.')).toBeInTheDocument();
  });
});

describe('MemoryFormTests', () => {
  it('keeps a custom prompt, drops the prompts of types not kept, and shows sizes in mebibytes', () => {
    const draft = draftOf(
      memory({
        extraction: {
          temperature: 0.3,
          prompts: { semantic: { systemPrompt: 'Mine.', userPrompt: '{messages}', custom: true } },
        },
      }),
    );

    expect(draft.prompts).toEqual({ semantic: { system: 'Mine.', user: '{messages}' } });
    expect(requestOf({ ...draft, types: ['raw'] }).extraction).toEqual({ temperature: 0.3, prompts: {} });
    expect(requestOf(draft).extraction.prompts).toEqual({
      semantic: { systemPrompt: 'Mine.', userPrompt: '{messages}' },
    });
    expect(draftOf().types).toEqual(['raw', 'semantic']);
    expect(mebibytes('2621440')).toBe('2.5 MiB');
  });
});
