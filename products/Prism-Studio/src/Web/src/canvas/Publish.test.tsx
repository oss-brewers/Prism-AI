// Publishing and versions against the mock server (design 12, section 6.4): Publish disabled while the checklist has an error; the policy's
// findings named with their rules; a version published and set live in the apps chosen; and a version's difference from the draft, restored.
import { act, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

const flow = {
  schemaVersion: '2.0', kind: 'flow', settings: {}, variables: { conversation: [], environment: [] },
  nodes: [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'conversational' } }, { id: 'reply', type: 'message', name: 'Reply', config: { text: 'Hello' } }],
  edges: [{ from: 'begin', to: 'reply' }],
  layout: { begin: { x: 0, y: 0 }, reply: { x: 400, y: 0 } },
};

async function open(document: Record<string, unknown>) {
  const row = db.find('designs', 'intake')!;
  db.update('designs', row.id, { document });
  const rendered = renderApp('/w/default/solutions/support/designs/intake');
  await screen.findByRole('application', { name: /^Canvas/ });
  return rendered;
}

async function openPublish(user: ReturnType<typeof renderApp>['user']) {
  await user.click(screen.getByRole('toolbar', { name: 'Canvas tools' }).querySelector('button:last-of-type') as HTMLElement);
  return screen.findByRole('dialog', { name: 'Publish this design' });
}

describe('Publish', () => {
  it('is disabled while the checklist has an error', async () => {
    // A message with no text is an error of the checklist.
    const { user } = await open({ ...flow, nodes: [flow.nodes[0], { ...flow.nodes[1], config: { text: '' } }] });
    const dialog = await openPublish(user);
    expect(within(dialog).getByText('Fix the errors first')).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).queryByText(/Checking the workspace/)).not.toBeInTheDocument());
    expect(within(dialog).getByRole('button', { name: 'Publish' })).toBeDisabled();
  });

  it('names the policy\'s findings with their rules, and a policy error stops it', async () => {
    server.use(http.post(/\/designs\/intake\/draft:validate$/, () => HttpResponse.json({
      forHash: 'h-intake-63', passesRun: [1, 2, 3, 4, 5, 6], counts: { error: 1, warning: 1, info: 0 },
      findings: [
        { code: 'POL-201', severity: 'error', message: 'The model openai/gpt-5 is not allowed in this workspace.', arguments: { rule: 'allowed-models' } },
        { code: 'POL-310', severity: 'warning', message: 'Outside addresses are called without an approval.', arguments: { rule: 'outbound-calls' } },
      ],
    })));
    const { user } = await open(flow);
    const dialog = await openPublish(user);
    const policy = await within(dialog).findByRole('region', { name: 'The workspace\'s policy' });
    expect(policy).toHaveTextContent('The model openai/gpt-5 is not allowed in this workspace.');
    expect(policy).toHaveTextContent('Rule: allowed-models');
    expect(policy).toHaveTextContent('Rule: outbound-calls');
    expect(within(dialog).getByRole('button', { name: 'Publish' })).toBeDisabled();
  });

  it('publishes a version with a note and sets it live in the apps chosen', async () => {
    const { user } = await open(flow);
    const dialog = await openPublish(user);
    expect(within(dialog).getByText('The checklist has no errors.')).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /Note for this version/ }), 'Greets the customer.');
    await user.click(await within(dialog).findByRole('checkbox', { name: 'Support chat (live now: version 8)' }));
    await user.click(within(dialog).getByRole('button', { name: 'Publish' }));

    const done = await screen.findByRole('dialog', { name: 'Published' });
    expect(done).toHaveTextContent('Version 9 is published.');
    expect(done).toHaveTextContent('Live in Support chat.');
    expect(db.find('apps', 'support-chat')!.liveVersion).toBe(9);
    expect(db.list('versions').find((v) => v.number === 9)!.notes).toBe('Greets the customer.');
    await user.click(within(done).getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });
});

describe('The server\'s findings', () => {
  it('runs the server\'s passes after a save and adds what the client did not find to the checklist', async () => {
    const asked: unknown[] = [];
    server.use(http.post(/\/designs\/intake\/draft:validate$/, async ({ request }) => {
      const sent = await request.json() as { baseHash: string };
      asked.push(sent);
      return HttpResponse.json({ forHash: sent.baseHash, passesRun: [1, 2, 3, 4, 5, 6, 7], counts: { error: 0, warning: 1, info: 0 },
        findings: [{ code: 'POL-310', severity: 'warning', nodeId: 'reply', message: 'Outside addresses are called without an approval.', arguments: { rule: 'outbound-calls' } }] });
    }));
    const { user } = await open(flow);
    await user.click(screen.getByRole('button', { name: 'Tidy' }));
    expect(await screen.findByText('Unsaved changes')).toBeInTheDocument();
    await act(async () => { await new Promise((r) => setTimeout(r, 1700)); });
    await waitFor(() => expect(asked).toEqual([{ baseHash: 'h-intake-64' }]));
    await user.click(screen.getByRole('tab', { name: /Checklist/ }));
    expect(await screen.findByRole('region', { name: 'Checklist' })).toHaveTextContent('Outside addresses are called without an approval.');
  });
});

describe('Versions', () => {
  it('shows a version\'s difference from the draft by node, and restores it as an undoable change', async () => {
    const row = db.find('designs', 'intake')!;
    const v8 = db.list('versions').find((v) => v.design === row.id && v.number === 8)!;
    db.update('versions', v8.id, { document: { ...flow, nodes: [flow.nodes[0], { ...flow.nodes[1], config: { text: 'Hi' } }, { id: 'old', type: 'code', name: 'Old step', config: { source: '1' } }] } });
    const { user } = await open(flow);
    await user.click(await screen.findByRole('tab', { name: 'Versions' }));
    const list = await screen.findByRole('list', { name: 'Versions' });
    expect(within(list).getAllByRole('button').map((b) => b.textContent)).toEqual([expect.stringContaining('Version 8'), expect.stringContaining('Version 7')]);
    expect(list).toHaveTextContent('Adds the refund branch.');

    await user.click(within(list).getByRole('button', { name: /Version 8/ }));
    const diff = screen.getByRole('region', { name: 'Difference from the draft' });
    expect(await within(diff).findByText('1 step removed')).toBeInTheDocument();
    expect(diff).toHaveTextContent('Old step');
    expect(diff).toHaveTextContent('1 step changed');
    expect(diff).toHaveTextContent('Reply: text');

    await user.click(within(diff).getByRole('button', { name: 'Restore' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Restore version 8?' });
    await user.click(within(confirm).getByRole('button', { name: 'Restore' }));
    expect(await within(diff).findByText('The draft is the same as this version.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Undo' }));
    expect(await within(diff).findByText('1 step removed')).toBeInTheDocument();
  });
});
