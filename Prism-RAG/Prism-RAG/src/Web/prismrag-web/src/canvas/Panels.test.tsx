import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import { defined, renderCanvas } from '@/test/canvas';
import { findDialog } from '@/test/render';

import { agentCatalogue, supportAgent } from './canvasFixtures';
import { documentToCanvas } from './canvasSerializer';
import { createCanvasStore } from './canvasStore';
import { ChecklistPanel } from './ChecklistPanel';
import type { CanvasDocument } from './document';
import { diffCanvases, type DraftSource } from './draftSource';
import { VersionsPanel } from './VersionsPanel';

function storeOf() {
  return createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
}

const older: CanvasDocument = {
  ...supportAgent,
  nodes: supportAgent.nodes
    .filter((node) => node.id !== 'sorry')
    .map((node) => (node.id === 'kb' ? { ...node, config: { topN: 4 } } : node)),
  edges: (supportAgent.edges ?? []).filter((edge) => edge.to !== 'sorry'),
};

function sourceOf(change: Partial<DraftSource> = {}): DraftSource {
  return {
    kind: 'agent',
    load: vi.fn(),
    save: vi.fn(),
    validate: vi.fn(),
    versions: vi.fn(async () =>
      Promise.resolve([
        {
          number: 2,
          name: 'Spring',
          notes: 'Orders',
          publishedAt: '2026-12-01T10:00:00Z',
          publishedBy: 'usr_01',
          isPublished: true,
        },
        {
          number: 1,
          name: null,
          notes: null,
          publishedAt: '2026-11-30T10:00:00Z',
          publishedBy: 'usr_01',
          isPublished: false,
        },
      ]),
    ),
    version: vi.fn(async (number: number) => Promise.resolve(number === 2 ? older : supportAgent)),
    publish: vi.fn(async () =>
      Promise.resolve({ number: 3, publishedAt: '2026-12-02T10:00:00Z', publishedBy: 'usr_01' }),
    ),
    ...change,
  };
}

/** ChecklistPanelTests (WP-6.15). */
describe('ChecklistPanel', () => {
  it('lists the issues with their nodes, and focuses a node when its issue is chosen', async () => {
    const store = storeOf();
    act(() => {
      store.getState().setIssues([
        { nodeId: 'kb', severity: 'error', code: 'resource.missing', message: 'The dataset is gone.' },
        { nodeId: null, severity: 'warning', code: 'canvas.unused', message: 'A variable is unused.' },
      ]);
    });
    const focused: string[] = [];
    const validate = vi.fn();
    renderCanvas(<ChecklistPanel onValidate={validate} onFocusNode={(id) => focused.push(id)} />, store);

    await userEvent.click(screen.getByRole('button', { name: /kb: The dataset is gone/ }));
    expect(store.getState().focusedId).toBe('kb');
    expect(focused).toEqual(['kb']);
    expect(screen.getByRole('button', { name: /A variable is unused/ })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Check again' }));
    expect(validate).toHaveBeenCalled();
  });

  it('says when there is nothing to fix', () => {
    renderCanvas(<ChecklistPanel />, storeOf());

    expect(screen.getByText('Nothing to fix.')).toBeInTheDocument();
  });
});

/** VersionsPanelTests (WP-6.15). */
describe('VersionsPanel', () => {
  it('publishes with notes, after saving the draft, and says what differs from the latest version', async () => {
    const store = storeOf();
    const source = sourceOf();
    const saved = vi.fn(async () => Promise.resolve());
    renderCanvas(
      <VersionsPanel source={source} queryKey={['agents', 'a1']} beforePublish={saved} onRestore={vi.fn()} />,
      store,
    );

    expect(
      await screen.findByText('Since the latest version: 1 nodes added, 0 removed, 1 changed, 1 connections changed.'),
    ).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'What changed' }), 'Order replies');
    await userEvent.click(screen.getByRole('button', { name: 'Publish' }));

    await waitFor(() => {
      expect(source.publish).toHaveBeenCalledWith('Order replies');
    });
    expect(saved).toHaveBeenCalled();
    expect(screen.getByRole('textbox', { name: 'What changed' })).toHaveValue('');
  });

  it('does not publish while the checklist has errors', async () => {
    const store = storeOf();
    act(() => {
      store.getState().setIssues([{ nodeId: 'kb', severity: 'error', code: 'x', message: 'Broken.' }]);
    });
    renderCanvas(<VersionsPanel source={sourceOf()} queryKey={['agents', 'a2']} onRestore={vi.fn()} />, store);

    expect(screen.getByRole('button', { name: 'Publish' })).toBeDisabled();
    expect(screen.getByText('Fix the errors of the checklist to publish.')).toBeInTheDocument();
    expect(await screen.findByText('In use')).toBeInTheDocument();
  });

  it('says why a publish failed', async () => {
    const source = sourceOf({ publish: vi.fn(async () => Promise.reject(new Error('The canvas has errors.'))) });
    renderCanvas(<VersionsPanel source={source} queryKey={['agents', 'a3']} onRestore={vi.fn()} />, storeOf());

    await userEvent.click(screen.getByRole('button', { name: 'Publish' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The canvas has errors.');
  });

  it('compares a version with the draft, and restores it after a confirmation', async () => {
    const restore = vi.fn(async () => Promise.resolve());
    renderCanvas(<VersionsPanel source={sourceOf()} queryKey={['agents', 'a4']} onRestore={restore} />, storeOf());
    const first = defined((await screen.findByText('Version 1')).closest('li'));

    await userEvent.click(within(first).getByRole('button', { name: 'Compare with the draft' }));
    expect(await within(first).findByText('The draft is the same as the latest version.')).toBeInTheDocument();

    await userEvent.click(within(first).getByRole('button', { name: 'Restore' }));
    const cancelled = await findDialog();
    await userEvent.click(cancelled.button('Cancel'));
    expect(restore).not.toHaveBeenCalled();

    await userEvent.click(within(first).getByRole('button', { name: 'Restore' }));
    const { dialog, button } = await findDialog();
    expect(dialog).toHaveTextContent('Restore version 1?');
    await userEvent.click(button('Restore'));
    expect(restore).toHaveBeenCalledWith(1);
  });

  it('counts what differs between two canvases, by node and by connection', () => {
    expect(diffCanvases(older, supportAgent)).toEqual({ added: ['sorry'], removed: [], changed: ['kb'], edges: 1 });
    expect(diffCanvases(supportAgent, older)).toEqual({ added: [], removed: ['sorry'], changed: ['kb'], edges: 1 });
  });
});
