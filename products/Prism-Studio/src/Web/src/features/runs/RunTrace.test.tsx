// A run read back (design 12, section 6.8): a team's run as a tree of its members with each one's cost and its steps' inputs and outputs;
// the timeline replayed from the run's events; the controls its state allows; rerun; and a flow's run on its version's canvas.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';

describe('RunTrace', () => {
  it('shows a team\'s run as a tree with each member\'s cost', async () => {
    const { user } = renderApp('/w/default/runs/run_04/trace');
    const tree = await screen.findByRole('list', { name: 'Trace' });
    const lead = within(tree).getByRole('group', { name: 'Lead: triage-agent' });
    expect(lead).toHaveTextContent('£0.006');
    const member = within(tree).getByRole('group', { name: 'Member: billing-agent' });
    expect(member).toHaveTextContent('Run');
    expect(member).toHaveTextContent('£0.012');
    expect(within(tree).getByRole('group', { name: 'lookup-order' })).toHaveTextContent('—');
    expect(within(tree).getByRole('group', { name: 'GPT-5' })).toHaveTextContent('2,400 in, 400 out');
    await user.click(within(within(tree).getByRole('group', { name: 'lookup-order' })).getByRole('button', { name: 'Input and output' }));
    expect(tree.textContent).toContain('"status": "refunded"');
    await user.click(within(member).getByRole('button', { name: 'Hide the steps of Member: billing-agent' }));
    expect(within(tree).queryByRole('group', { name: 'lookup-order' })).not.toBeInTheDocument();
    expect(screen.getByTestId('run-cost')).toHaveTextContent('£0.018');
  });

  it('replays the timeline from the run\'s events and reruns a finished run', async () => {
    const { user, router } = renderApp('/w/default/runs/run_02');
    const timeline = await screen.findByRole('list', { name: 'Timeline' });
    await waitFor(() => expect(timeline).toHaveTextContent('run.completed'));
    expect(screen.queryByRole('button', { name: 'Cancel run' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Run again' }));
    await waitFor(() => expect(router.state.location.pathname).not.toBe('/w/default/runs/run_02'));
    expect(db.list('runs').some((r) => r.trigger === 'rerun')).toBe(true);
  });

  it('offers Suspend and Cancel to a running run, and cancels after asking', async () => {
    db.update('runs', 'run_03', { status: 'running', finishedAt: undefined });
    const { user } = renderApp('/w/default/runs/run_03');
    expect(await screen.findByRole('button', { name: 'Suspend' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Cancel run' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Cancel run run_03?' });
    await user.click(within(confirm).getByRole('button', { name: 'Cancel run' }));
    await waitFor(() => expect(db.find('runs', 'run_03')!.status).toBe('cancelled'));
  });

  it('shows a flow\'s run on the canvas of its version with the overlay', async () => {
    const v8 = db.list('versions').find((v) => v.design === 'dsg_intake' && v.number === 8)!;
    db.update('versions', v8.id, { document: {
      schemaVersion: '2.0', kind: 'flow', settings: {}, variables: { conversation: [], environment: [] },
      nodes: [{ id: 'begin', type: 'begin', name: 'Start' }, { id: 'refund-ok', type: 'approval', name: 'Refund approval', config: { title: 'Refund?' } }],
      edges: [{ from: 'begin', to: 'refund-ok' }], layout: { begin: { x: 0, y: 0 }, 'refund-ok': { x: 320, y: 0 } },
    } });
    const { user } = renderApp('/w/default/runs/run_01');
    await user.click(await screen.findByRole('tab', { name: 'Canvas' }));
    const region = await screen.findByRole('region', { name: 'The canvas of version 8' });
    await waitFor(() => expect(region.querySelector('[data-node-id="begin"]')).toHaveAttribute('data-run', 'succeeded'));
    expect(region.querySelector('[data-node-id="refund-ok"]')).toHaveAttribute('data-run', 'running');
  });
});
