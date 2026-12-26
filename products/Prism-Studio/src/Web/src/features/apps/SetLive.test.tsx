// Set live (design 12, section 6.5; L09, section 3.5): the chosen version's difference from the live one by step, the history with roll
// back, an evaluation gate's refusal named with its result, and a change applied.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

const doc = (nodes: { id: string; type: string; name: string; config?: Record<string, unknown> }[]) => ({
  schemaVersion: '2.0', kind: 'flow', settings: {}, variables: { conversation: [], environment: [] }, nodes, edges: [],
});

beforeEach(() => {
  const versions = db.list('versions').filter((v) => v.design === 'dsg_intake');
  const v8 = versions.find((v) => v.number === 8)!;
  const v7 = versions.find((v) => v.number === 7)!;
  db.update('versions', v8.id, { document: doc([{ id: 'begin', type: 'begin', name: 'Start' }, { id: 'refund', type: 'approval', name: 'Refund approval' }, { id: 'reply', type: 'message', name: 'Reply', config: { text: 'Done' } }]) });
  db.update('versions', v7.id, { document: doc([{ id: 'begin', type: 'begin', name: 'Start' }, { id: 'reply', type: 'message', name: 'Reply', config: { text: 'Thanks' } }]) });
});

async function openSetLive() {
  const rendered = renderApp('/w/default/apps/support-chat');
  await rendered.user.click(await screen.findByRole('button', { name: 'Set live' }));
  return { ...rendered, dialog: await screen.findByRole('dialog', { name: 'Set a version of Support chat live' }) };
}

describe('SetLive', () => {
  it('shows the chosen version\'s difference from the live one, and the history', async () => {
    const { dialog } = await openSetLive();
    expect(await within(dialog).findByRole('combobox', { name: 'Version' })).toHaveValue('7');
    const difference = await within(dialog).findByRole('region', { name: 'Difference from the live version' });
    expect(difference).toHaveTextContent('Version 7 against version 8, live now');
    expect(await within(difference).findByText('Removed: Refund approval')).toBeInTheDocument();
    expect(difference).toHaveTextContent('Reply: text');
    const history = within(dialog).getByRole('region', { name: 'History' });
    expect(await within(history).findByText(/Version 8, set by Sam Okafor/)).toBeInTheDocument();
    expect(within(history).getByText('Adds the refund branch.')).toBeInTheDocument();
    expect(within(history).getByRole('button', { name: 'Roll back to version 7' })).toBeInTheDocument();
  });

  it('names an evaluation gate\'s refusal with its result', async () => {
    server.use(http.put(/\/apps\/support-chat\/live$/, () => HttpResponse.json(
      { title: 'A gate refused this version.', status: 409, code: 'studio.app.gate_failed', retryable: false, details: { set: 'refund-accuracy', result: '82% of the 90% required' } },
      { status: 409, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user, dialog } = await openSetLive();
    await within(dialog).findByRole('region', { name: 'Difference from the live version' });
    await user.click(within(dialog).getByRole('button', { name: 'Set live' }));
    expect(await within(dialog).findByText('This version didn\'t pass its checks, so it can\'t go live.')).toBeInTheDocument();
    expect(dialog).toHaveTextContent('Gate: refund-accuracy. Result: 82% of the 90% required.');
    expect(db.find('apps', 'support-chat')!.liveVersion).toBe(8);
  });

  it('rolls back to an earlier version from the history', async () => {
    const { user, dialog } = await openSetLive();
    const history = within(dialog).getByRole('region', { name: 'History' });
    await user.click(await within(history).findByRole('button', { name: 'Roll back to version 7' }));
    await user.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'The refund branch misroutes.');
    await user.click(within(dialog).getByRole('button', { name: 'Set live' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(db.find('apps', 'support-chat')!.liveVersion).toBe(7);
  });
});
